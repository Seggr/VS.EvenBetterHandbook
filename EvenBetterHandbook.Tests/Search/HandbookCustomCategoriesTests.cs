using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookCustomCategories"/> (the categories other mods register, API contract 3): the stored list (Join / Split / Contains),
/// Keeps, WithPages (which registered categories have a listable page) and Sorted; plus the custom codes in
/// <see cref="HandbookItemCategories.Keeps"/>, <see cref="HandbookItemCategories.ShowsOn"/> and <see cref="HandbookQuery.ItemCategory"/>.
/// </summary>
public sealed class HandbookCustomCategoriesTests
{
    private const string Metals = "custom:mymod:metals";
    private const string Tools = "custom:mymod:tools";

    private static HandbookEntry Page(string key, string categories = "", bool item = false, bool duplicate = false, bool excluded = false,
        string? category = null, params string[] tabs) => new()
    {
        Key = key,
        Title = key,
        CategoryCode = category ?? (item ? "stack" : "guide"),
        Kind = HandbookKinds.FromCategoryCode(category ?? (item ? "stack" : "guide")),
        IsItemPage = item,
        CreativeTabs = tabs,
        IsDuplicate = duplicate,
        ExcludedFromSearch = excluded,
        CustomCategories = categories,
    };

    // ---- Join / Split / Contains ---------------------------------------------------------------------------------------------------

    [Fact]
    public void JoinDedupesOrdinallyAndDropsBlanksKeepingOrder()
        => Assert.Equal("custom:a:x\ncustom:a:y\ncustom:A:x",
            HandbookCustomCategories.Join(new[] { "custom:a:x", null, "", "  ", "custom:a:y", "custom:a:x", "custom:A:x" }));

    [Fact]
    public void JoinDropsCodesHoldingANewLine()
        => Assert.Equal("custom:a:x", HandbookCustomCategories.Join(new[] { "custom:a:bad\ncode", "custom:a:x", "\n" }));

    [Fact]
    public void JoinOfNothingIsEmpty()
    {
        Assert.Equal("", HandbookCustomCategories.Join(null));
        Assert.Equal("", HandbookCustomCategories.Join(Array.Empty<string>()));
        Assert.Equal("", HandbookCustomCategories.Join(new string?[] { null, " " }));
    }

    [Fact]
    public void SplitIsTheInverseOfJoin()
    {
        string[] codes = { Metals, Tools, "custom:other:x" };
        Assert.Equal(codes, HandbookCustomCategories.Split(HandbookCustomCategories.Join(codes)));
        Assert.Empty(HandbookCustomCategories.Split(""));
        Assert.Empty(HandbookCustomCategories.Split(null));
        Assert.Equal(new[] { "a", "b" }, HandbookCustomCategories.Split("a\n\nb\n"));
    }

    [Theory]
    [InlineData("custom:a:b", "custom:a:b", true)]
    [InlineData("custom:a:bc", "custom:a:b", false)] // whole lines only
    [InlineData("custom:a:b\ncustom:a:bc", "custom:a:bc", true)]
    [InlineData("custom:a:bc\ncustom:a:b", "custom:a:b", true)]
    [InlineData("xcustom:a:b", "custom:a:b", false)]
    [InlineData("custom:a:bc\nxcustom:a:b\ncustom:a:b", "custom:a:b", true)]
    [InlineData("custom:a:bc\nxcustom:a:b", "custom:a:b", false)]
    [InlineData("custom:a:x\ncustom:a:b\ncustom:a:y", "custom:a:b", true)]
    [InlineData("custom:A:b", "custom:a:b", false)] // ordinal
    [InlineData("custom:a:b", "custom:a:b\ncustom:a:c", false)]
    [InlineData("", "custom:a:b", false)]
    [InlineData(null, "custom:a:b", false)]
    [InlineData("custom:a:b", "", false)]
    [InlineData("custom:a:b", null, false)]
    public void ContainsMatchesWholeLines(string? joined, string? code, bool expected)
        => Assert.Equal(expected, HandbookCustomCategories.Contains(joined, code));

    // ---- Keeps ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void KeepsOnlyPagesListingTheCode()
    {
        Assert.True(HandbookCustomCategories.Keeps(Page("a", Metals), Metals));
        Assert.True(HandbookCustomCategories.Keeps(Page("a", Tools + "\n" + Metals), Metals));
        Assert.False(HandbookCustomCategories.Keeps(Page("a", Tools), Metals));
        Assert.False(HandbookCustomCategories.Keeps(Page("a"), Metals));
        Assert.Throws<ArgumentNullException>(() => HandbookCustomCategories.Keeps(null!, Metals));
    }

