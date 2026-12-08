using System.Text.Json;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.LibraryConverter;

internal static class PackageWriter
{
    internal static async Task WriteAsync(string path, bool overwrite, string name, ConversionResult result,
        JsonSerializerOptions json, CancellationToken token)
    {
        if (!overwrite && File.Exists(path))
            throw new IOException("The output already exists. To replace it, pass --overwrite.");

        token.ThrowIfCancellationRequested();
        var pair = result.Report.OutputPair!;
        var kind = result.Format == ResourceFormat.Tmx ? "tm" : "tb";
        var id = Guid.NewGuid().ToString("D");
        var now = DateTimeOffset.UtcNow;
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".pawlycat-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", 1);
                writer.WriteString("kind", kind);
                writer.WritePropertyName("library");
                var libraryName = string.IsNullOrWhiteSpace(name) ? "Imported library" : name;
                if (kind == "tm")
                    JsonSerializer.Serialize(writer, new TmLibraryDto(id, libraryName, pair.Source, pair.Target, null, result.Entries.Count, now, now), json);
                else
                    JsonSerializer.Serialize(writer, new TbLibraryDto(id, libraryName, pair.Source, pair.Target, null, result.Entries.Count, now, now), json);
                writer.WriteStartArray("entries");
                foreach (var entry in result.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    WriteEntry(writer, entry, kind, pair, result.Origin);
                    if (writer.BytesPending >= 65536)
                        await writer.FlushAsync(token).ConfigureAwait(false);
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
                await writer.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void WriteEntry(Utf8JsonWriter writer, ConvertedEntry entry, string kind, LanguagePair pair, string origin)
    {
        writer.WriteStartObject();
        writer.WriteString("sourceLang", pair.Source);
        writer.WriteString("targetLang", pair.Target);
        writer.WriteString("createdAt", entry.CreatedAt);
        writer.WriteString("updatedAt", entry.UpdatedAt);
        if (kind == "tm")
        {
            writer.WriteString("sourceText", entry.Source);
            writer.WriteString("targetText", entry.Target);
            writer.WriteString("origin", origin);
            writer.WriteNumber("usageCount", entry.UsageCount);
        }
        else
        {
            writer.WriteString("sourceTerm", entry.Source);
            writer.WriteString("targetTerm", entry.Target);
            writer.WriteBoolean("caseSensitive", entry.CaseSensitive);
            writer.WriteString("note", entry.Note);
            writer.WriteString("domain", entry.Domain);
        }
        writer.WriteEndObject();
    }
}
