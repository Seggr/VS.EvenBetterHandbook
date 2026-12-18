using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookScopeTexts"/> (a page's texts for the custom search scopes, API contract 3): From (merge, search friendly, blanks
/// dropped, sorted), FromNormalized (cache read-back validation), Get, value equality and the <see cref="HandbookEntry"/> record equality it keeps.
/// </summary>
public sealed class HandbookScopeTextsTests
{
    private static HandbookScopeTexts From(params (string? Code, string? Text)[] texts) => HandbookScopeTexts.From(texts);

    [Fact]
    public void FromMergesTheSameCodeWithANewLine()
    {
        HandbookScopeTexts texts = From(("custom:m:lore", "dragons"), ("custom:m:other", "x"), ("custom:m:lore", "wyrms"));
        Assert.Equal("dragons\nwyrms", texts.Get("custom:m:lore"));
        Assert.Equal(2, texts.Count);
    }

    [Fact]
    public void FromTrimsCodesBeforeMerging()
    {
        HandbookScopeTexts texts = From((" custom:a:b ", "x"), ("custom:a:b", "y"));
        Assert.Equal(new[] { ("custom:a:b", "x\ny") }, texts.Items);
        Assert.Equal("x\ny", texts.Get("custom:a:b"));
    }

    [Fact]
    public void FromMakesTextsSearchFriendlyAndTrims()
        => Assert.Equal("epee  du roi", From(("s", "  épée (du roi)  ")).Get("s"));

    [Fact]
    public void FromDropsBlankCodesAndTexts()
    {
        HandbookScopeTexts texts = From((null, "a"), ("", "a"), ("  ", "a"), ("s", null), ("s", ""), ("s", "  "), ("t", "()"), ("u", "kept"));
        Assert.Equal(new[] { ("u", "kept") }, texts.Items);
    }

    [Fact]
    public void FromSortsByCodeOrdinally()
    {
        HandbookScopeTexts texts = From(("b", "1"), ("B", "2"), ("a", "3"), ("custom:z:z", "4"));
        Assert.Equal(new[] { "B", "a", "b", "custom:z:z" }, texts.Items.Select(i => i.Code));
    }

    [Fact]
    public void FromNothingIsEmpty()
    {
        Assert.Same(HandbookScopeTexts.Empty, HandbookScopeTexts.From(null));
        Assert.Same(HandbookScopeTexts.Empty, From());
        Assert.Same(HandbookScopeTexts.Empty, From(("s", " ")));
        Assert.Equal(0, HandbookScopeTexts.Empty.Count);
        Assert.Empty(HandbookScopeTexts.Empty.Items);
    }

    [Fact]
    public void GetHitMissAndNull()
    {
        HandbookScopeTexts texts = From(("custom:a:1", "one"), ("custom:a:2", "two"), ("custom:a:3", "three"), ("custom:a:4", "four"));
        Assert.Equal("one", texts.Get("custom:a:1"));
        Assert.Equal("three", texts.Get("custom:a:3"));
        Assert.Equal("four", texts.Get("custom:a:4"));
        Assert.Equal("", texts.Get("custom:a:5"));
        Assert.Equal("", texts.Get("custom:A:1")); // ordinal
        Assert.Equal("", texts.Get(""));
        Assert.Equal("", texts.Get(null));
        Assert.Equal("", HandbookScopeTexts.Empty.Get("custom:a:1"));
    }

    [Fact]
    public void ValueEquality()
    {
        HandbookScopeTexts a = From(("x", "1"), ("y", "2"));
        HandbookScopeTexts b = From(("y", "2"), ("x", "1")); // other input order, same sorted content
        Assert.Equal(a, b);
        Assert.True(a.Equals((object)b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, From(("x", "1")));
        Assert.NotEqual(a, From(("x", "1"), ("y", "3")));
        Assert.NotEqual(a, From(("x", "1"), ("z", "2")));
        Assert.False(a.Equals(null));
        Assert.False(a.Equals((object?)"x"));
        Assert.Equal(HandbookScopeTexts.Empty, From());
        Assert.Equal(HandbookScopeTexts.Empty.GetHashCode(), HandbookScopeTexts.From(new List<(string?, string?)>()).GetHashCode());
    }

    [Fact]
    public void EntryRecordEqualityComparesScopeTextsByValue()
    {
        var one = new HandbookEntry { Key = "k", Title = "t", ScopeTexts = From(("s", "dragons")) };
        var two = new HandbookEntry { Key = "k", Title = "t", ScopeTexts = From(("s", "dragons")) };
        Assert.NotSame(one.ScopeTexts, two.ScopeTexts);
        Assert.Equal(one, two);
        Assert.Equal(one.GetHashCode(), two.GetHashCode());
        Assert.NotEqual(one, two with { ScopeTexts = From(("s", "wyrms")) });
        Assert.NotEqual(one, two with { ScopeTexts = HandbookScopeTexts.Empty });
    }

    [Fact]
    public void ANewEntryHasNoScopeTexts()
    {
        var entry = new HandbookEntry { Key = "k", Title = "t" };
        Assert.Same(HandbookScopeTexts.Empty, entry.ScopeTexts);
        Assert.Equal("", entry.CustomCategories);
        Assert.Equal("", entry.Keywords);
        Assert.Equal(0f, entry.Boost);
        Assert.False(entry.ExcludedFromSearch);
        Assert.Equal(entry.SearchWeight, entry.RankWeight);
    }

    // ---- FromNormalized (internal: texts read back from a cache shard, taken as they are) ----

    [Fact]
    public void FromNormalizedKeepsValidItemsAsTheyAre()
    {
        var items = new[] { ("A", "x  (raw)"), ("a", " y "), ("b", "z") };
        HandbookScopeTexts? texts = HandbookScopeTexts.FromNormalized(items);
        Assert.NotNull(texts);
        Assert.Equal(items, texts!.Items);
        Assert.Equal(" y ", texts.Get("a"));
    }

    [Fact]
    public void FromNormalizedOfNothingIsEmpty()
        => Assert.Same(HandbookScopeTexts.Empty, HandbookScopeTexts.FromNormalized(System.Array.Empty<(string, string)>()));

    [Fact]
    public void FromNormalizedRoundTripsFrom()
    {
        HandbookScopeTexts texts = From(("custom:m:b", "two"), ("custom:m:a", "one"));
        Assert.Equal(texts, HandbookScopeTexts.FromNormalized(texts.Items.ToArray()));
    }

    public static IEnumerable<object[]> BrokenNormalizedItems()
    {
        yield return new object[] { "null code", new[] { ((string)null!, "x") } };
        yield return new object[] { "empty code", new[] { ("", "x") } };
        yield return new object[] { "blank code", new[] { ("a", "x"), (" \t", "y") } };
        yield return new object[] { "null text", new[] { ("a", (string)null!) } };
        yield return new object[] { "empty text", new[] { ("a", "x"), ("b", "") } };
        yield return new object[] { "descending codes", new[] { ("b", "x"), ("a", "y") } };
        yield return new object[] { "equal codes", new[] { ("a", "x"), ("a", "y") } };
        yield return new object[] { "not ordinal", new[] { ("a", "x"), ("B", "y") } };
    }

    [Theory]
    [MemberData(nameof(BrokenNormalizedItems))]
    public void FromNormalizedRejectsBrokenItems(string broken, (string Code, string Text)[] items)
        => Assert.True(HandbookScopeTexts.FromNormalized(items) is null, broken);

    [Fact]
    public void FromNormalizedRejectsNull()
        => Assert.Throws<System.ArgumentNullException>(() => HandbookScopeTexts.FromNormalized(null!));
}
