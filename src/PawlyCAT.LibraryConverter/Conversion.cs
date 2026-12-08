using System.Security.Cryptography;
using System.Text;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.LibraryConverter;

internal sealed record LanguagePair(string Source, string Target);
internal sealed record ConflictCandidate(string Target, IReadOnlyList<string> Records);
internal sealed record EntryConflict(string Id, string Source, IReadOnlyList<ConflictCandidate> Candidates, string? SelectedTarget);
internal sealed record ConversionIssue(string Code, int Count, IReadOnlyList<string> Records);

internal sealed class ConversionReport(string format, IReadOnlyList<string> languages, LanguagePair? suggestedPair, int readCount)
{
    public string Format { get; } = format;
    public IReadOnlyList<string> Languages { get; } = languages;
    public LanguagePair? SuggestedPair { get; } = suggestedPair;
    public int ReadCount { get; } = readCount;
    public string? SourceLanguage { get; set; }
    public string? TargetLanguage { get; set; }
    public LanguagePair? OutputPair { get; set; }
    public string Status { get; set; } = "needs-language";
    public int EntryCount { get; set; }
    public int DuplicateCount { get; set; }
    public int MissingPairCount { get; set; }
    public int SkippedCount { get; set; }
    public int ForbiddenCount { get; set; }
    public int FieldLossCount { get; set; }
    public List<EntryConflict> Conflicts { get; } = [];
    public IReadOnlyList<ConversionIssue> Issues { get; set; } = [];
    public string? OutputPath { get; set; }
}

internal sealed record ConversionResult(ResourceFormat Format, ConversionReport Report, string Origin, IReadOnlyList<ConvertedEntry> Entries);

internal static class Conversion
{
    private static readonly HashSet<string> RequiresSkipApproval = new(StringComparer.Ordinal)
    {
        "ambiguous-tmx-source", "unsupported-tmx-inline", "missing-or-multiple-tmx-segments", "unsupported-term-markup", "empty-text"
    };

