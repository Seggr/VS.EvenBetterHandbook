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
    [InlineData("guide", true)] // Guides: an item category keeps every guide, a mod category that mod's guides
    [InlineData("tutorial", false)]
    [InlineData("Guide", false)]
    [InlineData("mod-extra", false)]
    [InlineData("", false)]
    [InlineData("Stack", false)]
    public void AppliesTo(string? tab, bool expected) => Assert.Equal(expected, HandbookItemCategories.AppliesTo(tab));

    [Fact]
    public void AppliesToUsesTheTabConstants()
    {
        Assert.True(HandbookItemCategories.AppliesTo(HandbookTabs.Stack));
        Assert.True(HandbookItemCategories.AppliesTo(HandbookTabs.Bookmarks));
        Assert.True(HandbookItemCategories.AppliesTo(HandbookTabs.Guide));
        Assert.Equal("guide", HandbookTabs.Guide);
        Assert.False(HandbookItemCategories.AppliesTo(HandbookTabs.Tutorial));
    }

    // ---- ShowsOn / VisibleFor ----------------------------------------------------------------------------------------------------

    public static readonly TheoryData<string?> AllTabs = new() { null, "stack", "bookmarks", "tutorial", "guide", "Guide", "mod-extra", "" };

    [Theory]
    [MemberData(nameof(AllTabs))]
    public void AllShowsOnEveryTabIncludingGuides(string? tab)
    {
        Assert.True(HandbookItemCategories.ShowsOn(tab, null));
        Assert.True(HandbookItemCategories.ShowsOn(tab, ""));
    }

    [Theory]
    [MemberData(nameof(AllTabs))]
    public void ModCategoriesShowOnEveryTabIncludingGuides(string? tab)
    {
        Assert.True(HandbookItemCategories.ShowsOn(tab, "mod:x"));
        Assert.True(HandbookItemCategories.ShowsOn(tab, HandbookModCategories.Code("mymod")));
    }

    [Fact]
    public void ItemCategoriesAreHiddenOnGuides()
    {
        Assert.False(HandbookItemCategories.ShowsOn(HandbookTabs.Guide, "tools"));
        Assert.False(HandbookItemCategories.ShowsOn("guide", "blocks"));
        Assert.False(HandbookItemCategories.ShowsOn("guide", "mod")); // not a mod category code: an item category
        Assert.False(HandbookItemCategories.ShowsOn("guide", "mod:")); // "mod:" alone is not a mod category
    }

    [Theory]
    [InlineData(null)] // Everything
    [InlineData("stack")]
    [InlineData("bookmarks")]
    [InlineData("tutorial")]
    [InlineData("mod-extra")] // a custom page category tab
    [InlineData("Guide")] // ordinal: not the Guides tab
    [InlineData("GUIDE")]
    [InlineData("")]
    public void ItemCategoriesShowEverywhereButGuides(string? tab)
    {
        Assert.True(HandbookItemCategories.ShowsOn(tab, "tools"));
        Assert.True(HandbookItemCategories.ShowsOn(tab, "blocks"));
    }

    [Fact]
    public void VisibleForGuidesDropsTheItemCategoriesInOrder()
        => Assert.Equal(new string?[] { "", "mod:a", "mod:b" },
            HandbookItemCategories.VisibleFor("guide", new string?[] { "", "blocks", "mod:a", "tools", "mod:b" }));

    [Fact]
    public void VisibleForGuidesKeepsNullAll()
        => Assert.Equal(new string?[] { null, "mod:a" }, HandbookItemCategories.VisibleFor("guide", new string?[] { null, "tools", "mod:a" }));

    [Theory]
    [InlineData(null)]
    [InlineData("stack")]
    [InlineData("bookmarks")]
    [InlineData("tutorial")]
    [InlineData("mod-extra")]
    [InlineData("Guide")]
    public void VisibleForOtherTabsIsUnchanged(string? tab)
    {
        var codes = new string?[] { "", "blocks", "mod:a", null, "tools", "mod:b" };
        Assert.Equal(codes, HandbookItemCategories.VisibleFor(tab, codes));
    }

    [Fact]
    public void VisibleForReturnsANewList()
    {
        var codes = new List<string?> { "", "tools" };
        List<string?> visible = HandbookItemCategories.VisibleFor(null, codes);
        Assert.NotSame(codes, visible);
        Assert.Equal(codes, visible);
        Assert.Empty(HandbookItemCategories.VisibleFor("guide", Array.Empty<string?>()));
    }

    [Fact]
    public void VisibleForNullCodesThrows()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookItemCategories.VisibleFor("guide", null!));
        Assert.Throws<ArgumentNullException>(() => HandbookItemCategories.VisibleFor(null, null!));
    }

    // ---- Mod categories through Keeps --------------------------------------------------------------------------------------------

    [Fact]
    public void ModCategoryKeepsOnlyThatDomainForItemAndNonItemPages()
    {
        HandbookEntry modItem = Item("mi", "tools") with { Domain = "mymod" };
        HandbookEntry modGuide = Page("mg") with { Domain = "mymod" };
        HandbookEntry modCustom = Page("mc", "mod-extra") with { Domain = "MyMod" }; // domains compare ignoring case
        HandbookEntry otherItem = Item("oi", "tools") with { Domain = "othermod" };
        HandbookEntry vanillaGuide = Page("vg") with { Domain = "game" };
        HandbookEntry unknown = Page("u"); // Domain "" (not known): no mod category keeps it

        Assert.True(HandbookItemCategories.Keeps(modItem, "mod:mymod"));
        Assert.True(HandbookItemCategories.Keeps(modGuide, "mod:mymod"));
        Assert.True(HandbookItemCategories.Keeps(modCustom, "mod:mymod"));
        Assert.False(HandbookItemCategories.Keeps(otherItem, "mod:mymod"));
        Assert.False(HandbookItemCategories.Keeps(vanillaGuide, "mod:mymod"));
        Assert.False(HandbookItemCategories.Keeps(unknown, "mod:mymod"));
        // Unlike an item category, a mod category does narrow non-item pages; and the creative tabs play no part.
        Assert.True(HandbookItemCategories.Keeps(otherItem, "tools"));
        Assert.True(HandbookItemCategories.Keeps(vanillaGuide, "tools"));
        Assert.True(HandbookItemCategories.Keeps(Item("bare") with { Domain = "mymod" }, "mod:mymod"));
    }

    [Theory]
    [InlineData("mod:")] // not a mod code: an item category no item page lists
    [InlineData("mod: ")]
    [InlineData("MOD:mymod")]
    public void NotAModCodeIsAnItemCategory(string category)
    {
        Assert.False(HandbookItemCategories.Keeps(Item("mi", "tools") with { Domain = "mymod" }, category));
        Assert.True(HandbookItemCategories.Keeps(Page("vg") with { Domain = "game" }, category));
        Assert.True(HandbookItemCategories.Keeps(Item("odd", category) with { Domain = "game" }, category));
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

    // ---- HandbookQuery.ItemCategory with a mod category ----------------------------------------------------------------------------

    [Fact]
    public void QueryModCategoryKeepsOnlyThatModsPages()
    {
        var query = new HandbookQuery { ItemCategory = "mod:x" };
        Assert.True(query.Matches(Item("xi", "tools") with { Domain = "x" }));
        Assert.True(query.Matches(Page("xg") with { Domain = "X" }));
        Assert.True(query.Matches(Page("xt", "tutorial") with { Domain = "x" }));
        Assert.False(query.Matches(Item("yi", "tools") with { Domain = "y" }));
        Assert.False(query.Matches(Page("vg") with { Domain = "game" }));
        Assert.False(query.Matches(Page("u")));
    }

    [Fact]
    public void QueryModCategoryCombinesWithTheOtherFilters()
    {
        HandbookEntry pick = Item("pick", "tools") with { Domain = "x" };
        HandbookEntry guide = Page("guide") with { Domain = "x" };
        Assert.False(new HandbookQuery { ItemCategory = "mod:x" }.Matches(pick with { IsDuplicate = true }));
        Assert.True(new HandbookQuery { ItemCategory = "mod:x", IncludeDuplicates = true }.Matches(pick with { IsDuplicate = true }));
        Assert.True(new HandbookQuery { ItemCategory = "mod:x", CreativeTab = "tools" }.Matches(pick));
        Assert.False(new HandbookQuery { ItemCategory = "mod:x", CreativeTab = "flora" }.Matches(pick));
        Assert.True(new HandbookQuery { ItemCategory = "mod:x", CategoryCode = "guide" }.Matches(guide));
        Assert.False(new HandbookQuery { ItemCategory = "mod:x", CategoryCode = "stack" }.Matches(guide));
        Assert.False(new HandbookQuery { ItemCategory = "mod:x", Keys = new HashSet<string> { "other" } }.Matches(guide));
        Assert.True(new HandbookQuery { ItemCategory = "mod:x", Text = "zzz" }.Matches(guide));
    }

    [Fact]
    public void ModCategorySearchAgreesWithMatches()
    {
        string[] domains = { "x", "X", "y", "game", "" };
        var entries = new List<HandbookEntry>();
        int i = 0;
        foreach (string domain in domains)
        {
            foreach (bool item in new[] { true, false })
            {
                foreach (bool duplicate in new[] { false, true })
                {
                    HandbookEntry e = item ? Item("p" + i.ToString("D3"), "tools") : Page("p" + i.ToString("D3"));
                    entries.Add(e with { Title = "zq page " + i, Body = "zq body", Domain = domain, IsDuplicate = duplicate, Order = i });
                    i++;
                }
            }
        }
        using HandbookIndex index = HandbookCorpus.BuildIndex(entries, batchSize: 7);
        foreach (HandbookQuery filter in new[]
        {
            new HandbookQuery { ItemCategory = "mod:x" },
            new HandbookQuery { ItemCategory = "mod:y", IncludeDuplicates = true },
            new HandbookQuery { ItemCategory = "mod:game" },
            new HandbookQuery { ItemCategory = "mod:none" },
        })
        {
            string[] expected = entries.Where(filter.Matches).Select(e => e.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, index.Search(filter with { Text = "zq" }).Hits.Select(h => h.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(expected, index.Browse(filter).Hits.Select(h => h.Key).OrderBy(k => k, StringComparer.Ordinal));
        }
        // "mod:x" keeps both spellings of the domain, item and non-item pages, no duplicates: p000, p002, p004, p006.
        Assert.Equal(new[] { "p000", "p002", "p004", "p006" },
            entries.Where(new HandbookQuery { ItemCategory = "mod:x" }.Matches).Select(e => e.Key));
    }
}
