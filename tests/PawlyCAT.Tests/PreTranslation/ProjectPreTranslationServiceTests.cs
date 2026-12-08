using System.Text.Json;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.PreTranslation;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Tests.PreTranslation;

public sealed class ProjectPreTranslationServiceTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();
    private static readonly PreTranslationOptions Ai = new(false, EnableAiPreTranslate: true,
        LlmOptions: new("https://fake.invalid", "", "test-model"));

    [Fact]
    public async Task TmOnly_FillsAtThresholdAndSkipsLowerMatches()
    {
        var doc = await Import("Hello world\nGood morning");
        await AddTm("Hello worlds", "Bonjour");
        await AddTm("Good mornings!", "Bon matin");

        var result = await Run(doc, new(true, TmMinMatchPercent: 92));

        Assert.Equal(new[] { 2, 1, 0, 1, 0 }, Counts(result));
        Assert.Collection(await Segments(doc),
            s => AssertTranslation(s, "Bonjour", SegmentStatus.Translated),
            s => Assert.True(string.IsNullOrEmpty(s.TargetText)));
    }

    [Fact]
    public async Task ConfirmExactTmMatches_ConfirmsOnlyExactHits()
    {
        var doc = await Import("Exact phrase\nHello world");
        await AddTm("Exact phrase", "Exact translation");
        await AddTm("Hello worlds", "Fuzzy translation");

        var result = await Run(doc, new(true, ConfirmExactTmMatches: true));

        Assert.Equal(new[] { 2, 2, 0, 0, 0 }, Counts(result));
        Assert.Collection(await Segments(doc),
            s => AssertTranslation(s, "Exact translation", SegmentStatus.Confirmed),
            s => AssertTranslation(s, "Fuzzy translation", SegmentStatus.Translated));
    }

    [Fact]
    public async Task ExistingTranslation_IsPreservedAcrossBothPasses()
    {
        var doc = await Import("Hello world\nNew line");
        var original = (await Segments(doc))[0];
        await _workspace.Execute<UpdateSegmentInput, SegmentDto>(SegmentCommandNames.Update,
            new(original.Id, "Existing text", SegmentStatus.Draft));
        await AddTm("Hello world", "Replacement");
        var llm = new FakeLlm((_, request, _) => Translate(request));

        var result = await Run(doc, Ai with { EnableTmPreFill = true }, llm);

        Assert.Equal(new[] { 2, 0, 1, 1, 0 }, Counts(result));
        Assert.Equal("New line", Source(Assert.Single(Items(Assert.Single(llm.Requests)))));
        AssertTranslation((await Segments(doc))[0], "Existing text", SegmentStatus.Draft);
    }

    [Fact]
    public async Task AiOnly_BatchesWithMountedGlossaryAndParsesFencedTaggedJson()
    {
        var doc = await Import("**cat**\n\nA cat", "source.md");
        await _workspace.Execute<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "cat", "feline"));
        var llm = new FakeLlm((_, request, _) =>
        {
            var items = Items(request);
            var fence = new string((char)96, 3);
            return string.Join('\n', fence + "json",
                $$"""{"translations":[{"id":{{items[0].GetProperty("id").GetRawText()}},"target":"<g id="1">feline</g>"},{"id":{{items[1].GetProperty("id").GetRawText()}},"target":"A feline"}]}""",
                fence);
        });

        var result = await Run(doc, Ai, llm);

        Assert.Equal(new[] { 2, 0, 2, 0, 0 }, Counts(result));
        var request = Assert.Single(llm.Requests);
        var term = Assert.Single(request.GetProperty("glossary").EnumerateArray());
        Assert.Equal("cat", Source(term));
        Assert.Equal("feline", term.GetProperty("target").GetString());
        Assert.Equal(new[] { """<g id="1">cat</g>""", "A cat" }, Items(request).Select(Source));
        Assert.Collection(await Segments(doc),
            s => AssertTranslation(s, """<g id="1">feline</g>""", SegmentStatus.Draft),
            s => AssertTranslation(s, "A feline", SegmentStatus.Draft));
    }

    [Fact]
    public async Task Cascade_SendsOnlyUnfilledSegmentsAndIncludesSubThresholdHints()
    {
        var doc = await Import("Exact phrase\nHello world");
        await AddTm("Exact phrase", "Exact translation");
        await AddTm("Hello worlds", "Previous translation");
        var llm = new FakeLlm((_, request, _) => Translate(request));

        var result = await Run(doc, Ai with { EnableTmPreFill = true, TmMinMatchPercent = 95 }, llm);

        Assert.Equal(new[] { 2, 1, 1, 0, 0 }, Counts(result));
        var item = Assert.Single(Items(Assert.Single(llm.Requests)));
        Assert.Equal("Hello world", Source(item));
        Assert.Equal("92%: Hello worlds => Previous translation", item.GetProperty("tmHint").GetString());
        Assert.Collection(await Segments(doc),
            s => AssertTranslation(s, "Exact translation", SegmentStatus.Translated),
            s => AssertTranslation(s, "AI: Hello world", SegmentStatus.Draft));
    }

    [Fact]
    public async Task FailedBatch_IsRetriedOnceAndLaterBatchStillPersists()
    {
        var doc = await Import("First\nSecond");
        var llm = new FakeLlm((call, request, _) => call switch
        {
            1 => throw new InvalidOperationException("Temporary provider failure."),
            2 => "bad JSON",
            _ => Translate(request)
        });

        var result = await Run(doc, Ai with { AiBatchSize = 1 }, llm);

        Assert.Equal(new[] { 2, 0, 1, 0, 1 }, Counts(result));
        Assert.Equal(3, llm.Requests.Count);
        Assert.Contains("did not contain JSON", Assert.Single(result.Errors));
        Assert.Collection(await Segments(doc),
            s => Assert.True(string.IsNullOrEmpty(s.TargetText)),
            s => AssertTranslation(s, "AI: Second", SegmentStatus.Draft));
    }

    [Fact]
    public async Task PartialResponse_RetriesOnlyMissingIdsAndAcceptsArray()
    {
        var doc = await Import("First\nSecond");
        var llm = new FakeLlm((_, request, _) => JsonSerializer.Serialize(new[] { Translation(Items(request)[0]) }));

        var result = await Run(doc, Ai, llm);

        Assert.Equal(new[] { 2, 0, 2, 0, 0 }, Counts(result));
        Assert.Empty(result.Errors);
        Assert.Collection(llm.Requests,
            request => Assert.Equal(2, Items(request).Length),
            request => Assert.Equal("Second", Source(Assert.Single(Items(request)))));
    }

    [Fact]
    public async Task CancellationDuringBatch_PreservesPriorWrites()
    {
        var doc = await Import("First\nSecond\nThird");
        using var cancellation = new CancellationTokenSource();
        var llm = new FakeLlm((call, request, token) =>
        {
            if (call == 2)
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }
            return Translate(request);
        });

        var result = await Run(doc, Ai with { AiBatchSize = 1 }, llm, token: cancellation.Token);

        Assert.True(result.WasCancelled);
        Assert.Equal(new[] { 3, 0, 1, 0, 0 }, Counts(result));
        Assert.Empty(result.Errors);
        Assert.Equal(2, llm.Requests.Count);
        Assert.Collection(await Segments(doc),
            s => AssertTranslation(s, "AI: First", SegmentStatus.Draft),
            s => Assert.True(string.IsNullOrEmpty(s.TargetText)),
            s => Assert.True(string.IsNullOrEmpty(s.TargetText)));
    }

    [Fact]
    public async Task MissingModel_ReportsAllRemainingCandidatesAndCompletes()
    {
        var doc = await Import("Exact phrase\nFirst\nSecond");
        await AddTm("Exact phrase", "Exact translation");
        var progress = new ProgressRecorder();
        var llm = new FakeLlm((_, _, _) => throw new InvalidOperationException("Unexpected model call."));

        var result = await Run(doc, Ai with { EnableTmPreFill = true, LlmOptions = null }, llm, progress);

        Assert.Equal(new[] { 3, 1, 0, 0, 2 }, Counts(result));
        Assert.Equal("AI model is not configured.", Assert.Single(result.Errors));
        Assert.Empty(llm.Requests);
        Assert.Equal(new PreTranslationProgress(PreTranslationStage.Completed, doc.Id, doc.Name, 3, 3, 1, 0, 0, 2),
            progress.Updates[^1]);
    }

    private async Task<DocumentDto> Import(string content, string name = "source.txt")
    {
        var project = await _workspace.CreateProject();
        var path = await _workspace.WriteTxt(content, name: name);
        var imported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(project.Id, path));
        return imported.Document;
    }

    private Task<IReadOnlyList<SegmentDto>> Segments(DocumentDto doc) =>
        _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(SegmentCommandNames.List, new(doc.Id));

    private Task<TmEntryDto> AddTm(string source, string target) =>
        _workspace.Execute<UpsertTmInput, TmEntryDto>(TmCommandNames.Upsert, new("en", "zh", source, target));

    private Task<PreTranslationResult> Run(DocumentDto doc, PreTranslationOptions options,
        FakeLlm? llm = null, IProgress<PreTranslationProgress>? progress = null, CancellationToken token = default) =>
        new ProjectPreTranslationService(_workspace.Runtime, llm)
            .PreTranslateDocumentsAsync(doc.ProjectId, [doc.Id], options, progress, token);

    private static int[] Counts(PreTranslationResult result) =>
        [result.TotalSegments, result.TmFilledCount, result.AiFilledCount, result.SkippedCount, result.FailedCount];

    private static void AssertTranslation(SegmentDto segment, string target, SegmentStatus status)
    {
        Assert.Equal(target, segment.TargetText);
        Assert.Equal(status, segment.Status);
    }

    private static JsonElement[] Items(JsonElement request) => request.GetProperty("items").EnumerateArray().ToArray();

    private static string? Source(JsonElement item) => item.GetProperty("source").GetString();

    private static object Translation(JsonElement item) =>
        new { id = item.GetProperty("id").GetString(), target = $"AI: {Source(item)}" };

    private static string Translate(JsonElement request) =>
        JsonSerializer.Serialize(new { translations = Items(request).Select(Translation) });

    public void Dispose() => _workspace.Dispose();

    private sealed class FakeLlm(Func<int, JsonElement, CancellationToken, string> respond) : ILlmClient
    {
        public List<JsonElement> Requests { get; } = [];

        public Task<LlmCompletionResult> StreamCompletionAsync(
            AgentLlmOptions options, IReadOnlyList<AgentMessage> messages,
            IReadOnlyList<AgentToolDefinition> tools, Action<string>? onTextDelta, CancellationToken cancellationToken)
        {
            Assert.Empty(tools);
            Assert.Collection(messages, system => Assert.Equal("system", system.Role), user => Assert.Equal("user", user.Role));
            using var request = JsonDocument.Parse(messages[1].Content!);
            Requests.Add(request.RootElement.Clone());
            return Task.FromResult(new LlmCompletionResult(respond(Requests.Count, request.RootElement, cancellationToken), []));
        }
    }

    private sealed class ProgressRecorder : IProgress<PreTranslationProgress>
    {
        public List<PreTranslationProgress> Updates { get; } = [];
        public void Report(PreTranslationProgress value) => Updates.Add(value);
    }
}
