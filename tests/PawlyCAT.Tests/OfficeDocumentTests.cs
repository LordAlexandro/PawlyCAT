using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Data.Sqlite;
using PawlyCAT.Cli;
using PawlyCAT.Core;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Segments;
using W = DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using A = DocumentFormat.OpenXml.Drawing;

namespace PawlyCAT.Tests;

public sealed class OfficeDocumentTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();

    [Theory]
    [InlineData("docx", 3)]
    [InlineData("xlsx", 4)]
    [InlineData("pptx", 3)]
    public async Task ImportAndUntranslatedExportPreserveOriginalPackageBytes(string format, int count)
    {
        var (imported, original) = await Import(format);
        Assert.Equal(count, imported.SegmentCount);
        Assert.Equal(format, imported.Document.Format);
        var segments = await Segments(imported.Document.Id);
        Assert.All(segments, segment => Assert.False(string.IsNullOrEmpty(segment.Location)));
        Assert.True(segments[0].HasTags);
        Assert.Contains("<g id=\"1\">", segments[0].SourceText, StringComparison.Ordinal);
        // Original path is unnecessary after import: the entire source package is stored in SQLite.
        File.Delete(imported.Document.SourcePath!);
        var exported = await Export(imported.Document.Id, format);
        Assert.Equal(original, await File.ReadAllBytesAsync(exported.OutputPath));
        var runtime = new PawlyCATRuntime(_workspace.DatabasePath);
        var persisted = await runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>("segment.list", new(imported.Document.Id));
        Assert.Equal(segments[0], persisted.Data![0]);
        using var connection = Connection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_blob FROM documents WHERE id = $id";
        command.Parameters.AddWithValue("$id", imported.Document.Id);
        Assert.Equal(original, (byte[])(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task WordTranslationsRetainRunsHyperlinksTabsBreaksTablesHeadersImagesAndStyles()
    {
        var (imported, original) = await Import("docx");
        var segments = await Segments(imported.Document.Id);
        Assert.Contains("<x id=", segments[0].SourceText, StringComparison.Ordinal);
        await Confirm(segments[0], segments[0].SourceText.Replace("Bold", "加粗").Replace("Italic", "斜体").Replace("Link", "链接"));
        await Confirm(segments[1], "表格译文");
        await Confirm(segments[2], "页眉译文");
        var exported = await Export(imported.Document.Id, "docx");
        using var package = WordprocessingDocument.Open(exported.OutputPath, false);
        var main = package.MainDocumentPart!;
        var paragraph = main.Document!.Body!.Elements<W.Paragraph>().First();
        Assert.Equal("加粗", paragraph.Descendants<W.Text>().First().Text);
        Assert.NotNull(paragraph.Elements<W.Run>().First().RunProperties!.Bold);
        var italic = paragraph.Elements<W.Run>().ElementAt(1);
        Assert.NotNull(italic.RunProperties!.Italic);
        Assert.Equal("FF0000", italic.RunProperties.Color!.Val!.Value);
        Assert.Single(paragraph.Descendants<W.TabChar>());
        Assert.Single(paragraph.Descendants<W.Break>());
        Assert.Equal("链接", paragraph.Elements<W.Hyperlink>().Single().InnerText);
        Assert.Equal("https://example.com/", main.HyperlinkRelationships.Single().Uri.AbsoluteUri);
        Assert.Equal("表格译文", main.Document!.Descendants<W.TableCell>().Single().InnerText);
        Assert.Equal("页眉译文", main.HeaderParts.Single().Header!.InnerText);
        Assert.Single(main.ImageParts);
        AssertUnchangedEntries(original, await File.ReadAllBytesAsync(exported.OutputPath), "word/document.xml", "word/header1.xml");
        AssertNoNewValidationErrors(original, await File.ReadAllBytesAsync(exported.OutputPath), "docx");
    }

    [Fact]
    public async Task SpreadsheetTranslationsAreCellLocalAndPreserveNumbersFormulasStylesAndSharedStrings()
    {
        var (imported, original) = await Import("xlsx");
        var segments = await Segments(imported.Document.Id);
        Assert.Equal(new[] { "Sheet1!A1", "Sheet1!B1", "Sheet1!E1", "Sheet1!F1" }, segments.Select(segment => segment.Location));
        Assert.DoesNotContain(segments, segment => segment.SourceText is "42" or "84" or "C1*2");
        await Confirm(segments[0], segments[0].SourceText.Replace("Shared bold", "共享加粗").Replace("shared italic", "共享斜体"));
        await Confirm(segments[1], "内联译文");
        await Confirm(segments[3], "普通文本");
        var exported = await Export(imported.Document.Id, "xlsx");
        using var package = SpreadsheetDocument.Open(exported.OutputPath, false);
        var cells = package.WorkbookPart!.WorksheetParts.Single().Worksheet!.Descendants<S.Cell>().ToDictionary(cell => cell.CellReference!.Value!);
        Assert.Equal("共享加粗共享斜体", cells["A1"].InlineString!.InnerText);
        Assert.Equal(S.CellValues.InlineString, cells["A1"].DataType!.Value);
        Assert.NotNull(cells["A1"].InlineString!.Elements<S.Run>().First().RunProperties!.GetFirstChild<S.Bold>());
        Assert.NotNull(cells["A1"].InlineString!.Elements<S.Run>().Last().RunProperties!.GetFirstChild<S.Italic>());
        Assert.Equal("FFFF0000", cells["A1"].InlineString!.Elements<S.Run>().Last().RunProperties!.GetFirstChild<S.Color>()!.Rgb!.Value);
        Assert.Equal(0U, cells["A1"].StyleIndex!.Value);
        Assert.Equal("内联译文", cells["B1"].InlineString!.InnerText);
        Assert.Equal("42", cells["C1"].CellValue!.Text);
        Assert.Equal("C1*2", cells["D1"].CellFormula!.Text);
        Assert.Equal("84", cells["D1"].CellValue!.Text);
        // E1 shares the original string with A1; translating A1 must not overwrite E1.
        Assert.Equal(S.CellValues.SharedString, cells["E1"].DataType!.Value);
        Assert.Equal("0", cells["E1"].CellValue!.Text);
        Assert.Equal("Shared boldshared italic", package.WorkbookPart.SharedStringTablePart!.SharedStringTable!.InnerText);
        Assert.Equal("普通文本", cells["F1"].InlineString!.InnerText);
        AssertUnchangedEntries(original, await File.ReadAllBytesAsync(exported.OutputPath), "xl/worksheets/sheet1.xml");
        AssertNoNewValidationErrors(original, await File.ReadAllBytesAsync(exported.OutputPath), "xlsx");
    }

    [Fact]
    public async Task PresentationMaintainsSlideOrderRunPropertiesAndBreaks()
    {
        var (imported, original) = await Import("pptx");
        var segments = await Segments(imported.Document.Id);
        Assert.StartsWith("Slide 1", segments[0].Location);
        Assert.StartsWith("Slide 1", segments[1].Location);
        Assert.StartsWith("Slide 2", segments[2].Location);
        await Confirm(segments[0], segments[0].SourceText.Replace("Slide 1 bold", "第一页加粗").Replace("italic", "斜体"));
        await Confirm(segments[1], "演示表格译文");
        await Confirm(segments[2], segments[2].SourceText.Replace("Slide 2 bold", "第二页加粗").Replace("italic", "第二页斜体"));
        var exported = await Export(imported.Document.Id, "pptx");
        using var package = PresentationDocument.Open(exported.OutputPath, false);
        var slides = package.PresentationPart!.Presentation!.SlideIdList!.Elements<DocumentFormat.OpenXml.Presentation.SlideId>()
            .Select(id => (SlidePart)package.PresentationPart.GetPartById(id.RelationshipId!)).ToArray();
        Assert.Equal(2, slides.Length);
        Assert.Equal("第一页加粗斜体", slides[0].Slide!.Descendants<A.Paragraph>().First().InnerText);
        Assert.Equal("演示表格译文", slides[0].Slide!.Descendants<A.TableCell>().Single().InnerText);
        Assert.Equal("第二页加粗第二页斜体", slides[1].Slide!.Descendants<A.Paragraph>().Single().InnerText);
        Assert.True(slides[0].Slide!.Descendants<A.Run>().First().RunProperties!.Bold!.Value);
        Assert.True(slides[0].Slide!.Descendants<A.Paragraph>().First().Elements<A.Run>().Last().RunProperties!.Italic!.Value);
        Assert.Single(slides[0].Slide!.Descendants<A.Break>());
        AssertUnchangedEntries(original, await File.ReadAllBytesAsync(exported.OutputPath), "ppt/slides/slide1.xml", "ppt/slides/slide2.xml");
        AssertNoNewValidationErrors(original, await File.ReadAllBytesAsync(exported.OutputPath), "pptx");
    }

    [Theory]
    [InlineData("xlsx", "<g id=\"99\">损坏标签</g>", "损坏标签")]
    public async Task DamagedTagsFallBackToPlainTextWithoutDamagingOfficeXml(string format, string target, string expected)
    {
        var (imported, original) = await Import(format);
        var segment = (await Segments(imported.Document.Id))[0];
        await Confirm(segment, target);
        var preflight = await Preflight(imported.Document.Id);
        Assert.Equal(new ExportDocumentPreflightResult(1, 0), preflight);
        var rejected = await _workspace.Runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>("document.export",
            new(imported.Document.Id, _workspace.PathFor("rejected." + format)));
        Assert.Equal("format_loss_confirmation_required", rejected.Error!.Code);
        var exported = await _workspace.Execute<ExportDocumentInput, ExportDocumentResult>("document.export",
            new(imported.Document.Id, _workspace.PathFor("allowed." + format), true));
        var bytes = await File.ReadAllBytesAsync(exported.OutputPath);
        AssertNoNewValidationErrors(original, bytes, format);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        foreach (var entry in archive.Entries.Where(entry => entry.FullName.EndsWith(".xml", StringComparison.Ordinal)))
        {
            using var stream = entry.Open();
            _ = System.Xml.Linq.XDocument.Load(stream);
        }
        using OpenXmlPackage package = Open(bytes, format);
        var actual = package switch
        {
            WordprocessingDocument word => word.MainDocumentPart!.Document!.Body!.Elements<W.Paragraph>().First().InnerText,
            SpreadsheetDocument sheet => sheet.WorkbookPart!.WorksheetParts.Single().Worksheet!.Descendants<S.Cell>().First().InlineString!.InnerText,
            PresentationDocument slides => slides.PresentationPart!.SlideParts.OrderBy(part => part.Uri.ToString()).First().Slide!.Descendants<A.Paragraph>().First().InnerText,
            _ => throw new InvalidOperationException()
        };
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("xlsx")]
    [InlineData("pptx")]
    public async Task CliAutomaticallyUsesGenericImportAndExport(string format)
    {
        var project = await _workspace.CreateProject();
        var source = _workspace.PathFor("cli." + format);
        await File.WriteAllBytesAsync(source, OfficeFixtures.Create(format));
        var imported = await Cli("document", "import", "--project", project.Id, "--file", source);
        var documentId = imported.GetProperty("document").GetProperty("id").GetString()!;
        var segments = await Cli("segment", "list", "--doc", documentId);
        await Cli("segment", "confirm", segments[0].GetProperty("id").GetString()!, "--target", segments[0].GetProperty("sourceText").GetString()!);
        var path = _workspace.PathFor("cli-output." + format);
        await Cli("document", "export", documentId, "--out", path);
        using var package = Open(await File.ReadAllBytesAsync(path), format);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task GenericTxtRemainsCompatibleAndTxtOnlyCommandsRejectOffice()
    {
        var project = await _workspace.CreateProject();
        var imported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>(DocumentCommandNames.Import,
            new(project.Id, await _workspace.WriteTxt("  plain text \n")));
        var exported = await _workspace.Execute<ExportDocumentInput, ExportDocumentResult>(DocumentCommandNames.Export,
            new(imported.Document.Id, _workspace.PathFor("generic.txt")));
        Assert.Equal("  plain text \n", await File.ReadAllTextAsync(exported.OutputPath));
        var (office, _) = await Import("docx");
        var rejected = await _workspace.Runtime.Commands.ExecuteAsync<ExportTxtDocumentInput, ExportDocumentResult>("document.export_txt",
            new(office.Document.Id, _workspace.PathFor("wrong.txt")));
        Assert.Equal("unsupported_format", rejected.Error!.Code);
        var txtImport = await _workspace.Runtime.Commands.ExecuteAsync<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt",
            new(project.Id, office.Document.SourcePath!));
        Assert.Equal("unsupported_format", txtImport.Error!.Code);
    }

    [Theory]
    [InlineData("file.pdf", "unsupported_format")]
    [InlineData("file.docx", "invalid_document")]
    [InlineData("file.xlsx", "invalid_document")]
    [InlineData("file.pptx", "invalid_document")]
    public async Task UnsupportedOrCorruptDocumentsReturnExplicitErrors(string name, string code)
    {
        var project = await _workspace.CreateProject();
        var path = _workspace.PathFor(name);
        await File.WriteAllTextAsync(path, "not an Office package");
        var result = await _workspace.Runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>("document.import", new(project.Id, path));
        Assert.Equal(code, result.Error!.Code);
        Assert.Empty(await _workspace.Execute<ListDocumentsInput, IReadOnlyList<DocumentDto>>("document.list", new(project.Id)));
    }

    [Fact]
    public async Task Slice2SchemaMigratesIdempotentlyAndPreservesTxtTranslations()
    {
        var project = await _workspace.CreateProject();
        var imported = await _workspace.Execute<ImportTxtDocumentInput, ImportDocumentResult>("document.import_txt",
            new(project.Id, await _workspace.WriteTxt("  legacy text  \r\n")));
        var segment = (await Segments(imported.Document.Id))[0];
        await Confirm(segment, "旧库译文");
        // Reproduce the actual Slice 2 columns while keeping its existing project/document/segment rows.
        using (var connection = Connection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "ALTER TABLE documents DROP COLUMN source_blob; ALTER TABLE segments DROP COLUMN context_json;";
            command.ExecuteNonQuery();
        }
        var runtime = new PawlyCATRuntime(_workspace.DatabasePath);
        _ = new PawlyCATRuntime(_workspace.DatabasePath);
        var result = await runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>("document.export",
            new(imported.Document.Id, _workspace.PathFor("legacy.txt")));
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("  旧库译文  \r\n", await File.ReadAllTextAsync(result.Data!.OutputPath));
        var persisted = await runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>("segment.list", new(imported.Document.Id));
        Assert.Equal(SegmentStatus.Confirmed, persisted.Data![0].Status);
        Assert.Null(persisted.Data[0].Location);
        Assert.False(persisted.Data[0].HasTags);
        var officePath = _workspace.PathFor("new.docx");
        await File.WriteAllBytesAsync(officePath, OfficeFixtures.Create("docx"));
        var office = await runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>("document.import", new(project.Id, officePath));
        Assert.True(office.Success, office.Error?.Message);
    }

    [Fact]
    public async Task OfficePlainTextEscapesXmlAndRejectsIllegalXmlCharacters()
    {
        var (imported, original) = await Import("docx");
        var segments = await Segments(imported.Document.Id);
        await Confirm(segments[1], "Text < & > \\\" quoted\n第二行");
        var exported = await Export(imported.Document.Id, "docx");
        using var package = WordprocessingDocument.Open(exported.OutputPath, false);
        Assert.Equal("Text < & > \\\" quoted\n第二行", package.MainDocumentPart!.Document!.Descendants<W.TableCell>().Single().InnerText);
        AssertNoNewValidationErrors(original, await File.ReadAllBytesAsync(exported.OutputPath), "docx");
        var invalid = await _workspace.Runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>("segment.update", new(segments[1].Id, "bad\u0001"));
        Assert.Equal("validation_error", invalid.Error!.Code);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("pptx")]
    public async Task ProtectedMappingsCannotBeOverridden(string format)
    {
        var (imported, _) = await Import(format);
        var segment = (await Segments(imported.Document.Id))[0];
        Assert.Equal(new ExportDocumentPreflightResult(0, 0), await Preflight(imported.Document.Id));
        await Confirm(segment, "plain translation");
        Assert.Equal(new ExportDocumentPreflightResult(1, 1), await Preflight(imported.Document.Id));
        var path = _workspace.PathFor("protected." + format);
        await File.WriteAllTextAsync(path, "existing");
        foreach (var (allow, code) in new[] { (false, "format_loss_confirmation_required"), (true, "protected_content_mapping_required") })
        {
            var result = await _workspace.Runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>("document.export", new(imported.Document.Id, path, allow));
            Assert.Equal(code, result.Error!.Code);
            Assert.Equal("existing", await File.ReadAllTextAsync(path));
        }
        await Confirm(segment, segment.SourceText);
        Assert.Equal(new ExportDocumentPreflightResult(0, 0), await Preflight(imported.Document.Id));
        await Export(imported.Document.Id, format);
    }

    [Theory]
    [InlineData("docx", 1)]
    [InlineData("xlsx", 0)]
    [InlineData("pptx", 1)]
    public async Task PreflightHandlesMixedTranslationsAcrossParts(string format, int protectedCount)
    {
        var (imported, _) = await Import(format);
        var segments = await Segments(imported.Document.Id);
        await Confirm(segments[0], "invalid mapping");
        for (var index = 1; index < segments.Count; index++)
            await Confirm(segments[index], segments[index].SourceText);
        Assert.Equal(new ExportDocumentPreflightResult(1, protectedCount), await Preflight(imported.Document.Id));
        var path = _workspace.PathFor("mixed." + format);
        var strict = await _workspace.Runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>("document.export", new(imported.Document.Id, path));
        Assert.Equal("format_loss_confirmation_required", strict.Error!.Code);
        var allowed = await _workspace.Runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>("document.export", new(imported.Document.Id, path, true));
        if (protectedCount > 0)
        {
            Assert.Equal("protected_content_mapping_required", allowed.Error!.Code);
            Assert.False(File.Exists(path));
        }
        else Assert.True(allowed.Success, allowed.Error?.Message);
    }

    [Fact]
    public async Task PreflightCountsEachTranslatedSegmentAndCliRemainsStrict()
    {
        var (imported, _) = await Import("xlsx");
        var segments = await Segments(imported.Document.Id);
        await Confirm(segments[0], "first");
        await Confirm(segments[2], "second");
        Assert.Equal(new ExportDocumentPreflightResult(2, 0), await Preflight(imported.Document.Id));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var path = _workspace.PathFor("strict.xlsx");
        var code = await CliApplication.RunAsync(["document", "export", imported.Document.Id, "--out", path, "--json", "--db", _workspace.DatabasePath], stdout, stderr);
        Assert.NotEqual(0, code);
        Assert.Contains("format_loss_confirmation_required", stdout + stderr.ToString());
        Assert.False(File.Exists(path));
        await Confirm(segments[0], "");
        Assert.Equal(new ExportDocumentPreflightResult(1, 0), await Preflight(imported.Document.Id));
    }

    [Fact]
    public async Task ImportOptionsFilterWordPartsAndHiddenSheets()
    {
        var project = await _workspace.CreateProject();
        foreach (var format in new[] { "docx", "xlsx" })
        {
            var path = _workspace.PathFor("options." + format);
            await File.WriteAllBytesAsync(path, OfficeFixtures.WithOptionalParts(format));
            var all = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>("document.import", new(project.Id, path));
            var filtered = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>("document.import",
                new(project.Id, path, new(false, false, false)));
            var allText = (await Segments(all.Document.Id)).Select(s => s.SourceText).ToArray();
            var filteredText = (await Segments(filtered.Document.Id)).Select(s => s.SourceText).ToArray();
            if (format == "docx")
            {
                foreach (var text in new[] { "Header text", "Footer text", "Comment text", "Footnote text", "Endnote text" })
                {
                    Assert.Contains(text, allText);
                    Assert.DoesNotContain(text, filteredText);
                }
                var noHeaders = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>("document.import", new(project.Id, path, new(false, true)));
                Assert.Contains((await Segments(noHeaders.Document.Id)), s => s.SourceText == "Comment text");
                var noNotes = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>("document.import", new(project.Id, path, new(true, false)));
                Assert.Contains((await Segments(noNotes.Document.Id)), s => s.SourceText == "Footer text");
            }
            else
            {
                Assert.Contains("Hidden text", allText);
                Assert.Contains("Very hidden text", allText);
                Assert.DoesNotContain("Hidden text", filteredText);
                Assert.DoesNotContain("Very hidden text", filteredText);
                Assert.Contains("Inline text", filteredText);
            }
        }
    }

    private Task<ExportDocumentPreflightResult> Preflight(string id) =>
        _workspace.Execute<ExportDocumentPreflightInput, ExportDocumentPreflightResult>("document.export_preflight", new(id));

    private async Task<(ImportDocumentResult Imported, byte[] Original)> Import(string format)
    {
        var project = await _workspace.CreateProject();
        var bytes = OfficeFixtures.Create(format);
        var path = _workspace.PathFor("source." + format);
        await File.WriteAllBytesAsync(path, bytes);
        var result = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>(DocumentCommandNames.Import, new(project.Id, path));
        return (result, bytes);
    }
    private Task<IReadOnlyList<SegmentDto>> Segments(string id) =>
        _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>("segment.list", new(id));
    private Task<SegmentDto> Confirm(SegmentDto segment, string text) =>
        _workspace.Execute<ConfirmSegmentInput, SegmentDto>("segment.confirm", new(segment.Id, text));
    private Task<ExportDocumentResult> Export(string id, string format) =>
        _workspace.Execute<ExportDocumentInput, ExportDocumentResult>("document.export", new(id, _workspace.PathFor("output." + format)));
    private SqliteConnection Connection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _workspace.DatabasePath, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
    private async Task<JsonElement> Cli(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await CliApplication.RunAsync([.. args, "--json", "--db", _workspace.DatabasePath], stdout, stderr);
        Assert.True(code == 0, stderr.ToString());
        using var json = JsonDocument.Parse(stdout.ToString());
        return json.RootElement.GetProperty("data").Clone();
    }
    private static OpenXmlPackage Open(byte[] bytes, string format) => format switch
    {
        "docx" => WordprocessingDocument.Open(new MemoryStream(bytes), false),
        "xlsx" => SpreadsheetDocument.Open(new MemoryStream(bytes), false),
        _ => PresentationDocument.Open(new MemoryStream(bytes), false)
    };
    private static void AssertNoNewValidationErrors(byte[] source, byte[] target, string format)
    {
        using var original = Open(source, format);
        using var exported = Open(target, format);
        var validator = new OpenXmlValidator();
        Assert.Empty(validator.Validate(original).Select(error => error.Description));
        Assert.Empty(validator.Validate(exported).Select(error => error.Description));
    }
    private static void AssertUnchangedEntries(byte[] source, byte[] target, params string[] changed)
    {
        using var original = new ZipArchive(new MemoryStream(source));
        using var exported = new ZipArchive(new MemoryStream(target));
        Assert.Equal(original.Entries.Select(entry => entry.FullName).Order(), exported.Entries.Select(entry => entry.FullName).Order());
        foreach (var entry in original.Entries.Where(entry => !changed.Contains(entry.FullName, StringComparer.Ordinal)))
        {
            using var sourceStream = entry.Open();
            using var targetStream = exported.GetEntry(entry.FullName)!.Open();
            using var a = new MemoryStream();
            using var b = new MemoryStream();
            sourceStream.CopyTo(a);
            targetStream.CopyTo(b);
            Assert.True(a.ToArray().SequenceEqual(b.ToArray()), $"Resource changed: {entry.FullName}");
        }
    }
    public void Dispose() => _workspace.Dispose();
}
