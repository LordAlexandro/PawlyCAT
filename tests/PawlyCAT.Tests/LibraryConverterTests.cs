using System.Text.Json;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.LibraryConverter;

namespace PawlyCAT.Tests;

public sealed class LibraryConverterTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();

    [Fact]
    public async Task TmxResolvesNormalizedDuplicatesBeforeImportAndPreservesMetadata()
    {
        var input = await _workspace.WriteTxt("""
            <?xml version="1.0" encoding="UTF-8"?>
            <tmx version="1.4">
              <header srclang="EN_US"/>
              <body>
                <tu tuid="save-1"><tuv xml:lang="en-US"><seg>Save</seg></tuv><tuv xml:lang="zh-CN"><seg>保存</seg></tuv></tu>
                <tu tuid="save-2"><tuv xml:lang="EN_us"><seg> save </seg></tuv><tuv xml:lang="zh-cn"><seg>保存</seg></tuv></tu>
                <tu tuid="save-3"><tuv xml:lang="en-US"><seg>SAVE</seg></tuv><tuv xml:lang="zh-CN"><seg>另存</seg></tuv></tu>
                <tu tuid="open-1" creationdate="20240102T030405Z" changedate="20240506T070809Z" usagecount="7">
                  <tuv xml:lang="en-US"><seg>Open</seg></tuv><tuv xml:lang="zh-CN"><seg>打开</seg></tuv>
                </tu>
                <tu tuid="missing"><tuv xml:lang="en-US"><seg>Close</seg></tuv></tu>
              </body>
            </tmx>
            """, name: "memory.xml");
        var output = _workspace.PathFor("memory.pawlytm.json");

        var inspect = await Run("inspect", input);
        using var report = ParseReport(inspect, 0);
        var inspection = report.RootElement;
        Assert.Equal("tmx", inspection.GetProperty("format").GetString());
        Assert.Equal("en-us", inspection.GetProperty("sourceLanguage").GetString());
        Assert.Equal("zh-cn", inspection.GetProperty("targetLanguage").GetString());
        Assert.Equal(5, inspection.GetProperty("readCount").GetInt32());
        Assert.Equal(1, inspection.GetProperty("duplicateCount").GetInt32());
        Assert.Equal(1, inspection.GetProperty("missingPairCount").GetInt32());

        var conflict = Assert.Single(inspection.GetProperty("conflicts").EnumerateArray());
        var conflictId = conflict.GetProperty("id").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(conflictId));
        Assert.Equal("SAVE", TmMatcher.Normalize(conflict.GetProperty("source").GetString()!));
        var candidates = conflict.GetProperty("candidates").EnumerateArray().ToDictionary(
            candidate => candidate.GetProperty("target").GetString()!,
            candidate => candidate.GetProperty("records").EnumerateArray().Select(record => record.GetString()).ToArray());
        Assert.Equal(2, candidates.Count);
        Assert.Equal(2, candidates["保存"].Length);
        Assert.Single(candidates["另存"]);

        var unresolved = await Run("convert", input, "--out", output);
        using var unresolvedReport = ParseReport(unresolved, 2);
        Assert.Equal(conflictId, Assert.Single(unresolvedReport.RootElement.GetProperty("conflicts").EnumerateArray()).GetProperty("id").GetString());
        Assert.False(File.Exists(output));

        var choices = await _workspace.WriteTxt(JsonSerializer.Serialize(new Dictionary<string, string> { [conflictId] = "另存" }),
            name: "choices.json");
        using var converted = ParseReport(await Run("convert", input, "--out", output, "--resolutions", choices), 0);
        Assert.Equal(2, converted.RootElement.GetProperty("entryCount").GetInt32());
        using var package = await AssertPackage(output, "tm");

        var imported = await _workspace.Execute<ImportTmLibraryInput, ImportTmLibraryResult>(TmCommandNames.LibraryImport, new(output));
        Assert.Equal(2, imported.ImportedCount);
        Assert.Equal("en-us", imported.Library.SourceLang);
        Assert.Equal("zh-cn", imported.Library.TargetLang);
        var entries = await _workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new(LibraryId: imported.Library.Id));
        Assert.Equal("另存", Assert.Single(entries, entry => entry.SourceNormalized == "SAVE").TargetText);
        var open = Assert.Single(entries, entry => entry.SourceText == "Open");
        Assert.Equal("打开", open.TargetText);
        Assert.Equal(7, open.UsageCount);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), open.CreatedAt);
        Assert.Equal(new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero), open.UpdatedAt);
        Assert.False(string.IsNullOrWhiteSpace(open.Origin));
    }

    [Fact]
    public async Task TmxFlattensRecognizedFormattingAndRequiresConsentToSkipPlaceholders()
    {
        var input = await _workspace.WriteTxt("""
            <tmx version="1.4">
              <header srclang="en-US"/>
              <body>
                <tu tuid="format">
                  <tuv xml:lang="en-US"><seg>Click <bpt i="1" type="bold">&lt;b&gt;</bpt>Save<ept i="1">&lt;/b&gt;</ept>.</seg></tuv>
                  <tuv xml:lang="zh-CN"><seg>点击<bpt i="1" type="bold">&lt;b&gt;</bpt>保存<ept i="1">&lt;/b&gt;</ept>。</seg></tuv>
                </tu>
                <tu tuid="placeholder">
                  <tuv xml:lang="en-US"><seg>Hello, <ph x="1">&lt;name/&gt;</ph>!</seg></tuv>
                  <tuv xml:lang="zh-CN"><seg>你好，<ph x="1">&lt;name/&gt;</ph>！</seg></tuv>
                </tu>
              </body>
            </tmx>
            """, name: "tags.tmx");
        var output = _workspace.PathFor("tags.pawlytm.json");
        var sourceBytes = await File.ReadAllBytesAsync(input);

        using var blocked = ParseReport(await Run("convert", input, "--out", output), 2);
        Assert.Equal(1, blocked.RootElement.GetProperty("skippedCount").GetInt32());
        Assert.NotEmpty(blocked.RootElement.GetProperty("issues").EnumerateArray());
        Assert.False(File.Exists(output));

        using var converted = ParseReport(await Run("convert", input, "--out", output, "--allow-skips"), 0);
        Assert.Equal(1, converted.RootElement.GetProperty("entryCount").GetInt32());
        Assert.Equal(1, converted.RootElement.GetProperty("skippedCount").GetInt32());
        using var package = await AssertPackage(output, "tm");
        var entry = Assert.Single(package.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Equal("Click Save.", entry.GetProperty("sourceText").GetString());
        Assert.Equal("点击保存。", entry.GetProperty("targetText").GetString());
        Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(input));
    }

    [Fact]
    public async Task MultiTermRequiresDirectionAndImportsSynonymsAndSupportedMetadata()
    {
        var input = await _workspace.WriteTxt("""
            <mtf>
              <conceptGrp>
                <concept>17</concept>
                <descripGrp><descrip type="Domain">Software</descrip></descripGrp>
                <descripGrp><descrip type="Note">Shown in the menu</descrip></descripGrp>
                <languageGrp>
                  <language lang="en_US" type="English"/>
                  <termGrp><term>Save As</term><descripGrp><descrip type="Case sensitive">true</descrip></descripGrp></termGrp>
                  <termGrp><term>Save a Copy</term></termGrp>
                </languageGrp>
                <languageGrp>
                  <language lang="zh_CN" type="Chinese"/>
                  <termGrp><term>另存为</term></termGrp>
                  <termGrp><term>另存资料</term><descripGrp><descrip type="Forbidden">true</descrip></descripGrp></termGrp>
                </languageGrp>
                <languageGrp><language lang="es_ES" type="Spanish"/><termGrp><term>Guardar como</term></termGrp></languageGrp>
              </conceptGrp>
            </mtf>
            """, name: "terms.xml");
        var output = _workspace.PathFor("terms.pawlytb.json");

        using var ambiguous = ParseReport(await Run("convert", input, "--out", output), 2);
        Assert.Equal("multiterm-xml", ambiguous.RootElement.GetProperty("format").GetString());
        var languages = ambiguous.RootElement.GetProperty("languages").EnumerateArray().Select(language => language.GetString());
        Assert.Equal(new[] { "en-us", "es-es", "zh-cn" }, languages.Order(StringComparer.Ordinal));
        Assert.False(File.Exists(output));

        using var converted = ParseReport(await Run("convert", input, "--out", output, "--source", "en_US", "--target", "zh-cn",
            "--output-source", "en", "--output-target", "zh"), 0);
        Assert.Equal(2, converted.RootElement.GetProperty("entryCount").GetInt32());
        Assert.Empty(converted.RootElement.GetProperty("conflicts").EnumerateArray());
        using var package = await AssertPackage(output, "tb");

        var imported = await _workspace.Execute<ImportTbLibraryInput, ImportTbLibraryResult>(TbCommandNames.LibraryImport, new(output));
        Assert.Equal(2, imported.ImportedCount);
        Assert.Equal("en", imported.Library.SourceLang);
        Assert.Equal("zh", imported.Library.TargetLang);
        var entries = await _workspace.Execute<ListTbInput, IReadOnlyList<TbEntryDto>>(TbCommandNames.List, new(LibraryId: imported.Library.Id));
        Assert.All(entries, entry =>
        {
            Assert.Equal("另存为", entry.TargetTerm);
            Assert.Equal("en", entry.SourceLang);
            Assert.Equal("zh", entry.TargetLang);
        });
        var saveAs = Assert.Single(entries, entry => entry.SourceTerm == "Save As");
        Assert.True(saveAs.CaseSensitive);
        Assert.Equal("Software", saveAs.Domain);
        Assert.Equal("Shown in the menu", saveAs.Note);
        Assert.False(Assert.Single(entries, entry => entry.SourceTerm == "Save a Copy").CaseSensitive);
    }

    [Fact]
    public async Task TmxWithMultipleTargetDialectsRequiresExplicitDirection()
    {
        var input = await _workspace.WriteTxt("""
            <tmx version="1.4">
              <header srclang="en-US"/>
              <body><tu>
                <tuv xml:lang="en-US"><seg>Color</seg></tuv>
                <tuv xml:lang="es-ES"><seg>Tono</seg></tuv>
                <tuv xml:lang="es-MX"><seg>Color</seg></tuv>
              </tu></body>
            </tmx>
            """, name: "dialects.tmx");
        var output = _workspace.PathFor("dialects.pawlytm.json");

        using var ambiguous = ParseReport(await Run("convert", input, "--out", output), 2);
        Assert.False(File.Exists(output));

        using var converted = ParseReport(await Run("convert", input, "--out", output, "--source", "en-us", "--target", "es-mx"), 0);
        using var package = await AssertPackage(output, "tm");
        var entry = Assert.Single(package.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Equal("es-mx", entry.GetProperty("targetLang").GetString());
        Assert.Equal("Color", entry.GetProperty("targetText").GetString());
    }

    [Fact]
    public async Task ConversionPreservesExistingOutputUntilOverwriteIsAuthorized()
    {
        var input = await _workspace.WriteTxt("""
            <tmx version="1.4"><header srclang="en"/><body><tu>
              <tuv xml:lang="en"><seg>Term</seg></tuv><tuv xml:lang="fr"><seg>Terme</seg></tuv>
            </tu></body></tmx>
            """, name: "existing.tmx");
        var output = await _workspace.WriteTxt("original content", bom: true, name: "existing.pawlytm.json");
        var existingBytes = await File.ReadAllBytesAsync(output);

        var refusal = await Run("convert", input, "--out", output);
        Assert.NotEqual(0, refusal.ExitCode);
        Assert.Equal(existingBytes, await File.ReadAllBytesAsync(output));

        using var converted = ParseReport(await Run("convert", input, "--out", output, "--overwrite"), 0);
        using var package = await AssertPackage(output, "tm");
        Assert.Single(package.RootElement.GetProperty("entries").EnumerateArray());
    }

    [Fact]
    public async Task MalformedXmlCannotReplaceExistingOutput()
    {
        var input = await _workspace.WriteTxt("""
            <tmx version="1.4"><header srclang="en"/><body><tu>
              <tuv xml:lang="en"><seg>Term</seg></tuv><tuv xml:lang="fr"><seg>Terme</seg></tuv>
            </tu></body></tmx><
            """, name: "malformed.tmx");
        var output = await _workspace.WriteTxt("original content", name: "malformed.pawlytm.json");
        var existingBytes = await File.ReadAllBytesAsync(output);

        var failure = await Run("convert", input, "--out", output, "--overwrite");
        Assert.Equal(1, failure.ExitCode);
        Assert.Equal(existingBytes, await File.ReadAllBytesAsync(output));
    }

    private static async Task<(int ExitCode, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await ConverterCommand.RunAsync(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private static JsonDocument ParseReport((int ExitCode, string Output, string Error) result, int expectedExitCode)
    {
        Assert.True(expectedExitCode == result.ExitCode, $"Expected exit {expectedExitCode}, got {result.ExitCode}.\n{result.Error}\n{result.Output}");
        return JsonDocument.Parse(result.Output);
    }

    private static async Task<JsonDocument> AssertPackage(string path, string kind)
    {
        var package = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        Assert.Equal(1, package.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(kind, package.RootElement.GetProperty("kind").GetString());
        return package;
    }

    public void Dispose() => _workspace.Dispose();
}
