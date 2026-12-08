using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PawlyCAT.Core.Agent;

public sealed record SegmentSuggestionTermHint(string SourceTerm, string TargetTerm);

public sealed record SegmentSuggestionRequest(
    string SourceText,
    string SourceLanguage,
    string TargetLanguage,
    IReadOnlyList<string> ExistingTmHints,
    IReadOnlyList<SegmentSuggestionTermHint> ExistingTerms,
    bool PreserveInlineTags = false);

public sealed record SuggestedTermItem(string SourceTerm, string TargetTerm, string? Note = null);

public sealed record SegmentSuggestionResult(
    string SuggestedTranslation,
    IReadOnlyList<SuggestedTermItem> Terms,
    string? Reason = null);

public static class SegmentSuggestionPromptBuilder
{
    public static IReadOnlyList<AgentMessage> BuildMessages(SegmentSuggestionRequest request)
    {
        const string plainSystemPrompt = """
            Translate the source text into the target language as clean plain text without adding XML or formatting tags. Use the TM hints and existing terms as reference.
            Suggest up to 4 useful domain or key terminology pairs. Exclude terms already covered by the existing terms.
            Return only strict JSON: {"translation":"...","terms":[{"source":"...","target":"...","note":"..."}],"reason":"..."}
            Use an empty terms array when there are no new terms. The note and reason fields are optional.
            """;

        const string taggedSystemPrompt = """
            Translate the source text into the target language. Use the TM hints and existing terms as reference.
            Preserve inline formatting tags such as <g id="1">, </g>, and <x id="1"/> verbatim in the translation, escaping double quotes inside JSON strings (e.g. <g id=\"1\">, <x id=\"1\"/>).
            Suggest up to 4 useful domain or key terminology pairs. Exclude terms already covered by the existing terms.
            Return only strict JSON: {"translation":"...","terms":[{"source":"...","target":"...","note":"..."}],"reason":"..."}
            Use an empty terms array when there are no new terms. The note and reason fields are optional.
            """;

        var systemPrompt = request.PreserveInlineTags ? taggedSystemPrompt : plainSystemPrompt;

        var userPrompt = new StringBuilder()
            .AppendLine($"Source language: {request.SourceLanguage}")
            .AppendLine($"Target language: {request.TargetLanguage}");

        if (request.ExistingTmHints.Count > 0)
        {
            userPrompt.AppendLine("Existing TM hints:");
            foreach (var hint in request.ExistingTmHints)
                userPrompt.AppendLine($"- {hint}");
        }

        if (request.ExistingTerms.Count > 0)
        {
            userPrompt.AppendLine("Existing terms:");
            foreach (var term in request.ExistingTerms)
                userPrompt.AppendLine($"- {term.SourceTerm} → {term.TargetTerm}");
        }

        userPrompt.Append("Source text:").AppendLine().Append(request.SourceText);
        return [new AgentMessage("system", systemPrompt), new AgentMessage("user", userPrompt.ToString())];
    }
}

public static partial class SegmentSuggestionParser
{
    [GeneratedRegex("""(<(?:g|x)\s+id=)"([0-9]+)"(\s*/?>)""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UnescapedInlineTagQuoteRegex();

    public static bool TryParse(string? rawContent, out SegmentSuggestionResult? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(rawContent))
            return false;

        // The outer object bounds also discard surrounding prose and markdown fences.
        var start = rawContent.IndexOf('{');
        var end = rawContent.LastIndexOf('}');
        if (start < 0 || end <= start)
            return false;

        var jsonSlice = rawContent.AsSpan(start, end - start + 1).ToString();

        try
        {
            using var document = ParseJsonWithInlineTagFallback(jsonSlice);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || ReadString(root, "translation") is not { } translation)
                return false;

            var terms = new List<SuggestedTermItem>();
            if (root.TryGetProperty("terms", out var termArray) && termArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in termArray.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || ReadString(item, "source") is not { } source
                        || ReadString(item, "target") is not { } target)
                        continue;

                    if (terms.Any(term => StringComparer.OrdinalIgnoreCase.Equals(term.SourceTerm, source)
                        && StringComparer.OrdinalIgnoreCase.Equals(term.TargetTerm, target)))
                        continue;

                    terms.Add(new SuggestedTermItem(source, target, ReadString(item, "note")));
                    if (terms.Count == 4)
                        break;
                }
            }

            result = new SegmentSuggestionResult(translation, terms, ReadString(root, "reason"));
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException
            or ArgumentException { InnerException: EncoderFallbackException })
        {
            return false;
        }
    }

    private static JsonDocument ParseJsonWithInlineTagFallback(string jsonSlice)
    {
        try
        {
            return JsonDocument.Parse(jsonSlice);
        }
        catch (JsonException)
        {
            var repaired = UnescapedInlineTagQuoteRegex().Replace(jsonSlice, "$1\\\"$2\\\"$3");
            if (string.Equals(repaired, jsonSlice, StringComparison.Ordinal))
                throw;

            return JsonDocument.Parse(repaired);
        }
    }

    private static string? ReadString(JsonElement element, string name)
    {
        try
        {
            if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
                return null;

            var text = value.GetString()?.Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch (InvalidOperationException)
        {
            // JSON can contain escaped surrogate code units that cannot be decoded as a string.
            return null;
        }
    }
}