    [Fact]
    public void ItemCategoriesKeepsWithACustomCodeKeepOnlyListedPagesOfEveryKind()
    {
        // Unlike an item category, a custom one does not keep the non-item pages it does not list.
        Assert.True(HandbookItemCategories.Keeps(Page("item", Metals, item: true, tabs: new[] { "tools" }), Metals));
        Assert.True(HandbookItemCategories.Keeps(Page("guide", Metals), Metals));
        Assert.True(HandbookItemCategories.Keeps(Page("tut", Metals, category: "tutorial"), Metals));
        Assert.False(HandbookItemCategories.Keeps(Page("item", "", item: true, tabs: new[] { "tools" }), Metals));
        Assert.False(HandbookItemCategories.Keeps(Page("guide"), Metals));
        Assert.False(HandbookItemCategories.Keeps(Page("tut", category: "tutorial"), Metals));
        Assert.False(HandbookItemCategories.Keeps(Page("other", Metals + "x"), Metals));
        // A creative tab named like the custom code does not count.
        Assert.False(HandbookItemCategories.Keeps(Page("item", "", item: true, tabs: new[] { Metals }), Metals));
    }

    [Fact]
    public void TheQueryFilterTakesCustomCodes()
    {
        HandbookEntry[] pages = { Page("a", Metals, item: true), Page("b", Metals), Page("c", Tools), Page("d") };
        var query = new HandbookQuery { ItemCategory = Metals };
        Assert.Equal(new[] { "a", "b" }, pages.Where(query.Matches).Select(p => p.Key));
        Assert.Equal(new[] { "a", "b" }, HandbookLinearSearch.Browse(pages, query).Hits.Select(h => h.Key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("guide")]
    [InlineData("stack")]
    [InlineData("bookmarks")]
    [InlineData("tutorial")]
    public void ShowsOnEveryTabIncludingGuides(string? tab)
    {
        Assert.True(HandbookItemCategories.ShowsOn(tab, Metals));
        // An item category is the one hidden on Guides.
        Assert.Equal(tab != "guide", HandbookItemCategories.ShowsOn(tab, "tools"));
    }

    // ---- WithPages -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void WithPagesKeepsRegistrationOrderAndDropsDuplicatesAndUnusedCodes()
    {
        HandbookEntry[] pages = { Page("a", Metals), Page("b", Tools + "\ncustom:x:y") };
        Assert.Equal(new[] { Tools, Metals, "custom:x:y" },
            HandbookCustomCategories.WithPages(new[] { Tools, null, "", Metals, Tools, "custom:unused:z", "custom:x:y" }, pages));
    }

    [Fact]
    public void WithPagesIgnoresDuplicateAndExcludedPages()
    {
        HandbookEntry[] pages =
        {
            Page("dup", Metals, duplicate: true),
            Page("hidden", Tools, excluded: true),
            Page("ok", "custom:x:y"),
        };
        Assert.Equal(new[] { "custom:x:y" }, HandbookCustomCategories.WithPages(new[] { Metals, Tools, "custom:x:y" }, pages));
    }

    [Fact]
    public void WithPagesIgnoresPagesThatDoNotExist()
    {
        HandbookEntry[] pages = { Page("gone", Metals), Page("here", Tools), null! };
        var asked = new List<string>();
        Assert.Equal(new[] { Tools },
            HandbookCustomCategories.WithPages(new[] { Metals, Tools }, pages, key => { asked.Add(key); return key != "gone"; }));
        Assert.Equal(new[] { "gone", "here" }, asked);
    }

    [Fact]
    public void WithPagesArgumentsMustNotBeNull()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookCustomCategories.WithPages(null!, Array.Empty<HandbookEntry>()));
        Assert.Throws<ArgumentNullException>(() => HandbookCustomCategories.WithPages(new[] { Metals }, null!));
    }

    // ---- Sorted --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SortedByLabelThenCodeWithCodeFallbackAndDedupe()
    {
        List<(string Code, string Label)> sorted = HandbookCustomCategories.Sorted(new[]
        {
            ("custom:b:z", "Same"),
            ("custom:a:z", "Same"),
            ("custom:m:x", "alpha"),
            ("custom:m:y", " "), // blank label: the code
            ("", "Blank code"),
            (" ", "Blank code"),
            ("custom:a:z", "Duplicate"),
        }, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new[] { ("custom:m:x", "alpha"), ("custom:m:y", "custom:m:y"), ("custom:a:z", "Same"), ("custom:b:z", "Same") }, sorted);
    }

    [Fact]
    public void SortedNullThrows() => Assert.Throws<ArgumentNullException>(() => HandbookCustomCategories.Sorted(null!));
}
