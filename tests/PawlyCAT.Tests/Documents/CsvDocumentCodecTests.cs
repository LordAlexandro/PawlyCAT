using System.Text;
using PawlyCAT.Core;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Tests.Documents;

public sealed class CsvDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("csv", ",")]
    [InlineData("tsv", "\t")]
    public async Task BilingualBomFileRoundTripsAndUpdatesOnlyTarget(string extension, string delimiter)
    {
        var header = string.Join(delimiter, "ID", "SoUrCe", "TRANSLATION");
        var row = string.Join(delimiter, "x1", "\"hello\"", "\"existing\"");
        var last = string.Join(delimiter, "x2", "second", "");
        var original = header + "\r\n" + row + "\n" + last + "\r\n";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(original)).ToArray();
        var (document, segments) = await _workspace.ImportAsync(extension, bytes);
        Assert.Equal("csv", document.Format);
        Assert.Equal(0, document.ConfirmedCount);
        Assert.Equal("existing", segments[0].TargetText);
        Assert.Equal(SegmentStatus.Translated, segments[0].Status);
        Assert.Equal(SegmentStatus.Draft, segments[1].Status);
        Assert.Contains("x1", segments[0].Location);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));

        await _workspace.UpdateAsync(segments[0].Id, " updated" + delimiter + "\"value\"\n");
        var newRow = string.Join(delimiter, "x1", "\"hello\"", "\" updated" + delimiter + "\"\"value\"\"\n\"");
        var expected = header + "\r\n" + newRow + "\n" + last + "\r\n";
        Assert.Equal(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(expected)).ToArray(),
            await _workspace.ExportAsync(document.Id));
    }

    [Fact]
    public async Task MultilineSourceCellWithEscapedQuotesIsOneSegmentAndOverwrittenInPlace()
    {
        const string original = "text,note\r\n\"First, line\r\n\"\"Second\"\"\",keep";
        var (document, segments) = await _workspace.ImportAsync("csv", Encoding.UTF8.GetBytes(original));
        var segment = Assert.Single(segments);
        Assert.Equal("First, line\r\n\"Second\"", segment.SourceText);
        await _workspace.UpdateAsync(segment.Id, "New\nline");
        Assert.Equal("text,note\r\n\"New\nline\",keep", Encoding.UTF8.GetString(await _workspace.ExportAsync(document.Id)));
    }

    [Theory]
    [InlineData(true, "CUSTOM", "2", "source,custom,output,target\r\nignored,selected,old,untouched\r\n")]
    [InlineData(false, "1", "2", "ignored,selected,old,untouched\r\n")]
    public async Task ExplicitColumnsOverrideHeaderDetection(bool header, string source, string target, string original)
    {
        var (document, segments) = await _workspace.ImportAsync("csv", Encoding.UTF8.GetBytes(original), new(header, source, target));
        var segment = Assert.Single(segments);
        Assert.Equal("selected", segment.SourceText);
        Assert.Equal("old", segment.TargetText);
        await _workspace.UpdateAsync(segment.Id, "new");
        Assert.Equal(original.Replace(",old,", ",new,", StringComparison.Ordinal),
            Encoding.UTF8.GetString(await _workspace.ExportAsync(document.Id)));
    }
}

internal sealed class DocumentCodecTestWorkspace : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pawlycat-codec-").FullName;
    private PawlyCATRuntime? _runtime;
    private PawlyCATRuntime Runtime => _runtime ??= new(Path.Combine(_directory, "pawlycat.db"));

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public async Task<(DocumentDto Document, IReadOnlyList<SegmentDto> Segments)> ImportAsync(
        string extension, byte[] bytes, CsvImportOptions? options = null, LocalizationImportOptions? localizationOptions = null)
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + "." + extension);
        await File.WriteAllBytesAsync(path, bytes);
        var project = await Runtime.Commands.ExecuteAsync<CreateProjectInput, ProjectDto>(
            ProjectCommandNames.Create, new("Codec " + Path.GetFileName(path), "en", "zh"));
        Assert.True(project.Success, project.Error?.Message);
        var imported = await Runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import, new(project.Data!.Id, path, CsvOptions: options, LocalizationOptions: localizationOptions));
        Assert.True(imported.Success, imported.Error?.Message);
        var document = imported.Data!.Document;
        var listed = await Runtime.Commands.ExecuteAsync<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, new(document.Id));
        Assert.True(listed.Success, listed.Error?.Message);
        return (document, listed.Data!);
    }

    public async Task UpdateAsync(string segmentId, string targetText, SegmentStatus? status = null)
    {
        var updated = await Runtime.Commands.ExecuteAsync<UpdateSegmentInput, SegmentDto>(
            SegmentCommandNames.Update, new(segmentId, targetText, status));
        Assert.True(updated.Success, updated.Error?.Message);
    }

    public async Task<ExportDocumentPreflightResult> PreflightAsync(string documentId)
    {
        var result = await Runtime.Commands.ExecuteAsync<ExportDocumentPreflightInput, ExportDocumentPreflightResult>(
            "document.export_preflight", new(documentId));
        Assert.True(result.Success, result.Error?.Message);
        return result.Data!;
    }

    public async Task<byte[]> ExportAsync(string documentId)
    {
        var path = Path.Combine(_directory, "output");
        var result = await Runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export, new(documentId, path));
        Assert.True(result.Success, result.Error?.Message);
        return await File.ReadAllBytesAsync(path);
    }
}