    internal static ConversionResult Prepare(Stream input, string fileName, LanguagePair? requestedPair,
        string? outputSource, string? outputTarget, IReadOnlyDictionary<string, string> resolutions,
        bool allowSkips, CancellationToken token)
    {
        var languages = new SortedSet<string>(StringComparer.Ordinal);
        ResourceFormat format;
        string? tool = null;
        LanguagePair? suggestedPair = null;
        var readCount = 0;
        using (var reader = ResourceReader.Open(input))
        {
            format = reader.Format;
            var headerLanguage = LanguageCode.Normalize((string?)reader.Header?.Attribute("srclang"));
            tool = ((string?)reader.Header?.Attribute("creationtool"))?.Trim();
            var mixedDirection = false;
            foreach (var record in reader.ReadRecords(token))
            {
                readCount++;
                foreach (var variant in ResourceReader.Variants(record, format))
                    if (variant.Language is not null)
                        languages.Add(variant.Language);
                if (format == ResourceFormat.Tmx && LanguageCode.Normalize((string?)record.Attribute("srclang")) is { } declared
                    && declared != headerLanguage)
                    mixedDirection = true;
            }
            if (headerLanguage is not null && !mixedDirection && languages.Count == 2 && languages.Contains(headerLanguage))
                suggestedPair = new(headerLanguage, languages.Single(language => language != headerLanguage));
        }

        var origin = string.IsNullOrWhiteSpace(tool) ? fileName : $"{tool} ({fileName})";
        var report = new ConversionReport(format == ResourceFormat.Tmx ? "tmx" : "multiterm-xml", languages.ToArray(), suggestedPair, readCount);
        var pair = requestedPair ?? suggestedPair;
        if (pair is null)
        {
            if (resolutions.Count > 0)
                throw new InvalidDataException("A language pair is required to apply conflict resolutions.");
            return new(format, report, origin, []);
        }
        if (!languages.Contains(pair.Source) || !languages.Contains(pair.Target))
            throw new InvalidDataException($"Both selected input languages must occur in the file. Found: {string.Join(", ", languages)}.");

        var outputPair = new LanguagePair(outputSource ?? pair.Source, outputTarget ?? pair.Target);
        if (outputPair.Source == outputPair.Target)
            throw new InvalidDataException("The output source and target languages must differ.");
        report.SourceLanguage = pair.Source;
        report.TargetLanguage = pair.Target;
        report.OutputPair = outputPair;

        input.Position = 0;
        var groups = new Dictionary<string, EntryGroup>(StringComparer.Ordinal);
        var issueSummaries = new Dictionary<string, IssueSummary>(StringComparer.Ordinal);
        var recordIssues = new HashSet<string>(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        using (var reader = ResourceReader.Open(input))
        {
            if (reader.Header?.HasElements == true)
                RecordIssue("tmx-header-fields", "header");
            foreach (var record in reader.ReadRecords(token))
            {
                var id = ResourceReader.RecordId(record);
                recordIssues.Clear();
                var variants = ResourceReader.Variants(record, format).ToArray();
                if (variants.Any(variant => variant.Language is null))
                    recordIssues.Add("invalid-language-code");
                var sources = variants.Where(variant => variant.Language == pair.Source).Select(variant => variant.Element).ToArray();
                var targets = variants.Where(variant => variant.Language == pair.Target).Select(variant => variant.Element).ToArray();
                if (sources.Length == 0 || targets.Length == 0)
                {
                    report.MissingPairCount++;
                    recordIssues.Add("missing-pair");
                }
                else
                {
                    var mapped = format == ResourceFormat.Tmx
                        ? RecordMapper.MapTmx(record, sources, targets, now, recordIssues)
                        : RecordMapper.MapTerms(record, sources, targets, now, recordIssues);
                    foreach (var entry in mapped)
                    {
                        token.ThrowIfCancellationRequested();
                        var key = format == ResourceFormat.Tmx ? TmMatcher.Normalize(entry.Source) : TbMatcher.Normalize(entry.Source);
                        if (!groups.TryGetValue(key, out var group))
                            groups.Add(key, new EntryGroup(entry, id));
                        else if (group.Add(entry, id) is { } existing)
                        {
                            report.DuplicateCount++;
                            if (existing with { Source = entry.Source } != entry)
                                recordIssues.Add("duplicate-metadata-differs");
                        }
                    }
                }
                if (recordIssues.Overlaps(RequiresSkipApproval))
                    report.SkippedCount++;
                if (recordIssues.Contains("forbidden-term-excluded"))
                    report.ForbiddenCount++;
                if (recordIssues.Any(IsFieldLoss))
                    report.FieldLossCount++;
                foreach (var code in recordIssues)
                    RecordIssue(code, id);
            }
        }

        var entries = new List<ConvertedEntry>(groups.Count);
        var usedResolutions = 0;
        foreach (var (key, group) in groups)
        {
            token.ThrowIfCancellationRequested();
            if (!group.HasConflict)
            {
                entries.Add(group.Primary.Entry);
                continue;
            }
            var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{pair.Source}|{pair.Target}|{key}")));
            resolutions.TryGetValue(id, out var selection);
            if (selection is not null)
            {
                var chosen = group.Find(selection) ?? throw new InvalidDataException($"Resolution {id} does not match any candidate.");
                entries.Add(chosen.Entry);
                usedResolutions++;
            }
            report.Conflicts.Add(new(id, group.Primary.Entry.Source, group.Describe(), selection));
        }
        if (usedResolutions != resolutions.Count)
            throw new InvalidDataException("At least one resolution no longer refers to a conflict in the selected input and language pair.");

        report.EntryCount = entries.Count;
        report.Issues = issueSummaries.OrderBy(issue => issue.Key, StringComparer.Ordinal)
            .Select(issue => new ConversionIssue(issue.Key, issue.Value.Count, issue.Value.Records)).ToArray();
        report.Status = report.Conflicts.Any(conflict => conflict.SelectedTarget is null) ? "needs-resolution"
            : report.SkippedCount > 0 && !allowSkips ? "needs-skip-approval"
            : entries.Count == 0 ? "no-entries" : "ready";
        return new(format, report, origin, entries);

        void RecordIssue(string code, string record)
        {
            if (!issueSummaries.TryGetValue(code, out var issue))
                issueSummaries.Add(code, issue = new IssueSummary());
            issue.Count++;
            if (issue.Records.Count < 20)
                issue.Records.Add(record);
        }
    }

    private static bool IsFieldLoss(string code) => code is "tmx-context-or-custom-fields" or "tmx-variant-metadata" or "tmx-plain-text-only"
        or "multiterm-unmapped-fields" or "target-case-rule" or "duplicate-metadata-differs" or "invalid-date" or "invalid-usage-count";

    private sealed class IssueSummary
    {
        internal int Count { get; set; }
        internal List<string> Records { get; } = [];
    }

    private sealed class EntryGroup(ConvertedEntry primary, string record)
    {
        private Dictionary<string, Candidate>? alternatives;
        internal Candidate Primary { get; } = new(primary, record);
        internal bool HasConflict => alternatives is not null;

        internal ConvertedEntry? Add(ConvertedEntry entry, string id)
        {
            if (Find(entry.Target) is { } existing)
            {
                existing.AddRecord(id);
                return existing.Entry;
            }
            (alternatives ??= new(StringComparer.Ordinal)).Add(entry.Target, new Candidate(entry, id));
            return null;
        }

        internal Candidate? Find(string target) =>
            Primary.Entry.Target == target ? Primary : alternatives?.GetValueOrDefault(target);

        internal IReadOnlyList<ConflictCandidate> Describe() =>
            alternatives!.Values.Prepend(Primary).Select(candidate => candidate.Describe()).ToArray();
    }

    private sealed class Candidate(ConvertedEntry entry, string firstRecord)
    {
        private HashSet<string>? additionalRecords;
        internal ConvertedEntry Entry { get; } = entry;

        internal void AddRecord(string id)
        {
            if (id != firstRecord)
                (additionalRecords ??= new(StringComparer.Ordinal)).Add(id);
        }

        internal ConflictCandidate Describe() => new(Entry.Target,
            additionalRecords is null ? [firstRecord] : [firstRecord, .. additionalRecords.Order(StringComparer.Ordinal)]);
    }
}
