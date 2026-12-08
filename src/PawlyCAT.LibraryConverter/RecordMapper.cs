using System.Globalization;
using System.Text;
using System.Xml.Linq;
using static PawlyCAT.LibraryConverter.ResourceReader;

namespace PawlyCAT.LibraryConverter;

internal sealed record ConvertedEntry(
    string Source, string Target, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    long UsageCount = 1, string? Note = null, bool CaseSensitive = false, string? Domain = null);

internal static class RecordMapper
{
    private static readonly HashSet<string> FormattingTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "bold", "italic", "underline", "strikethrough", "superscript", "subscript",
        "smallcaps", "x-bold", "x-italic", "x-underline"
    };

    private static readonly HashSet<string> FormattingCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "<b>", "<i>", "<u>", "<em>", "<strong>", "<s>", "<sup>", "<sub>"
    };

    internal static IEnumerable<ConvertedEntry> MapTmx(
        XElement record, IEnumerable<XElement> sources, IEnumerable<XElement> targets, DateTimeOffset now, HashSet<string> issues)
    {
        if (record.Elements().Any(element => element.Name.LocalName is "prop" or "note")
            || record.Attributes().Any(attribute => attribute.Name.LocalName is "creationid" or "changeid" or "lastusagedate" or "lastusageid"))
            issues.Add("tmx-context-or-custom-fields");

        var sourceTexts = Texts(sources).Distinct(StringComparer.Ordinal).ToArray();
        var targetTexts = Texts(targets).Distinct(StringComparer.Ordinal).ToArray();
        if (sourceTexts.Length > 1)
            issues.Add("ambiguous-tmx-source");
        if (sourceTexts.Length != 1 || targetTexts.Length == 0)
            yield break;

        var created = ParseDate((string?)record.Attribute("creationdate"), issues);
        var updated = ParseDate((string?)record.Attribute("changedate"), issues);
        var usage = 1L;
        if (record.Attribute("usagecount") is { } count
            && (!long.TryParse(count.Value, NumberStyles.None, CultureInfo.InvariantCulture, out usage) || usage < 1))
        {
            usage = 1;
            issues.Add("invalid-usage-count");
        }

        foreach (var target in targetTexts)
            yield return new(sourceTexts[0], target, created ?? updated ?? now, updated ?? created ?? now, usage);

        IEnumerable<string> Texts(IEnumerable<XElement> variants)
        {
            foreach (var variant in variants)
            {
                if (variant.Elements().Any(element => element.Name.LocalName is "prop" or "note")
                    || variant.Attributes().Any(attribute => attribute.Name.LocalName is
                        "creationdate" or "changedate" or "creationid" or "changeid" or "usagecount" or "lastusagedate"))
                    issues.Add("tmx-variant-metadata");
                var segments = Children(variant, "seg").ToArray();
                if (segments.Length != 1)
                {
                    issues.Add("missing-or-multiple-tmx-segments");
                    continue;
                }
                var text = SegmentText(segments[0], issues);
                if (text is null)
                    continue;
                if (string.IsNullOrWhiteSpace(text))
                    issues.Add("empty-text");
                else
                    yield return text;
            }
        }
    }

    private static string? SegmentText(XElement segment, HashSet<string> issues)
    {
        var text = new StringBuilder();
        var openTags = new HashSet<string>(StringComparer.Ordinal);
        var hasMarkup = false;
        foreach (var node in segment.DescendantNodes())
        {
            if (node is XText run && run.Parent?.Name.LocalName is not ("bpt" or "ept"))
                text.Append(run.Value);
            if (node is not XElement tag)
                continue;

            hasMarkup = true;
            var id = (string?)tag.Attribute("i");
            var supported = tag.Name.LocalName switch
            {
                "hi" => true,
                "bpt" => id is { Length: > 0 } && !tag.HasElements
                    && (FormattingTypes.Contains((string?)tag.Attribute("type") ?? "") || FormattingCodes.Contains(tag.Value))
                    && openTags.Add(id),
                "ept" => id is { Length: > 0 } && !tag.HasElements && openTags.Remove(id),
                _ => false
            };
            if (!supported)
            {
                issues.Add("unsupported-tmx-inline");
                return null;
            }
        }
        if (openTags.Count != 0)
        {
            issues.Add("unsupported-tmx-inline");
            return null;
        }
        if (hasMarkup)
            issues.Add("tmx-plain-text-only");
        return text.ToString();
    }

    internal static IEnumerable<ConvertedEntry> MapTerms(
        XElement record, IEnumerable<XElement> sources, IEnumerable<XElement> targets, DateTimeOffset now, HashSet<string> issues)
    {
        var concept = ReadTermFields(record, issues);
        if (concept.Forbidden)
        {
            issues.Add("forbidden-term-excluded");
            yield break;
        }

        var sourceTerms = ReadTerms(sources, issues).ToArray();
        var targetTerms = ReadTerms(targets, issues).ToArray();
        foreach (var source in sourceTerms)
        {
            foreach (var target in targetTerms)
            {
                var sourceFields = source.Fields;
                var targetFields = target.Fields;
                if (targetFields.CaseSensitive is not null)
                    issues.Add("target-case-rule");
                var created = sourceFields.Created ?? targetFields.Created ?? concept.Created;
                var updated = sourceFields.Updated ?? targetFields.Updated ?? concept.Updated;
                yield return new(source.Text, target.Text, created ?? updated ?? now, updated ?? created ?? now,
                    Note: MergeField(concept.Note, sourceFields.Note, targetFields.Note, "\n"),
                    CaseSensitive: sourceFields.CaseSensitive ?? concept.CaseSensitive ?? false,
                    Domain: MergeField(concept.Domain, sourceFields.Domain, targetFields.Domain, " / "));
            }
        }
    }

    private static IEnumerable<(string Text, TermFields Fields)> ReadTerms(IEnumerable<XElement> groups, HashSet<string> issues)
    {
        foreach (var group in groups)
        {
            var languageFields = ReadTermFields(group, issues);
            if (languageFields.Forbidden)
            {
                issues.Add("forbidden-term-excluded");
                continue;
            }
            var terms = Children(group, "termGrp").ToArray();
            if (terms.Length == 0)
                issues.Add("empty-text");
            foreach (var term in terms)
            {
                var fields = ReadTermFields(term, issues);
                if (fields.Forbidden)
                {
                    issues.Add("forbidden-term-excluded");
                    continue;
                }
                var text = Child(term, "term");
                if (text is null || string.IsNullOrWhiteSpace(text.Value))
                {
                    issues.Add("empty-text");
                    continue;
                }
                if (text.HasElements || Children(term, "term").Skip(1).Any())
                {
                    issues.Add("unsupported-term-markup");
                    continue;
                }
                yield return (text.Value, new TermFields
                {
                    Note = MergeField(languageFields.Note, fields.Note, null, "\n"),
                    Domain = fields.Domain ?? languageFields.Domain,
                    CaseSensitive = fields.CaseSensitive ?? languageFields.CaseSensitive,
                    Created = fields.Created ?? languageFields.Created,
                    Updated = fields.Updated ?? languageFields.Updated
                });
            }
        }
    }

    private static TermFields ReadTermFields(XElement container, HashSet<string> issues)
    {
        var fields = new TermFields();
        foreach (var group in Children(container, "descripGrp"))
        {
            var description = Child(group, "descrip");
            if (Children(group, "descripGrp").Any() || Children(group, "transacGrp").Any())
                issues.Add("multiterm-unmapped-fields");
            if (description is not null)
                ApplyDescription(fields, description, issues);
        }
        foreach (var status in Children(container, "system"))
        {
            if (FieldKey((string?)status.Attribute("type")) == "status" && IsForbidden(status.Value))
                fields.Forbidden = true;
            else
                issues.Add("multiterm-unmapped-fields");
        }
        foreach (var transaction in Children(container, "transacGrp"))
        {
            var type = FieldKey((string?)Child(transaction, "transac")?.Attribute("type"));
            var date = (string?)Child(transaction, "date");
            switch (type)
            {
                case "creation" or "created" or "origination":
                    fields.Created = ParseDate(date, issues) ?? fields.Created;
                    break;
                case "modification" or "changed" or "modified":
                    fields.Updated = ParseDate(date, issues) ?? fields.Updated;
                    break;
                default:
                    issues.Add("multiterm-unmapped-fields");
                    break;
            }
        }
        return fields;
    }

    private static void ApplyDescription(TermFields fields, XElement description, HashSet<string> issues)
    {
        var value = description.Value.Trim();
        if (description.HasElements)
            issues.Add("multiterm-unmapped-fields");
        switch (FieldKey((string?)description.Attribute("type")))
        {
            case "note" or "definition" or "comment" when value.Length > 0:
                fields.Note = MergeField(fields.Note, value, null, "\n");
                break;
            case "domain" or "subject" or "subjectfield" when value.Length > 0:
                fields.Domain = MergeField(fields.Domain, value, null, " / ");
                break;
            case "casesensitive" or "casesensitivity":
                if (FieldKey(value) is "true" or "yes" or "1" or "sensitive" or "casesensitive")
                    fields.CaseSensitive = true;
                else if (FieldKey(value) is "false" or "no" or "0" or "insensitive" or "caseinsensitive")
                    fields.CaseSensitive = false;
                else
                    issues.Add("multiterm-unmapped-fields");
                break;
            case "forbidden" or "forbiddenterm":
                if (IsForbidden(value) || FieldKey(value) is "true" or "yes" or "1")
                    fields.Forbidden = true;
                else if (FieldKey(value) is not ("false" or "no" or "0"))
                    issues.Add("multiterm-unmapped-fields");
                break;
            case "status" or "termstatus" or "administrativestatus" when IsForbidden(value):
                fields.Forbidden = true;
                break;
            default:
                if (value.Length > 0)
                    issues.Add("multiterm-unmapped-fields");
                break;
        }
    }

    private static bool IsForbidden(string value) => FieldKey(value) is "forbidden" or "forbiddenterm" or "prohibited" or "prohibitedterm";

    private static string FieldKey(string? value) =>
        value is null ? "" : string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static string? MergeField(string? first, string? second, string? third, string separator)
    {
        var values = new[] { first, second, third }.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        return values.Length == 0 ? null : string.Join(separator, values);
    }

    private static DateTimeOffset? ParseDate(string? value, HashSet<string> issues)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (DateTimeOffset.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var date)
            || DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date))
            return date;
        issues.Add("invalid-date");
        return null;
    }

    private sealed class TermFields
    {
        internal string? Note { get; set; }
        internal string? Domain { get; set; }
        internal bool? CaseSensitive { get; set; }
        internal bool Forbidden { get; set; }
        internal DateTimeOffset? Created { get; set; }
        internal DateTimeOffset? Updated { get; set; }
    }
}
