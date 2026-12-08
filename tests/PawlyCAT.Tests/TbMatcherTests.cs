using PawlyCAT.Core.TermBase;

namespace PawlyCAT.Tests;

public sealed class TbMatcherTests
{
    [Theory]
    [InlineData("cat", "category", false)]
    [InlineData("cat", "bobcat", false)]
    [InlineData("cat", "cat2", false)]
    [InlineData("cat", "2cat", false)]
    [InlineData("cat", "cat_food", false)]
    [InlineData("cat", "_cat", false)]
    [InlineData("cat", "caté", false)]
    [InlineData("cat", "écat", false)]
    [InlineData("cat", "cat\u0301", false)]
    [InlineData("cat", "(cat)", true)]
    [InlineData("cat", "cat-dog", true)]
    [InlineData("cat", "猫cat狗", true)]
    [InlineData("42", "142", false)]
    [InlineData("42", "42a", false)]
    [InlineData("42", "(42)", true)]
    [InlineData("café", "cafés", false)]
    [InlineData("café", "un café!", true)]
    [InlineData("猫cat", "小猫category", false)]
    [InlineData("cat猫", "bobcat猫", false)]
    [InlineData("猫cat", "小猫cat!", true)]
    [InlineData("cat猫", "cat猫咪", true)]
    public void LatinAndDigitEdgesRequireWordBoundaries(string term, string text, bool expected)
    {
        Assert.Equal(expected, TbMatcher.FindSpans(text, term).Count > 0);
    }

    [Fact]
    public void CjkMatchesExactSubstringsIncludingOverlappingOccurrences()
    {
        Assert.Equal(new[] { new TbTermSpanDto(2, 2), new(5, 2) }, TbMatcher.FindSpans("我用术语和术语库", "术语"));
        Assert.Equal(new[] { new TbTermSpanDto(0, 2), new(1, 2) }, TbMatcher.FindSpans("哈哈哈", "哈哈"));
        Assert.Single(TbMatcher.FindSpans("カタカナ", "タカ"));
        Assert.Single(TbMatcher.FindSpans("한국어", "국어"));
        Assert.Empty(TbMatcher.FindSpans("術語", "术语"));
    }

    [Fact]
    public void CaseSensitivityUsesOrdinalComparisonAndReturnsEverySpanInOrder()
    {
        const string text = "Cat cat CAT category cat";
        Assert.Equal(new[] { new TbTermSpanDto(0, 3), new(4, 3), new(8, 3), new(21, 3) }, TbMatcher.FindSpans(text, "cat"));
        Assert.Equal(new[] { new TbTermSpanDto(4, 3), new(21, 3) }, TbMatcher.FindSpans(text, "cat", true));
        Assert.Equal(new[] { new TbTermSpanDto(0, 3) }, TbMatcher.FindSpans(text, "Cat", true));
        var sensitive = Entry("cat", true);
        Assert.Empty(TbMatcher.Match("CAT", [sensitive]));
        Assert.Single(TbMatcher.Match("CAT", [sensitive with { CaseSensitive = false }]));
    }

    [Fact]
    public void OffsetsUseUtf16AndPreserveOriginalTextWithoutNormalization()
    {
        const string text = "🐾猫 cat 猫";
        Assert.Equal(new[] { new TbTermSpanDto(2, 1), new(8, 1) }, TbMatcher.FindSpans(text, "猫"));
        Assert.Equal(new[] { new TbTermSpanDto(4, 3) }, TbMatcher.FindSpans(text, "cat"));
        Assert.Equal(new[] { new TbTermSpanDto(0, 2) }, TbMatcher.FindSpans(text, "🐾"));
        Assert.Equal("CAT", TbMatcher.Normalize("  cat  "));
        Assert.Empty(TbMatcher.FindSpans("a  b", "a b"));
        const string supplementaryLatin = "\U0001DF00";
        Assert.Empty(TbMatcher.FindSpans(supplementaryLatin + "cat", "cat"));
        Assert.Empty(TbMatcher.FindSpans("cat" + supplementaryLatin, "cat"));
    }

    [Fact]
    public void MatchesSortByFirstPositionThenDescendingLengthAndStableIdBeforeLimit()
    {
        var cat = Entry("cat") with { Id = "cat" };
        var longCat = Entry("cat food") with { Id = "long" };
        var dog = Entry("dog") with { Id = "dog" };
        var matches = TbMatcher.Match("cat food dog cat", [dog, cat, longCat]);
        Assert.Equal(new[] { "long", "cat", "dog" }, matches.Select(match => match.Entry.Id));
        Assert.Equal(new[] { new TbTermSpanDto(0, 3), new(13, 3) }, matches[1].Spans);
        Assert.Equal(longCat, Assert.Single(TbMatcher.Match("cat food dog", [dog, cat, longCat], 1)).Entry);
        var earlier = Entry("dog") with { Id = "a" };
        Assert.Equal("a", TbMatcher.Match("dog", [dog, earlier])[0].Entry.Id);
    }

    [Fact]
    public void EmptyUnmatchedAndCancelledInputsAreHandled()
    {
        Assert.Empty(TbMatcher.Match("", [Entry("cat")]));
        Assert.Empty(TbMatcher.Match("cat", []));
        Assert.Empty(TbMatcher.FindSpans("cat", ""));
        Assert.Empty(TbMatcher.Match("dog", [Entry("cat")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => TbMatcher.Match("cat", [], 0));
        Assert.Throws<ArgumentNullException>(() => TbMatcher.FindSpans(null!, "cat"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TbMatcher.Match("cat", [Entry("cat")], cancellationToken: cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => TbMatcher.FindSpans("cat", "cat", cancellationToken: cancelled.Token));
    }

    private static TbEntryDto Entry(string term, bool sensitive = false) => new(
        Guid.NewGuid().ToString("D"), "en", "zh", term, TbMatcher.Normalize(term), "译文", null, sensitive, null, null,
        DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
}
