using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Documents;

internal sealed class EpubDocumentCodec : IDocumentCodec
{
    private sealed record Chapter(string EntryPath, int FirstSeq, int SegmentCount, string SkeletonJson);
    private readonly HtmlDocumentCodec _html = new();

    public DocumentFormatInfo FormatInfo { get; } = new("epub", ["epub"], true, false);
    public bool RejectsNewlinesInSegmentTarget => false;

    public ParsedDocument Parse(byte[] bytes, string format, ImportDocumentInput input, CancellationToken token)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (!entries.TryAdd(entry.FullName, entry))
                    throw Invalid($"Duplicate ZIP entry '{entry.FullName}'.");
            }

            ZipArchiveEntry Find(string name) => entries.TryGetValue(name, out var entry)
                ? entry : throw Invalid($"Missing EPUB entry '{name}'.");

            var container = LoadXml(Find("META-INF/container.xml"));
            var rootfile = container.Descendants().FirstOrDefault(node => node.Name.LocalName == "rootfile"
                && (string?)node.Attribute("media-type") == "application/oebps-package+xml")
                ?? container.Descendants().FirstOrDefault(node => node.Name.LocalName == "rootfile");
            var packagePath = Resolve("", (string?)rootfile?.Attribute("full-path")
                ?? throw Invalid("The EPUB container does not identify a package."));
            var package = LoadXml(Find(packagePath)).Root!;
            var ns = package.Name.Namespace;
            var manifest = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var item in package.Element(ns + "manifest")?.Elements(ns + "item") ?? [])
            {
                if (item.Attribute("id") is { Value: var id } && !manifest.TryAdd(id, item))
                    throw Invalid($"Duplicate EPUB manifest ID '{id}'.");
            }

            var spine = package.Element(ns + "spine") ?? throw Invalid("The EPUB package has no spine.");
            var chapters = new List<Chapter>();
            var segments = new List<ParsedDocumentSegment>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? ending = null;
            foreach (var reference in spine.Elements(ns + "itemref"))
            {
                token.ThrowIfCancellationRequested();
                var id = (string?)reference.Attribute("idref");
                if (id is null || !manifest.TryGetValue(id, out var item))
                    throw Invalid($"Unknown EPUB spine item '{id}'.");
                if ((string?)item.Attribute("media-type") is not ("application/xhtml+xml" or "text/html"))
                    continue;

                var path = Resolve(packagePath, (string?)item.Attribute("href") ?? throw Invalid($"Missing href for '{id}'."));
                if (!seen.Add(path))
                    continue;

                using var chapterBytes = new MemoryStream();
                using (var stream = Find(path).Open())
                    stream.CopyTo(chapterBytes);
                var parsed = _html.Parse(chapterBytes.ToArray(), "html", input, token);
                ending ??= parsed.LineEnding;
                chapters.Add(new(path, segments.Count + 1, parsed.Segments.Count, parsed.SkeletonJson));
                var filename = path[(path.LastIndexOf('/') + 1)..];
                foreach (var segment in parsed.Segments)
                {
                    var location = string.IsNullOrEmpty(segment.Location) ? filename : $"{filename} \u00b7 {segment.Location}";
                    var htmlContext = segment.ContextJson is { } json
                        ? JsonSerializer.Deserialize<HtmlSegmentContext>(json) : null;
                    var chapterContext = new HtmlSegmentContext(location, segment.HasTags, htmlContext?.Slots);
                    segments.Add(segment with { Location = location, ContextJson = JsonSerializer.Serialize(chapterContext) });
                }
            }
            return new(ending ?? "\n", JsonSerializer.Serialize(chapters), bytes, segments);
        }
        catch (Exception error) when (error is InvalidDataException or XmlException or UriFormatException)
        {
            throw Invalid(error.Message);
        }
    }

    public ExportDocumentPreflightResult Preflight(DocumentExportContext context, CancellationToken token)
    {
        var formatLoss = 0;
        var protectedRisk = 0;
        foreach (var (_, local) in ReadChapters(context))
        {
            token.ThrowIfCancellationRequested();
            var result = _html.Preflight(local, token);
            formatLoss += result.FormatLossCount;
            protectedRisk += result.ProtectedContentRiskCount;
        }
        return new(formatLoss, protectedRisk);
    }

    public byte[] Export(DocumentExportContext context, CancellationToken token)
    {
        var bytes = context.SourceBlob ?? throw Invalid("The original EPUB archive is missing.");
        if (context.Segments.All(segment => segment.TargetText.Length == 0))
            return bytes;

        using var output = new MemoryStream();
        output.Write(bytes);
        output.Position = 0;
        using (var archive = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (var (chapter, local) in ReadChapters(context))
            {
                token.ThrowIfCancellationRequested();
                if (local.Segments.All(segment => segment.TargetText.Length == 0))
                    continue;
                var entry = archive.GetEntry(chapter.EntryPath) ?? throw Invalid($"Missing chapter '{chapter.EntryPath}'.");
                var replacement = _html.Export(local, token);
                using var stream = entry.Open();
                stream.SetLength(0);
                stream.Write(replacement);
            }
        }
        return output.ToArray();
    }

    private static IEnumerable<(Chapter Chapter, DocumentExportContext Context)> ReadChapters(DocumentExportContext context)
    {
        var chapters = JsonSerializer.Deserialize<List<Chapter>>(context.SkeletonJson)
            ?? throw Invalid("The EPUB skeleton is missing or invalid.");
        var bySeq = context.Segments.ToDictionary(segment => segment.Seq);
        foreach (var chapter in chapters)
        {
            var segments = new List<SegmentDto>(chapter.SegmentCount);
            var contexts = new Dictionary<int, string?>();
            for (var i = 0; i < chapter.SegmentCount; i++)
            {
                var global = chapter.FirstSeq + i;
                segments.Add(bySeq[global] with { Seq = i + 1 });
                contexts.Add(i + 1, context.SegmentContexts.GetValueOrDefault(global));
            }
            yield return (chapter, new("html", chapter.SkeletonJson, null, segments, contexts));
        }
    }

    private static XDocument LoadXml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    private static string Resolve(string packagePath, string href)
    {
        var path = href.Split(['#', '?'], 2)[0];
        if (path.Length == 0 || path.StartsWith('/') || Uri.TryCreate(path, UriKind.Absolute, out _))
            throw Invalid($"Invalid EPUB path '{href}'.");
        var directoryEnd = packagePath.LastIndexOf('/');
        var parts = directoryEnd < 0 ? [] : packagePath[..directoryEnd].Split('/').ToList();
        foreach (var encoded in path.Split('/'))
        {
            var part = Uri.UnescapeDataString(encoded);
            if (part.IndexOfAny(['/', '\\', '\0']) >= 0)
                throw Invalid($"Invalid EPUB path '{href}'.");
            if (part == "..")
            {
                if (parts.Count == 0)
                    throw Invalid($"EPUB path escapes the archive root: '{href}'.");
                parts.RemoveAt(parts.Count - 1);
            }
            else if (part.Length > 0 && part != ".")
                parts.Add(part);
        }
        return string.Join('/', parts);
    }

    private static CommandException Invalid(string message) => new("invalid_epub", message);
}
