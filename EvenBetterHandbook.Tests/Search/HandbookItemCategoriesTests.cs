using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookItemCategories"/> (BetterUIX's item category filter semantics: only item pages are narrowed) and the
/// <see cref="HandbookQuery.ItemCategory"/> filter of <see cref="HandbookQuery.Matches"/>.
/// </summary>
public sealed class HandbookItemCategoriesTests
{
    private static HandbookEntry Item(string key, params string[] tabs) => new()
    {
        Key = key,
        Title = key,
        CategoryCode = "stack",
        Kind = HandbookKind.Stack,
        CreativeTabs = tabs,
        IsItemPage = true,
    };

    private static HandbookEntry Page(string key, string category = "guide", params string[] tabs) => new()
    {
        Key = key,
        Title = key,
        CategoryCode = category,
        Kind = HandbookKinds.FromCategoryCode(category),
        CreativeTabs = tabs,
        IsItemPage = false,
    };

    [Fact]
    public void TabNameLangPrefix() => Assert.Equal("tabname-", HandbookItemCategories.TabNameLangPrefix);

    // ---- Keeps -------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithoutACategoryEveryPageIsKept(string? category)
    {
        Assert.True(HandbookItemCategories.Keeps(Item("a", "tools"), category));
        Assert.True(HandbookItemCategories.Keeps(Item("b"), category));
        Assert.True(HandbookItemCategories.Keeps(Page("c"), category));
    }

    [Fact]
    public void ItemPagesAreKeptOnlyWhenTheyListTheCategory()
    {
        Assert.True(HandbookItemCategories.Keeps(Item("a", "general", "tools"), "tools"));
        Assert.False(HandbookItemCategories.Keeps(Item("a", "general", "decorative"), "tools"));
        Assert.False(HandbookItemCategories.Keeps(Item("a"), "tools")); // an item page without tabs is in no category
        Assert.False(HandbookItemCategories.Keeps(Item("a", "Tools"), "tools")); // ordinal
        Assert.False(HandbookItemCategories.Keeps(Item("a", "tools "), "tools"));
    }

    [Fact]
    public void NonItemPagesAreAlwaysKept()
    {
        // Guides, tutorials, recipe pages, mod pages: the filter cannot classify them, so it never hides them.
        Assert.True(HandbookItemCategories.Keeps(Page("guide"), "tools"));
        Assert.True(HandbookItemCategories.Keeps(Page("tutorial", "tutorial"), "tools"));
        Assert.True(HandbookItemCategories.Keeps(Page("mod", "mod-extra", "decorative"), "tools"));
        // Even a stack page whose tabs are known is kept when it is not flagged as an item page.
        Assert.True(HandbookItemCategories.Keeps(Page("recipe", "stack", "decorative"), "tools"));
    }

    [Fact]
    public void KeepsNullEntryThrows()
        => Assert.Throws<ArgumentNullException>(() => HandbookItemCategories.Keeps(null!, "tools"));

    // ---- Codes -------------------------------------------------------------------------------------------------------------------

    private static readonly HandbookEntry?[] CodeEntries =
    {
        Item("a", "tools", "general", "tools"),
        Item("dup", "duplicate-only") with { IsDuplicate = true },
        Page("guide", "guide", "guide-only"),
        null,
        Item("d", "", " ", "general", "construction"),
        Item("gone", "gone-only", "tools"),
    };

    [Fact]
    public void CodesAreDistinctFirstSeenAndOnlyFromNonDuplicateItemPages()
    {
        Assert.Equal(new[] { "tools", "general", "construction", "gone-only" }, HandbookItemCategories.Codes(CodeEntries!));
    }

    [Fact]
    public void CodesExistsFilterLimitsToPagesThatExist()
    {
        var asked = new List<string>();
        List<string> codes = HandbookItemCategories.Codes(CodeEntries!, key => { asked.Add(key); return key != "gone"; });
        Assert.Equal(new[] { "tools", "general", "construction" }, codes);
        // Only item pages that are not duplicates are looked up.
        Assert.Equal(new[] { "a", "d", "gone" }, asked);
    }

    [Fact]
    public void CodesOfNothing()
    {
        Assert.Empty(HandbookItemCategories.Codes(Array.Empty<HandbookEntry>()));
        Assert.Empty(HandbookItemCategories.Codes(new[] { Page("g", "guide", "tools") }));
        Assert.Throws<ArgumentNullException>(() => HandbookItemCategories.Codes(null!));
    }

    // ---- Sorted ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SortedByLabelWithCodeFallback()
    {
        var names = new Dictionary<string, string?> { ["tools"] = "Tools", ["general"] = "General", ["flora"] = null, ["zeta"] = "" };
        List<(string Code, string Label)> sorted = HandbookItemCategories.Sorted(
            new[] { "tools", "general", null, "", " ", "tools", "flora", "zeta" }, c => names[c], StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new[] { ("flora", "flora"), ("general", "General"), ("tools", "Tools"), ("zeta", "zeta") }, sorted);
    }

