using System.Text;
using PawlyCAT.Core.Agent;

namespace PawlyCAT.Tests.Documents;

public sealed class RtfDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task UntouchedRtfRoundTripsWithOpaqueDestinations()
    {
        const string rtf = @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}{\colortbl;\red255\green0\blue0;}{\stylesheet{\s0 Normal;}}"
            + @"{\info{\title Hidden}}{\header Header}{\footer Footer}{\*\unknown Ignored}{\pict\bin3 {}\}"
            + "\r\n" + @"\pard First\par Second\par}";
        var bytes = Encoding.ASCII.GetBytes(rtf);
        var (document, segments) = await _workspace.ImportAsync("rtf", bytes);
        Assert.Equal(["First", "Second"], segments.Select(segment => segment.SourceText));
        Assert.Equal(["P1", "P2"], segments.Select(segment => segment.Location));
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));
    }

    [Fact]
    public async Task UnicodeAndEscapedSyntaxSurviveExportAndReimport()
    {
        var (document, segments) = await _workspace.ImportAsync("rtf",
            Encoding.ASCII.GetBytes(@"{\rtf1\ansi\uc2 Hello\par\pard \u20013??\par}"));
        Assert.Equal("\u4e2d", segments[1].SourceText);
        const string target = "\u4e2d\u6587\U0001f600 {a\\b}";
        await _workspace.UpdateAsync(segments[0].Id, target);
        var bytes = await _workspace.ExportAsync(document.Id);
        var exported = Encoding.ASCII.GetString(bytes);
        Assert.Contains(@"\uc1 \u20013?\u25991?\u-10179?\u-8704?", exported);
        Assert.Contains(@"\{a\\b\}", exported);
        var (_, reimported) = await _workspace.ImportAsync("rtf", bytes);
        Assert.Equal(target, reimported[0].SourceText);
        Assert.Equal("\u4e2d", reimported[1].SourceText);
    }

    [Fact]
    public async Task AnsiCodePageDecodesConsecutiveHexBytes()
    {
        var (_, segments) = await _workspace.ImportAsync("rtf",
            Encoding.ASCII.GetBytes(@"{\rtf1\ansi\ansicpg936 \'d6\'d0\'ce\'c4\par}"));
        Assert.Equal("\u4e2d\u6587", Assert.Single(segments).SourceText);
    }

    [Fact]
    public async Task StyledRunsAndProtectedControlsAreReconstructedAndPreflighted()
    {
        const string rtf = @"{\rtf1\ansi{\b Bold}\tab {\i italic}\line {\field{\*\fldinst HYPERLINK ""test""}{\fldrslt link}}Plain\par}";
        var (document, segments) = await _workspace.ImportAsync("rtf", Encoding.ASCII.GetBytes(rtf));
        var segment = Assert.Single(segments);
        Assert.True(segment.HasTags);
        Assert.True(AgentOfficeTagVisibility.AllHidden.ShouldHideTags(".RTF"));
        Assert.False(AgentOfficeTagVisibility.AllVisible.ShouldHideTags("rtf"));
        Assert.Contains("<g id=\"1\">Bold</g>", segment.SourceText);
        Assert.Contains("<x id=\"2\"/>", segment.SourceText);
        Assert.Contains("<g id=\"3\">italic</g>", segment.SourceText);

        await _workspace.UpdateAsync(segment.Id, "Unstructured");
        var risks = await _workspace.PreflightAsync(document.Id);
        Assert.Equal(1, risks.FormatLossCount);
        Assert.Equal(1, risks.ProtectedContentRiskCount);

        await _workspace.UpdateAsync(segment.Id, segment.SourceText.Replace("Bold", "New bold", StringComparison.Ordinal));
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);
        var output = Encoding.ASCII.GetString(await _workspace.ExportAsync(document.Id));
        Assert.Contains(@"{\b {\uc1 New bold}}\tab {\i {\uc1 italic}}\line ", output);
        Assert.Contains(@"{\field{\*\fldinst HYPERLINK ""test""}{\fldrslt link}}", output);
    }
}
