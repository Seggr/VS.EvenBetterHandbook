using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// Search exclusion (API contract 3, <see cref="HandbookEntry.ExcludedFromSearch"/>): an excluded page is hidden from every text search
/// AND every browse (<see cref="HandbookLinearSearch"/>, <see cref="HandbookIndex"/> Search / Browse / SearchTiers / Suggest,
/// <see cref="HandbookTiers.Rank"/> / <see cref="HandbookTiers.RankScope"/>), counts for no category list, but still exists
/// (<see cref="HandbookIndex.TryGet"/>) and a list of explicit keys built outside the index (the Bookmarks tab's browse,
/// <see cref="HandbookTiers.SplitBrowse{T}"/>) still holds it; a text search over the bookmarked keys skips it.
/// </summary>
public sealed class HandbookExclusionTests
{
    private static HandbookEntry E(string key, string title, bool excluded = false, string body = "", HandbookKind kind = HandbookKind.Stack,
        int order = 0, string domain = "", bool item = false, string[]? tabs = null, string customCategories = "", string keywords = "",
        string? scope = null) => new()
    {
        Key = key,
        Title = title,
        Body = body,
        Kind = kind,
        CategoryCode = kind == HandbookKind.Tutorial ? "tutorial" : kind == HandbookKind.Guide ? "guide" : "stack",
        Order = order,
        Domain = domain,
        IsItemPage = item,
        CreativeTabs = tabs ?? Array.Empty<string>(),
        CustomCategories = customCategories,
        Keywords = keywords,
        ScopeTexts = scope is null ? HandbookScopeTexts.Empty : HandbookScopeTexts.From(new (string?, string?)[] { (Scope, scope) }),
        ExcludedFromSearch = excluded,
    };

    private const string Scope = "custom:m:lore";

    private static readonly HandbookEntry[] Pages =
    {
        E("iron", "Iron ingot", order: 0, scope: "iron lore"),
        E("hidden", "Iron plate", excluded: true, order: 1, keywords: "iron", scope: "iron lore"),
        E("tut", "Iron tutorial", kind: HandbookKind.Tutorial, order: 2),
        E("tut-hidden", "Iron basics", excluded: true, kind: HandbookKind.Tutorial, order: 3),
        E("body", "Anvil", body: "iron", order: 4),
        E("body-hidden", "Bellows", excluded: true, body: "iron", order: 5),
    };

    private static readonly string[] Hidden = { "hidden", "tut-hidden", "body-hidden" };

    private static string[] Keys(IEnumerable<HandbookHit> hits) => hits.Select(h => h.Key).ToArray();

    private static string[] TierKeys(IEnumerable<HandbookTierGroup> groups) => groups.SelectMany(g => g.Hits).Select(h => h.Key).ToArray();

    private static HandbookIndex Index()
    {
        var index = new HandbookIndex();
        index.Upsert(Pages);
        return index;
    }

    // ---- pure paths ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("iron")]
    [InlineData(" ")] // vanilla's match-everything text
    public void LinearSearchLeavesExcludedPagesOut(string text)
    {
        string[] keys = Keys(HandbookLinearSearch.Search(Pages, new HandbookQuery { Text = text }).Hits);
        Assert.NotEmpty(keys);
        Assert.Empty(keys.Intersect(Hidden));
    }

    [Fact]
    public void LinearBrowseLeavesExcludedPagesOut()
        => Assert.Equal(new[] { "iron", "tut", "body" }, Keys(HandbookLinearSearch.Browse(Pages, new HandbookQuery()).Hits));

    [Fact]
    public void LinearBrowseTotalCountsOnlyListedPages()
    {
        HandbookResults results = HandbookLinearSearch.Browse(Pages, new HandbookQuery(), max: 1);
        Assert.Equal(3, results.TotalHits);
        Assert.Equal(new[] { "iron" }, Keys(results.Hits));
    }

    [Theory]
    [InlineData(HandbookSearchScope.All)]
    [InlineData(HandbookSearchScope.Title)]
    [InlineData(HandbookSearchScope.Body)]
    public void TiersLeaveExcludedPagesOutOfSearchesAndBrowses(HandbookSearchScope scope)
    {
        Assert.Empty(TierKeys(HandbookTiers.Rank(Pages, "iron", scope)).Intersect(Hidden));
        List<HandbookTierGroup> browse = HandbookTiers.Rank(Pages, "", scope);
        Assert.Equal(new[] { "Tutorials: tut", "Pages: iron, body" },
            browse.Select(g => g.Tier + ": " + string.Join(", ", g.Hits.Select(h => h.Key))));
    }

    [Fact]
    public void RankScopeLeavesExcludedPagesOut()
    {
        Assert.Equal(new[] { "iron" }, TierKeys(HandbookTiers.RankScope(Pages, "iron", Scope)));
        Assert.Equal(new[] { "tut", "iron", "body" }, TierKeys(HandbookTiers.RankScope(Pages, "", Scope)));
    }

    [Fact]
    public void RankingLeavesExcludedPagesOutOfATextSearch()
        => Assert.Equal(new[] { "iron", "tut", "body" }, Keys(new HandbookRanking("iron").Rank(Pages)));

    [Fact]
    public void RankingWithEmptyTextLeavesExcludedPagesOutAndKeepsHandbookOrder()
    {
        // Candidates handed in reversed: an empty text ranks in handbook order (Order asc), not input order.
        Assert.Equal(new[] { "iron", "tut", "body" }, Keys(new HandbookRanking("").Rank(Pages.Reverse())));
        Assert.Equal(new[] { "iron", "tut", "body" }, Keys(new HandbookRanking("").Rank(Pages)));
    }