    [Fact]
    public void SortedUsesTheComparerAndTiesByCodeOrdinal()
    {
        var names = new Dictionary<string, string> { ["b"] = "Same", ["a"] = "Same", ["B"] = "Same", ["c"] = "alpha", ["d"] = "Beta" };
        List<(string Code, string Label)> ordinal = HandbookItemCategories.Sorted(names.Keys, c => names[c], StringComparer.Ordinal);
        // Ordinal labels: "Beta" < "Same" < "alpha"; the three "Same" by code: "B" < "a" < "b".
        Assert.Equal(new[] { "d", "B", "a", "b", "c" }, ordinal.Select(c => c.Code));

        List<(string Code, string Label)> ignoreCase = HandbookItemCategories.Sorted(names.Keys, c => names[c], StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new[] { "c", "d", "B", "a", "b" }, ignoreCase.Select(c => c.Code));
    }

    [Fact]
    public void SortedDefaultComparerIgnoresCase()
    {
        var names = new Dictionary<string, string> { ["x"] = "cherry", ["y"] = "Banana", ["z"] = "apple" };
        Assert.Equal(new[] { "apple", "Banana", "cherry" }, HandbookItemCategories.Sorted(names.Keys, c => names[c]).Select(c => c.Label));
    }

    [Fact]
    public void SortedCallsLocalizeOncePerDistinctCode()
    {
        var asked = new List<string>();
        HandbookItemCategories.Sorted(new[] { "a", "b", "a", "a" }, c => { asked.Add(c); return c; });
        Assert.Equal(new[] { "a", "b" }, asked.OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact]
    public void SortedNullArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookItemCategories.Sorted(null!, c => c));
        Assert.Throws<ArgumentNullException>(() => HandbookItemCategories.Sorted(new[] { "a" }, null!));
        Assert.Empty(HandbookItemCategories.Sorted(Array.Empty<string>(), c => c));
    }

    // ---- AppliesTo ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, true)] // Everything
    [InlineData("stack", true)] // Blocks and Items
    [InlineData("bookmarks", true)]
    [InlineData("tutorial", false)]
    [InlineData("guide", false)]
    [InlineData("mod-extra", false)]
    [InlineData("", false)]
    [InlineData("Stack", false)]
    public void AppliesTo(string? tab, bool expected) => Assert.Equal(expected, HandbookItemCategories.AppliesTo(tab));

    [Fact]
    public void AppliesToUsesTheTabConstants()
    {
        Assert.True(HandbookItemCategories.AppliesTo(HandbookTabs.Stack));
        Assert.True(HandbookItemCategories.AppliesTo(HandbookTabs.Bookmarks));
        Assert.False(HandbookItemCategories.AppliesTo(HandbookTabs.Tutorial));
    }

    // ---- HandbookQuery.ItemCategory ------------------------------------------------------------------------------------------------

    [Fact]
    public void QueryItemCategoryFiltersItemPagesOnly()
    {
        var query = new HandbookQuery { ItemCategory = "tools" };
        Assert.True(query.Matches(Item("pick", "tools")));
        Assert.False(query.Matches(Item("chair", "decorative")));
        Assert.False(query.Matches(Item("bare")));
        Assert.True(query.Matches(Page("guide")));
        Assert.True(query.Matches(Page("tut", "tutorial")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void QueryWithoutItemCategoryKeepsEveryPage(string? category)
    {
        var query = new HandbookQuery { ItemCategory = category };
        Assert.Null(new HandbookQuery().ItemCategory);
        Assert.True(query.Matches(Item("chair", "decorative")));
        Assert.True(query.Matches(Item("bare")));
        Assert.True(query.Matches(Page("guide")));
    }

    [Fact]
    public void QueryItemCategoryCombinesWithTheOtherFilters()
    {
        HandbookEntry pick = Item("pick", "tools", "general");
        // Duplicates stay out unless included.
        Assert.False(new HandbookQuery { ItemCategory = "tools" }.Matches(pick with { IsDuplicate = true }));
        Assert.True(new HandbookQuery { ItemCategory = "tools", IncludeDuplicates = true }.Matches(pick with { IsDuplicate = true }));
        // Both the creative tab and the item category must hold.
        Assert.True(new HandbookQuery { ItemCategory = "tools", CreativeTab = "general" }.Matches(pick));
        Assert.False(new HandbookQuery { ItemCategory = "tools", CreativeTab = "flora" }.Matches(pick));
        // Category code and keys still apply to non-item pages the item category keeps.
        Assert.False(new HandbookQuery { ItemCategory = "tools", CategoryCode = "stack" }.Matches(Page("guide")));
        Assert.False(new HandbookQuery { ItemCategory = "tools", Keys = new HashSet<string> { "other" } }.Matches(Page("guide")));
        Assert.True(new HandbookQuery { ItemCategory = "tools", Keys = new HashSet<string> { "pick" } }.Matches(pick));
        // The text is ignored by Matches.
        Assert.True(new HandbookQuery { ItemCategory = "tools", Text = "zzz" }.Matches(pick));
    }
}
