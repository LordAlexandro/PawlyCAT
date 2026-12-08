using System.Text.Json;
using System.Text.RegularExpressions;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.PreTranslation;

public sealed partial class ProjectPreTranslationService
{
    private readonly PawlyCATRuntime _runtime;
    private readonly ILlmClient _llmClient;

    public ProjectPreTranslationService(PawlyCATRuntime runtime, ILlmClient? llmClient = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _llmClient = llmClient ?? new OpenAiCompatibleLlmClient();
    }

    public async Task<PreTranslationResult> PreTranslateDocumentsAsync(
        string projectId, IReadOnlyList<string> documentIds, PreTranslationOptions options,
        IProgress<PreTranslationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(documentIds);
        ArgumentNullException.ThrowIfNull(options);
        if (documentIds.Count == 0 || (!options.EnableTmPreFill && !options.EnableAiPreTranslate))
            return new(0, 0, 0, 0, 0, false, []);

        var minMatch = Math.Clamp(options.TmMinMatchPercent, 50, 100);
        var batchSize = Math.Clamp(options.AiBatchSize, 1, 20);
        var total = 0;
        var tmFilled = new HashSet<string>();
        var processed = new HashSet<string>();
        var fuzzyHints = new Dictionary<string, string>();
        var errors = new List<string>();
        var aiFilled = 0;
        var skipped = 0;
        var failed = 0;
        var documentId = "";
        var documentName = "";

        PreTranslationResult Result(bool cancelled) =>
            new(total, tmFilled.Count, aiFilled, skipped, failed, cancelled, errors.ToArray());

        void Report(PreTranslationStage stage) => progress?.Report(new(
            stage, documentId, documentName, processed.Count, total, tmFilled.Count, aiFilled, skipped, failed));

        bool ShouldSkip(SegmentDto segment) => string.IsNullOrWhiteSpace(segment.SourceText)
            || (options.SkipExistingTranslations && !string.IsNullOrWhiteSpace(segment.TargetText));

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var settings = await Execute<GetProjectSettingsInput, ProjectSettingsDto>(
                ProjectCommandNames.GetSettings, new(projectId), cancellationToken);
            var (sourceLang, targetLang) = (settings.Project.SourceLang, settings.Project.TargetLang);
            var documents = (await Execute<ListDocumentsInput, IReadOnlyList<DocumentDto>>(
                DocumentCommandNames.List, new(projectId), cancellationToken)).ToDictionary(doc => doc.Id);
            var work = new List<(DocumentDto Document, IReadOnlyList<SegmentDto> Segments)>();
            foreach (var id in documentIds.Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArgumentException.ThrowIfNullOrWhiteSpace(id, nameof(documentIds));
                if (!documents.TryGetValue(id, out var document))
                    throw new ArgumentException($"Document '{id}' does not belong to project '{projectId}'.", nameof(documentIds));
                var segments = await Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
                    SegmentCommandNames.List, new(id), cancellationToken);
                work.Add((document, segments));
                total += segments.Count;
            }

            var aiWork = new List<(DocumentDto Document, List<SegmentDto> Candidates)>();
            foreach (var (document, segments) in work)
            {
                (documentId, documentName) = (document.Id, document.Name);
                var candidates = new List<SegmentDto>();
                foreach (var segment in segments)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (ShouldSkip(segment))
                    {
                        skipped++;
                        processed.Add(segment.Id);
                    }
                    else
                    {
                        if (options.EnableTmPreFill)
                        {
                            var matches = await Execute<SearchTmInput, IReadOnlyList<TmMatchDto>>(
                                TmCommandNames.Search, new(segment.SourceText, sourceLang, targetLang,
                                    MinMatchPercent: options.EnableAiPreTranslate ? 50 : minMatch,
                                    MaxResults: 3, ProjectId: projectId), cancellationToken);
                            if (matches.FirstOrDefault() is { } top)
                            {
                                if (top.MatchPercent >= minMatch && !string.IsNullOrWhiteSpace(top.Entry.TargetText))
                                {
                                    var status = options.ConfirmExactTmMatches && top.MatchPercent == 100
                                        ? SegmentStatus.Confirmed : options.TmFilledStatus;
                                    await Execute<UpdateSegmentInput, SegmentDto>(SegmentCommandNames.Update,
                                        new(segment.Id, top.Entry.TargetText, status), cancellationToken);
                                    tmFilled.Add(segment.Id);
                                    processed.Add(segment.Id);
                                }
                                else if (top.MatchPercent >= 50 && top.MatchPercent < minMatch)
                                {
                                    fuzzyHints[segment.Id] = $"{top.MatchPercent}%: {top.Entry.SourceText} => {top.Entry.TargetText}";
                                }
                            }
                        }

                        var filledByTm = tmFilled.Contains(segment.Id);
                        if (options.EnableAiPreTranslate && (!filledByTm || !options.AiOnlyWhenNoTmMatch))
                            candidates.Add(segment);
                        else if (!filledByTm)
                        {
                            skipped++;
                            processed.Add(segment.Id);
                        }
                    }

                    if (options.EnableTmPreFill)
                        Report(PreTranslationStage.TmMatching);
                }
                if (candidates.Count > 0)
                    aiWork.Add((document, candidates));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var llmOptions = options.LlmOptions;
            if (aiWork.Count > 0 && (llmOptions is null || string.IsNullOrWhiteSpace(llmOptions.BaseUrl)
                || string.IsNullOrWhiteSpace(llmOptions.Model)))
            {
                errors.Add("AI model is not configured.");
                foreach (var (_, candidates) in aiWork)
                {
                    failed += candidates.Count;
                    processed.UnionWith(candidates.Select(segment => segment.Id));
                }
                Report(PreTranslationStage.Completed);
                return Result(false);
            }

