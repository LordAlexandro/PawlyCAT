using PawlyCAT.Core.Documents;

namespace PawlyCAT.Tests.Documents;

public sealed class DocumentCodecRegistryTests
{
    [Fact]
    public void Registry_NormalizesEverySupportedExtensionAndReportsCapabilities()
    {
        (string Canonical, bool Inline, bool Text, string[] Extensions)[] formats =
        [
            ("txt", false, true, ["txt"]),
            ("docx", true, false, ["docx"]),
            ("xlsx", true, false, ["xlsx"]),
            ("pptx", true, false, ["pptx"]),
            ("md", true, true, ["md", "markdown"]),
            ("html", true, true, ["html", "htm", "xhtml"]),
            ("csv", false, true, ["csv", "tsv"]),
            ("rtf", true, true, ["rtf"]),
            ("json", true, true, ["json", "arb"]),
            ("yaml", true, true, ["yaml", "yml"]),
            ("po", true, true, ["po", "pot"]),
            ("xml", true, true, ["xml", "resx"]),
            ("kv", true, true, ["properties", "ini", "strings"]),
            ("srt", true, true, ["srt"]),
            ("vtt", true, true, ["vtt"]),
            ("ass", true, true, ["ass", "ssa"]),
            ("xliff", true, true, ["xlf", "xliff"]),
            ("epub", true, false, ["epub"]),
            ("odt", true, false, ["odt"]),
            ("ods", true, false, ["ods"]),
            ("odp", true, false, ["odp"]),
            ("idml", true, false, ["idml"])
        ];

        Assert.Equal(formats.Select(format => format.Canonical).Order(StringComparer.Ordinal),
            DocumentCodecRegistry.SupportedFormats.Select(format => format.CanonicalFormat).Order(StringComparer.Ordinal));
        Assert.Equal(formats.SelectMany(format => format.Extensions).Order(StringComparer.Ordinal),
            DocumentCodecRegistry.SupportedExtensions.Order(StringComparer.Ordinal));
        foreach (var (canonical, inline, text, extensions) in formats)
        {
            foreach (var extension in extensions.Append(canonical))
            {
                var input = "." + extension.ToUpperInvariant();
                Assert.Equal(canonical, DocumentCodecRegistry.NormalizeFormat(input));
                Assert.Equal(inline, DocumentCodecRegistry.SupportsInlineTags(input));
                Assert.Equal(text, DocumentCodecRegistry.IsTextBased(input));
            }
        }

        Assert.Null(DocumentCodecRegistry.NormalizeFormat(".pdf"));
    }
}
