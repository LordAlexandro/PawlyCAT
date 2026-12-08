using PawlyCAT.Core.Agent;

namespace PawlyCAT.Tests.Agent;

public sealed class SegmentSuggestionParserTests
{
    [Fact]
    public void TryParse_ReadsAndTrimsTranslationTermsAndReason()
    {
        const string json = """
            {
              "translation": "  <1>Presión</1> {nominal}  ",
              "terms": [{"source":" pressure ","target":" presión ","note":" Technical term "}],
              "reason": "  Consistent with the TM.  "
            }
            """;

        Assert.True(SegmentSuggestionParser.TryParse(json, out var result));
        Assert.NotNull(result);
        Assert.Equal("<1>Presión</1> {nominal}", result.SuggestedTranslation);
        Assert.Equal(new SuggestedTermItem("pressure", "presión", "Technical term"), Assert.Single(result.Terms));
        Assert.Equal("Consistent with the TM.", result.Reason);
    }

    [Theory]
    [InlineData("```json\n{\"translation\":\"Hola\"}\n```")]
    [InlineData("Suggested result:\n{\"translation\":\"Hola\"}\nEnd of result.")]
    [InlineData("Suggested result:\n```json\n{\"translation\":\"Hola\"}\n```\nEnd of result.")]
    public void TryParse_AcceptsWrappedJson(string content)
    {
        Assert.True(SegmentSuggestionParser.TryParse(content, out var result));
        Assert.NotNull(result);
        Assert.Equal("Hola", result.SuggestedTranslation);
    }

    [Theory]
    [InlineData("""{"translation":"Hola","reason":"  "}""")]
    [InlineData("""{"translation":"Hola","terms":[],"reason":false}""")]
    [InlineData("""{"translation":"Hola","terms":null}""")]
    public void TryParse_AcceptsMissingOrUnusableTerms(string content)
    {
        Assert.True(SegmentSuggestionParser.TryParse(content, out var result));
        Assert.NotNull(result);
        Assert.Empty(result.Terms);
        Assert.Null(result.Reason);
    }

    [Fact]
    public void TryParse_SkipsInvalidAndDuplicateTermsAndKeepsFirstFourUniquePairs()
    {
        const string json = """
            {"translation":"Hola","terms":[
              null,
              {"source":"partial"},
              {"target":"partial"},
              {"source":123,"target":"invalid"},
              {"source":"blank","target":"  "},
              {"source":"Pump","target":"Bomba","note":false},
              {"source":" pump ","target":"BOMBA","note":"duplicate"},
              {"source":"pump","target":"bombear","note":"  "},
              {"source":"Valve","target":"Válvula"},
              {"source":"Seal","target":"Junta","note":"Component"},
              {"source":"Gauge","target":"Manómetro"}
            ]}
            """;

        Assert.True(SegmentSuggestionParser.TryParse(json, out var result));
        Assert.NotNull(result);
        Assert.Equal(
            [
                new SuggestedTermItem("Pump", "Bomba"),
                new SuggestedTermItem("pump", "bombear"),
                new SuggestedTermItem("Valve", "Válvula"),
                new SuggestedTermItem("Seal", "Junta", "Component")
            ],
            result.Terms);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n\t ")]
    [InlineData("No JSON")]
    [InlineData("""{"translation":"Hola",}""")]
    [InlineData("""{"translation":"Hola" """)]
    [InlineData("""{"translation":"\uD800"}""")]
    [InlineData("""{"translatio\uD800":"Hola"}""")]
    [InlineData("""{"translation":""}""")]
    [InlineData("""{"translation":" \t "}""")]
    [InlineData("""{"translation":42}""")]
    [InlineData("""{"terms":[]}""")]
    public void TryParse_RejectsInvalidTranslationOrMalformedJson(string? content)
    {
        Assert.False(SegmentSuggestionParser.TryParse(content, out var result));
        Assert.Null(result);
    }

    [Fact]
    public void TryParse_RejectsUnpairedSurrogateInRawContent()
    {
        var content = "{\"translation\":\"" + (char)0xD800 + "\"}";

        Assert.False(SegmentSuggestionParser.TryParse(content, out var result));
        Assert.Null(result);
    }

    [Fact]
    public void TryParse_RepairsUnescapedInlineOfficeTagQuotes()
    {
        const string json = """
            {
              "translation": "<x id="1"/><g id="13">● ROS</g><g id="14"> Support</g>",
              "terms": [
                {
                  "source": "灵巧手",
                  "target": "dexterous hand",
                  "note": "Robotics term referring to a multi-fingered robotic hand."
                }
              ]
            }
            """;

        Assert.True(SegmentSuggestionParser.TryParse(json, out var result));
        Assert.NotNull(result);
        Assert.Equal("""<x id="1"/><g id="13">● ROS</g><g id="14"> Support</g>""", result.SuggestedTranslation);
        Assert.Equal(
            new SuggestedTermItem("灵巧手", "dexterous hand", "Robotics term referring to a multi-fingered robotic hand."),
            Assert.Single(result.Terms));
    }

    [Fact]
    public void BuildMessages_IncludesLanguagesSourceAndHints_PlainTextByDefault_AndTagsWhenRequested()
    {
        var plainRequest = new SegmentSuggestionRequest(
            "Pressure valve",
            "en-US",
            "es-MX",
            ["Check the valve → Revise la válvula"],
            [new SegmentSuggestionTermHint("valve", "válvula")]);

        Assert.Collection(
            SegmentSuggestionPromptBuilder.BuildMessages(plainRequest),
            system =>
            {
                Assert.Equal("system", system.Role);
                Assert.Contains("clean plain text without adding XML or formatting tags", system.Content);
                Assert.DoesNotContain("""<g id="1">""", system.Content);
                Assert.DoesNotContain("""<x id="1"/>""", system.Content);
                Assert.Contains("""{"translation":"...","terms":[{"source":"...","target":"...","note":"..."}],"reason":"..."}""", system.Content);
                Assert.Contains("Exclude terms already covered", system.Content);
                Assert.Contains("up to 4", system.Content);
            },
            user =>
            {
                Assert.Equal("user", user.Role);
                Assert.Contains("Source language: en-US", user.Content);
                Assert.Contains("Target language: es-MX", user.Content);
                Assert.Contains("Pressure valve", user.Content);
                Assert.Contains("Check the valve → Revise la válvula", user.Content);
                Assert.Contains("valve → válvula", user.Content);
            });

        var taggedRequest = new SegmentSuggestionRequest(
            """<g id="1">Pressure</g><x id="2"/><g id="3"> valve</g>""",
            "en-US",
            "es-MX",
            [],
            [],
            PreserveInlineTags: true);

        Assert.Collection(
            SegmentSuggestionPromptBuilder.BuildMessages(taggedRequest),
            system =>
            {
                Assert.Equal("system", system.Role);
                Assert.Contains("""<g id="1">, </g>, and <x id="1"/> verbatim""", system.Content);
            },
            user =>
            {
                Assert.Equal("user", user.Role);
                Assert.Contains("""<g id="1">Pressure</g><x id="2"/><g id="3"> valve</g>""", user.Content);
            });
    }

    [Fact]
    public void BuildMessages_OmitsEmptyHintSections()
    {
        var messages = SegmentSuggestionPromptBuilder.BuildMessages(
            new SegmentSuggestionRequest("Hello", "en", "es", [], []));

        Assert.DoesNotContain("Existing TM hints:", messages[1].Content);
        Assert.DoesNotContain("Existing terms:", messages[1].Content);
    }
}