            foreach (var (document, candidates) in aiWork)
            {
                (documentId, documentName) = (document.Id, document.Name);
                foreach (var batch in candidates.Chunk(batchSize))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var pending = batch.ToDictionary(segment => segment.Id);
                    var batchErrors = new Dictionary<string, string>();
                    for (var attempt = 0; attempt < 2 && pending.Count > 0; attempt++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Dictionary<string, string> translations;
                        try
                        {
                            var items = pending.Values.ToArray();
                            IReadOnlyList<TbMatchDto> terms = options.UseMountedTbTermsForAi
                                ? await Execute<MatchTbInput, IReadOnlyList<TbMatchDto>>(TbCommandNames.Match,
                                    new(string.Join("\n", items.Select(segment => segment.SourceText)),
                                        sourceLang, targetLang, MaxResults: 30, ProjectId: projectId), cancellationToken)
                                : [];
                            var messages = BuildMessages(sourceLang, targetLang, items, terms, fuzzyHints);
                            var completion = await _llmClient.StreamCompletionAsync(
                                llmOptions!, messages, [], null, cancellationToken);
                            translations = ParseTranslations(completion.Content);
                        }
                        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                        {
                            foreach (var id in pending.Keys)
                                batchErrors[id] = exception.Message;
                            continue;
                        }

                        foreach (var segment in pending.Values.ToArray())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!translations.TryGetValue(segment.Id, out var target))
                            {
                                batchErrors[segment.Id] = "AI response omitted a non-empty translation.";
                                continue;
                            }

                            try
                            {
                                await Execute<UpdateSegmentInput, SegmentDto>(SegmentCommandNames.Update,
                                    new(segment.Id, target, options.AiFilledStatus), cancellationToken);
                                pending.Remove(segment.Id);
                                processed.Add(segment.Id);
                                aiFilled++;
                            }
                            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                            {
                                batchErrors[segment.Id] = exception.Message;
                            }
                        }
                    }

                    foreach (var segment in pending.Values)
                    {
                        errors.Add($"AI translation failed for segment {segment.Id} in '{document.Name}': {batchErrors[segment.Id]}");
                        processed.Add(segment.Id);
                        failed++;
                    }
                    Report(PreTranslationStage.AiTranslating);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            Report(PreTranslationStage.Completed);
            return Result(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(true);
        }
    }

    private async Task<TOut> Execute<TIn, TOut>(string command, TIn input, CancellationToken cancellationToken)
        where TIn : class
    {
        var result = await _runtime.Commands.ExecuteAsync<TIn, TOut>(command, input, cancellationToken);
        if (result.Success && result.Data is { } data)
            return data;
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException($"{command}: {result.Error?.Message ?? "No data returned."}");
    }

    private static AgentMessage[] BuildMessages(
        string sourceLang, string targetLang, IReadOnlyList<SegmentDto> items,
        IReadOnlyList<TbMatchDto> terms, IReadOnlyDictionary<string, string> fuzzyHints)
    {
        const string system = """
            Translate each item from sourceLang to targetLang. Preserve inline tags such as
            <g id="1">, </g>, and <x id="1"/> verbatim, escaping their quotes for JSON.
            Honor the glossary terms and use each item's fuzzy TM hint as reference.
            Return only JSON with one translation for each input ID: {"translations":[{"id":"...","target":"..."}]}
            """;
        var glossary = terms.Select(match => new { source = match.Entry.SourceTerm, target = match.Entry.TargetTerm }).Distinct();
        var payload = new
        {
            sourceLang,
            targetLang,
            glossary,
            items = items.Select(segment => new
            {
                id = segment.Id,
                source = segment.SourceText,
                tmHint = fuzzyHints.GetValueOrDefault(segment.Id)
            })
        };
        return [new("system", system), new("user", JsonSerializer.Serialize(payload))];
    }

    [GeneratedRegex("""(<(?:g|x)\s+id=)"([^"<>]+)"(\s*/?>)""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UnescapedInlineTagQuoteRegex();

    private static Dictionary<string, string> ParseTranslations(string? content)
    {
        content ??= "";
        var start = content.AsSpan().IndexOfAny('{', '[');
        if (start < 0)
            throw new JsonException("AI response did not contain JSON.");
        var end = content.LastIndexOf(content[start] == '{' ? '}' : ']');
        if (end <= start)
            throw new JsonException("AI response contained incomplete JSON.");

        var json = content[start..(end + 1)];
        using var document = ParseJson(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("translations", out var array))
            root = array;
        if (root.ValueKind != JsonValueKind.Array)
            throw new JsonException("AI response did not contain a translations array.");

        var translations = new Dictionary<string, string>();
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                && item.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(id.GetString())
                && !string.IsNullOrWhiteSpace(target.GetString()))
                translations.TryAdd(id.GetString()!, target.GetString()!);
        }
        return translations;
    }

    private static JsonDocument ParseJson(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            // Models sometimes leave attribute quotes unescaped inside JSON string values.
            return JsonDocument.Parse(UnescapedInlineTagQuoteRegex().Replace(json, """$1\"$2\"$3"""));
        }
    }
}
