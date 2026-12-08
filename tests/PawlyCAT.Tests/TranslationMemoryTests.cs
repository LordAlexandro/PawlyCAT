using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using PawlyCAT.Core;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TranslationMemory;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PawlyCAT.Tests;

public sealed class TranslationMemoryTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();

    [Fact]
    public async Task DefaultTmDatabaseIsSiblingAndCanBeOverriddenAndIsolated()
    {
        var defaultRuntime = new PawlyCATRuntime(_workspace.DatabasePath);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(_workspace.DatabasePath)!, "pawlycat-tm.db"), defaultRuntime.TmDatabasePath);
        var custom = Path.Combine(_workspace.DirectoryPath, "custom-tm.db");
        var runtime = new PawlyCATRuntime(_workspace.DatabasePath, custom);
        var entry = await runtime.Commands.ExecuteAsync<UpsertTmInput, TmEntryDto>(TmCommandNames.Upsert, new("en", "zh", "isolated", "隔离"));
        Assert.True(entry.Success, entry.Error?.Message);
        var entries = await defaultRuntime.Commands.ExecuteAsync<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new());
        Assert.Empty(entries.Data!);
        Assert.True(File.Exists(custom));
        Assert.True(File.Exists(defaultRuntime.TmDatabasePath));
        Assert.Equal(Path.GetFullPath(custom), runtime.TmDatabasePath);
    }

    [Fact]
    public async Task UpsertUpdatesSameNormalizedKeyAndIncrementsUsageButSeparatesPairs()
    {
        var first = await Upsert("en", "zh", " Hello ", "你好", "manual");
        var second = await Upsert("EN", "ZH", "hello", "您好", "segment.confirm");
        Assert.Equal(first.Id, second.Id);
        Assert.Equal("hello", second.SourceText);
        Assert.Equal("您好", second.TargetText);
        Assert.Equal("segment.confirm", second.Origin);
        Assert.Equal(2, second.UsageCount);
        Assert.Equal("en", second.SourceLang);
        Assert.Equal("zh", second.TargetLang);
        var otherPair = await Upsert("en", "fr", "hello", "bonjour");
        Assert.NotEqual(second.Id, otherPair.Id);
        var entries = await List();
        Assert.Equal(2, entries.Count);
        Assert.Equal(1, entries.Single(entry => entry.TargetLang == "fr").UsageCount);
    }

    [Fact]
    public async Task ExactNormalizedAndFuzzyMatchesSortByScoreUsageAndUpdatedAt()
    {
        var exactEntry = await Upsert("en", "zh", "Hello world", "你好世界");
        var similar = await Upsert("en", "zh", "Hello worlds", "你好世界们");
        var merged = await Upsert("en", "zh", "HELLO WORLD", "重复结果");
        Assert.Equal(exactEntry.Id, merged.Id);
        Assert.Equal(2, merged.UsageCount);
        var exact = await _workspace.Runtime.Commands.ExecuteAsync<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search,
            new("Hello world", "en", "zh", 0, 10));
        Assert.True(exact.Success, exact.Error?.Message);
        Assert.Equal(99, exact.Data![0].MatchPercent);
        Assert.Equal("重复结果", exact.Data[0].Entry.TargetText);
        Assert.Equal(92, exact.Data[1].MatchPercent);
        Assert.Equal(2, exact.Data[0].Entry.UsageCount);
        var fuzzy = await _workspace.Runtime.Commands.ExecuteAsync<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search,
            new("Hello word", "en", "zh", 50, 10));
        Assert.Contains(fuzzy.Data!, match => match.Entry.Id == similar.Id);
        var fuzzyMatches = fuzzy.Data!;
        Assert.All(fuzzyMatches, match => Assert.InRange(match.MatchPercent, 50, 100));
        Assert.Equal(fuzzyMatches.OrderByDescending(match => match.MatchPercent).ThenByDescending(match => match.Entry.UsageCount)
            .ThenByDescending(match => match.Entry.UpdatedAt).Select(match => match.Entry.Id), fuzzyMatches.Select(match => match.Entry.Id));
    }

    [Fact]
    public async Task TaggedTextMatchingIgnoresProtectedMarkupAndPreservesEntryText()
    {
        var entry = await Upsert("en", "zh", "<g id=\"1\">Bold</g><x id=\"2\"/><g id=\"3\">text</g>", "加粗文本");
        var result = await _workspace.Runtime.Commands.ExecuteAsync<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search,
            new("Bold<x id=\"9\"/>text", "en", "zh", 100, 10));
        Assert.True(result.Success, result.Error?.Message);
        var taggedMatch = Assert.Single(result.Data!);
        Assert.Equal(100, taggedMatch.MatchPercent);
        Assert.Equal(entry.SourceText, taggedMatch.Entry.SourceText);

        var plainExact = await _workspace.Runtime.Commands.ExecuteAsync<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search,
            new("Boldtext", "en", "zh", 100, 10));
        Assert.Equal(100, Assert.Single(plainExact.Data!).MatchPercent);

        var caseDiff = await _workspace.Runtime.Commands.ExecuteAsync<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search,
            new("boldtext", "en", "zh", 99, 10));
        Assert.Equal(99, Assert.Single(caseDiff.Data!).MatchPercent);

        var fuzzyScoreWithTags = TmMatcher.MatchPercent(entry.SourceText, "Boldtexts");
        var fuzzyScorePlain = TmMatcher.MatchPercent("Boldtext", "Boldtexts");
        Assert.Equal(fuzzyScorePlain, fuzzyScoreWithTags);
        Assert.Equal(100, TmMatcher.MatchPercent("<x id=\"1\"/><g id=\"2\">● ROS</g><g id=\"3\">支持</g>", "● ROS支持"));

        Assert.Equal("HELLO", TmMatcher.Normalize("  Hello  "));
        Assert.Equal("Boldtext", TmMatcher.PlainText(entry.SourceText));
    }

    [Fact]
    public async Task OfficeConfirmWritesCleanVisibleTextToTmAndDeduplicatesWithPlainTxt()
    {
        var project = await _workspace.CreateProject();
        var docxPath = _workspace.PathFor("plain-runs.docx");
        using (var doc = WordprocessingDocument.Create(docxPath, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new W.Document(new W.Body(
                new W.Paragraph(
                    new W.Run(new W.RunProperties(new W.Bold()), new W.Text("PlainOne ")),
                    new W.Run(new W.Text("PlainTwo")))));
        }

        var officeImported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(project.Id, docxPath));
        var officeSegment = (await _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, new(officeImported.Document.Id)))[0];
        Assert.True(officeSegment.HasTags);

        TmEntryUpsertedEvent? officeUpserted = null;
        _workspace.Runtime.Events.Subscribe<TmEntryUpsertedEvent>(e => officeUpserted = e);

        await _workspace.Execute<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm,
            new(officeSegment.Id, """<g id="1">双段加粗</g><g id="2"></g>"""));

        Assert.NotNull(officeUpserted);
        Assert.Equal("PlainOne PlainTwo", officeUpserted!.Entry.SourceText);
        Assert.Equal("双段加粗", officeUpserted.Entry.TargetText);
        Assert.Equal(1, officeUpserted.Entry.UsageCount);

        var txtImported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(project.Id, await _workspace.WriteTxt("PlainOne PlainTwo")));
        var txtSegment = (await _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, new(txtImported.Document.Id)))[0];

        var tmSearch = await _workspace.Execute<SearchTmInput, IReadOnlyList<TmMatchDto>>(
            TmCommandNames.Search, new(txtSegment.SourceText, "en", "zh", 100, 10, project.Id));
        var match = Assert.Single(tmSearch);
        Assert.Equal(100, match.MatchPercent);
        Assert.Equal(officeUpserted.Entry.Id, match.Entry.Id);

        TmEntryUpsertedEvent? txtUpserted = null;
        _workspace.Runtime.Events.Subscribe<TmEntryUpsertedEvent>(e => txtUpserted = e);
        await _workspace.Execute<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, new(txtSegment.Id, "双段加粗"));

        Assert.NotNull(txtUpserted);
        Assert.Equal(officeUpserted.Entry.Id, txtUpserted!.Entry.Id);
        Assert.Equal(2, txtUpserted.Entry.UsageCount);
    }

    [Fact]
    public async Task ListFiltersLanguagesAndTextAndLimitsResults()
    {
        await Upsert("en", "zh", "alpha", "甲");
        await Upsert("en", "zh", "alphabet", "乙");
        await Upsert("en", "fr", "alpha", "a");
        var filtered = await _workspace.Runtime.Commands.ExecuteAsync<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List,
            new("en", "zh", "alpha", 1));
        Assert.True(filtered.Success, filtered.Error?.Message);
        Assert.Single(filtered.Data!);
        Assert.Contains("alpha", filtered.Data![0].SourceText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, (await List()).Count);
    }

    [Fact]
    public async Task ConfirmAutomaticallyUpsertsTmWithProjectLanguagesAndPublishesEvent()
    {
        var project = await _workspace.CreateProject();
        var imported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>(DocumentCommandNames.Import,
            new(project.Id, await _workspace.WriteTxt("Source sentence")));
        var segment = (await _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(SegmentCommandNames.List,
            new(imported.Document.Id)))[0];
        TmEntryUpsertedEvent? upsertedEvent = null;
        _workspace.Runtime.Events.Subscribe<TmEntryUpsertedEvent>(value => upsertedEvent = value);
        var confirmed = await _workspace.Execute<ConfirmSegmentInput, SegmentDto>(SegmentCommandNames.Confirm, new(segment.Id, "译文"));
        Assert.Equal(SegmentStatus.Confirmed, confirmed.Status);
        Assert.Equal("译文", upsertedEvent!.Entry.TargetText);
        Assert.Equal(project.Id, upsertedEvent.Entry.ProjectId);
        Assert.Equal("segment.confirm", upsertedEvent.Entry.Origin);
        Assert.Equal("en", upsertedEvent.Entry.SourceLang);
        Assert.Equal("zh", upsertedEvent.Entry.TargetLang);
        Assert.Equal(segment.SourceText, (await List()).Single().SourceText);
        await _workspace.Execute<ConfirmSegmentInput, SegmentDto>(SegmentCommandNames.Confirm, new(segment.Id, "更新译文"));
        Assert.Equal(2, (await List()).Single().UsageCount);
    }

    [Fact]
    public async Task EmptyConfirmationDoesNotUpsertAndDeletePublishesAndPersists()
    {
        var project = await _workspace.CreateProject();
        var imported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>(DocumentCommandNames.Import,
            new(project.Id, await _workspace.WriteTxt("source")));
        var segment = (await _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(SegmentCommandNames.List, new(imported.Document.Id)))[0];
        await _workspace.Execute<ConfirmSegmentInput, SegmentDto>(SegmentCommandNames.Confirm, new(segment.Id, ""));
        Assert.Empty(await List());
        var entry = await Upsert("en", "zh", "to delete", "删除");
        TmEntryDeletedEvent? deletedEvent = null;
        _workspace.Runtime.Events.Subscribe<TmEntryDeletedEvent>(value => deletedEvent = value);
        var deleted = await _workspace.Execute<DeleteTmInput, DeleteTmResult>(TmCommandNames.Delete, new(entry.Id));
        Assert.Equal(entry.Id, deleted.Id);
        Assert.Equal(entry.Id, deletedEvent!.Id);
        Assert.Empty(await List());
        var missing = await _workspace.Runtime.Commands.ExecuteAsync<DeleteTmInput, DeleteTmResult>(TmCommandNames.Delete, new(entry.Id));
        Assert.Equal("tm_entry_not_found", missing.Error!.Code);
    }

    [Fact]
    public async Task ValidationAndJsonSchemasCoverTmCommands()
    {
        var definitions = _workspace.Runtime.Commands.ExportDefinitions();
        Assert.Equal(39, definitions.Count);
        Assert.Contains("sourceText", Assert.Single(definitions, definition => definition.Name == TmCommandNames.Search).InputSchema.ToJsonString());
        foreach (var input in new[] { new SearchTmInput("text", "en", "zh", -1, 10), new SearchTmInput("text", "en", "zh", 50, 0) })
        {
            var result = await _workspace.Runtime.Commands.ExecuteAsync<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search, input);
            Assert.Equal("validation_error", result.Error!.Code);
        }
        var bad = await _workspace.Runtime.Commands.ExecuteJsonAsync(TmCommandNames.Upsert,
            "{\"sourceLang\":\"en\",\"targetLang\":\"zh\",\"sourceText\":\"a\",\"targetText\":\"b\",\"unknown\":1}");
        Assert.Equal("validation_error", bad.Error!.Code);
    }

    private async Task<TmEntryDto> Upsert(string sourceLang, string targetLang, string source, string target, string? origin = null)
    {
        var result = await _workspace.Runtime.Commands.ExecuteAsync<UpsertTmInput, TmEntryDto>(TmCommandNames.Upsert,
            new(sourceLang, targetLang, source, target, origin));
        Assert.True(result.Success, result.Error?.Message);
        return result.Data!;
    }
    private async Task<IReadOnlyList<TmEntryDto>> List() =>
        (await _workspace.Runtime.Commands.ExecuteAsync<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new())).Data!;
    public void Dispose() => _workspace.Dispose();
}
