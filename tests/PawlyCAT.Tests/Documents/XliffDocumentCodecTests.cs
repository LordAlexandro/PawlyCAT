using System.Text;
using System.Xml.Linq;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Tests.Documents;

public sealed class XliffDocumentCodecTests : IDisposable
{
    private readonly DocumentCodecTestWorkspace _workspace = new();
    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Xliff12ImportsStatesAndRestoresInlineCodesInInsertedTarget()
    {
        const string input = """
            <?xml version="1.0" encoding="utf-8"?>
            <xliff version="1.2" xmlns="urn:oasis:names:tc:xliff:document:1.2">
              <file><body><group>
                <trans-unit id="a" resname="Greeting"><source>Hello <g id="1">friend</g><x id="2"/></source><target state="signed-off" xml:lang="fr">Salut <g id="1">ami</g><x id="2"/></target></trans-unit>
                <trans-unit id="b"><source>Press <ph id="3">&lt;br/&gt;</ph> now</source><note>Keep</note></trans-unit>
                <trans-unit id="c"><source>Review</source><target state="needs-review-translation">Revoir</target></trans-unit>
                <trans-unit id="d"><source>New</source><target state="new">Nouveau</target></trans-unit>
                <trans-unit id="e" translate="no"><source>Skip</source></trans-unit>
              </group></body></file>
            </xliff>
            """;
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(input)).ToArray();
        var (document, segments) = await _workspace.ImportAsync("xlf", bytes);
        Assert.Equal("xliff", document.Format);
        Assert.Equal(1, document.ConfirmedCount);
        Assert.Equal(["Greeting", "TU:b", "TU:c", "TU:d"], segments.Select(segment => segment.Location));
        Assert.Equal([SegmentStatus.Confirmed, SegmentStatus.Draft, SegmentStatus.Translated, SegmentStatus.Draft],
            segments.Select(segment => segment.Status));
        Assert.Contains("<g id=\"2\">ami</g><x id=\"3\"/>", segments[0].TargetText);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));

        var second = segments[1];
        await _workspace.UpdateAsync(second.Id, "Missing inline code");
        Assert.Equal(1, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        await _workspace.UpdateAsync(second.Id, second.SourceText.Replace("Press", "Click", StringComparison.Ordinal), SegmentStatus.Confirmed);
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).FormatLossCount);

        var exported = XDocument.Load(new MemoryStream(await _workspace.ExportAsync(document.Id)));
        var ns = exported.Root!.Name.Namespace;
        var unit = exported.Descendants(ns + "trans-unit").Single(element => (string?)element.Attribute("id") == "b");
        Assert.Equal(["source", "target", "note"], unit.Elements().Select(element => element.Name.LocalName));
        var target = unit.Element(ns + "target")!;
        Assert.Equal("final", (string?)target.Attribute("state"));
        Assert.Equal("<br/>", target.Element(ns + "ph")!.Value);
        Assert.Equal("3", (string?)target.Element(ns + "ph")!.Attribute("id"));
    }

    [Fact]
    public async Task Xliff20PreservesPairedAndNestedCodesAndUpdatesSegmentState()
    {
        const string input = """
            <xliff version="2.0" xmlns="urn:oasis:names:tc:xliff:document:2.0">
              <file id="f"><group id="g">
                <unit id="u">
                  <segment id="a" state="reviewed"><source>Hi <pc id="1">friend</pc></source><target>Salut <pc id="1">ami</pc></target></segment>
                  <segment id="b"><source><pc id="2">Please <ph id="3"/> wait</pc></source></segment>
                </unit>
                <unit id="skip" translate="no"><segment><source>Skip</source></segment></unit>
              </group></file>
            </xliff>
            """;
        var bytes = Encoding.UTF8.GetBytes(input);
        var (document, segments) = await _workspace.ImportAsync("xliff", bytes);
        Assert.Equal(["Unit:u#a", "Unit:u#b"], segments.Select(segment => segment.Location));
        Assert.Equal(SegmentStatus.Confirmed, segments[0].Status);
        Assert.Equal(bytes, await _workspace.ExportAsync(document.Id));

        await _workspace.UpdateAsync(segments[0].Id, segments[0].TargetText.Replace("ami", "copain", StringComparison.Ordinal), SegmentStatus.Translated);
        await _workspace.UpdateAsync(segments[1].Id, segments[1].SourceText.Replace("Please", "Kindly", StringComparison.Ordinal), SegmentStatus.Translated);
        Assert.Equal(0, (await _workspace.PreflightAsync(document.Id)).ProtectedContentRiskCount);
        var exported = XDocument.Load(new MemoryStream(await _workspace.ExportAsync(document.Id)));
        var ns = exported.Root!.Name.Namespace;
        var entries = exported.Descendants(ns + "segment").ToArray();
        Assert.Equal("translated", (string?)entries[0].Attribute("state"));
        Assert.Equal("copain", entries[0].Element(ns + "target")!.Element(ns + "pc")!.Value);
        Assert.Equal("3", (string?)entries[1].Element(ns + "target")!.Element(ns + "pc")!.Element(ns + "ph")!.Attribute("id"));

        var (reimported, draft) = await _workspace.ImportAsync("xlf", bytes, localizationOptions: new(ImportExistingTranslations: false));
        Assert.All(draft, segment => Assert.Empty(segment.TargetText));
        Assert.Equal(bytes, await _workspace.ExportAsync(reimported.Id));
    }
}