    // ---- HandbookIndex -------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("iron", false)]
    [InlineData("iron", true)]
    [InlineData("plate", false)] // only the excluded page's title matches
    [InlineData("plate", true)]
    [InlineData(" ", false)] // linear path
    public void IndexSearchLeavesExcludedPagesOut(string text, bool forceLinear)
    {
        using HandbookIndex index = Index();
        string[] keys = Keys(index.Search(new HandbookQuery { Text = text }, forceLinear: forceLinear).Hits);
        Assert.Empty(keys.Intersect(Hidden));
        Assert.Equal(text == "plate", keys.Length == 0);
    }

    [Fact]
    public void IndexBrowseAndEmptyTextSearchLeaveExcludedPagesOut()
    {
        using HandbookIndex index = Index();
        Assert.Equal(new[] { "iron", "tut", "body" }, Keys(index.Browse(new HandbookQuery()).Hits));
        HandbookResults empty = index.Search(new HandbookQuery { Text = "" });
        Assert.Equal(HandbookSearchPath.Browse, empty.Path);
        Assert.Equal(new[] { "iron", "tut", "body" }, Keys(empty.Hits));
        Assert.Equal(3, empty.TotalHits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndexTiersLeaveExcludedPagesOut(bool forceLinear)
    {
        using HandbookIndex index = Index();
        foreach (HandbookSearchScope scope in Enum.GetValues<HandbookSearchScope>())
        {
            Assert.Empty(TierKeys(index.SearchTiers(new HandbookQuery { Text = "iron" }, scope, forceLinear)).Intersect(Hidden));
            Assert.Equal(new[] { "tut", "iron", "body" }, TierKeys(index.SearchTiers(new HandbookQuery(), scope, forceLinear)));
        }
        Assert.Equal(new[] { "iron" }, TierKeys(index.SearchScope(new HandbookQuery { Text = "iron" }, Scope, forceLinear)));
        Assert.Equal(new[] { "tut", "iron", "body" }, TierKeys(index.SearchScope(new HandbookQuery(), Scope, forceLinear)));
    }

    [Fact]
    public void SuggestSkipsExcludedPages()
    {
        using var index = new HandbookIndex();
        index.Upsert(new[] { E("shown", "Copper plate", order: 1), E("hidden", "Copper ingot", excluded: true, order: 0) });
        Assert.Equal(new[] { "shown" }, Keys(index.Suggest(new HandbookQuery { Text = "coper" }).Hits));
        Assert.Empty(index.Suggest(new HandbookQuery { Text = "ingoot" }).Hits);
    }

    [Fact]
    public void AnExcludedPageStillExists()
    {
        using HandbookIndex index = Index();
        Assert.Equal(Pages.Length, index.Count);
        Assert.True(index.TryGet("hidden", out HandbookEntry? hidden));
        Assert.True(hidden!.ExcludedFromSearch);
        Assert.Contains(index.GetEntries(), e => e.Key == "hidden");
    }

    // ---- Bookmarks -----------------------------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Bookmarked = new(StringComparer.Ordinal) { "hidden", "body" };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATextSearchOverTheBookmarksSkipsAnExcludedPage(bool forceLinear)
    {
        using HandbookIndex index = Index();
        var query = new HandbookQuery { Text = "iron", Keys = Bookmarked, IncludeDuplicates = true };
        Assert.Equal(new[] { "body" }, Keys(index.Search(query, forceLinear: forceLinear).Hits));
        Assert.Equal(new[] { "body" }, TierKeys(index.SearchTiers(query, HandbookSearchScope.All, forceLinear)));
    }

    [Fact]
    public void TheBookmarksBrowseOfExplicitKeysStillListsAnExcludedPage()
    {
        // The Bookmarks tab browses its own key list (bookmark order), not the index: nothing is filtered there.
        string[] bookmarks = { "hidden", "tut-hidden", "body" };
        List<(HandbookTier Tier, List<string> Items)> groups = HandbookTiers.SplitBrowse(bookmarks,
            key => Pages.Single(p => p.Key == key).Kind == HandbookKind.Tutorial);
        Assert.Equal(new[] { "Tutorials: tut-hidden", "Pages: hidden, body" }, groups.Select(g => g.Tier + ": " + string.Join(", ", g.Items)));
    }

    // ---- category lists ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ItemCategoryCodesIgnoreExcludedPages()
    {
        HandbookEntry[] entries =
        {
            E("a", "A", item: true, tabs: new[] { "tools" }),
            E("b", "B", excluded: true, item: true, tabs: new[] { "hidden-only", "tools" }),
        };
        Assert.Equal(new[] { "tools" }, HandbookItemCategories.Codes(entries));
    }

    [Fact]
    public void ModDomainsIgnoreExcludedPages()
    {
        HandbookEntry[] entries =
        {
            E("a", "A", domain: "shown"),
            E("b", "B", excluded: true, domain: "hiddenmod"),
            E("c", "C", excluded: true, domain: "shown"),
        };
        Assert.Equal(new[] { "shown" }, HandbookModCategories.Domains(entries));
    }

    [Fact]
    public void CustomCategoriesWithPagesIgnoreExcludedPages()
    {
        HandbookEntry[] entries =
        {
            E("a", "A", customCategories: "custom:m:shown"),
            E("b", "B", excluded: true, customCategories: "custom:m:hidden\ncustom:m:shown"),
        };
        Assert.Equal(new[] { "custom:m:shown" }, HandbookCustomCategories.WithPages(new[] { "custom:m:hidden", "custom:m:shown" }, entries));
    }
}
