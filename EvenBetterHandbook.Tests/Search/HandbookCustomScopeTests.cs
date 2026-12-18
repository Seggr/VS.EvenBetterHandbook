using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// Custom search scopes and ranking boosts (API contract 3): <see cref="HandbookRanking.ScopeMatches"/>, the boost in
/// <see cref="HandbookRanking.Compare"/> / <see cref="HandbookTiers.CompareComponents"/> (<see cref="HandbookEntry.RankWeight"/>),
/// <see cref="HandbookTiers.RankScope"/> (group <see cref="HandbookTier.Scope"/>), <see cref="HandbookTierCodes"/> and
/// <see cref="HandbookIndex.SearchScope"/> (Lucene agrees with the linear scan, long scope-text runs).
/// </summary>
public sealed class HandbookCustomScopeTests
{
    private const string Lore = "custom:m:lore";
    private const string Other = "custom:m:other";

    private static HandbookEntry E(string key, string title, string? lore = null, string? other = null, string body = "",
        HandbookKind kind = HandbookKind.Stack, int order = 0, float weight = 1f, float boost = 0f, bool excluded = false) => new()
    {
        Key = key,
        Title = title,
        Body = body,
        Kind = kind,
        CategoryCode = kind == HandbookKind.Tutorial ? "tutorial" : "stack",
        Order = order,
        SearchWeight = weight,
        Boost = boost,
        ExcludedFromSearch = excluded,
        ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { (Lore, lore), (Other, other) }),
    };

    private static string[] Keys(IEnumerable<HandbookHit> hits) => hits.Select(h => h.Key).ToArray();

    private static string[] Shape(IEnumerable<HandbookTierGroup> groups)
        => groups.Select(g => g.Tier + ": " + string.Join(", ", g.Hits.Select(h => h.Key))).ToArray();

    // ---- ScopeMatches --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ScopeMatchesCountsOnlyThatScopesText()
    {
        HandbookEntry entry = E("a", "Dragon", lore: "dragon fire\nred dragon", other: "dragon", body: "dragon");
        var ranking = new HandbookRanking("dragon");
        Assert.Equal(2, ranking.ScopeMatches(entry, Lore));
        Assert.Equal(1, ranking.ScopeMatches(entry, Other));
        Assert.Equal(0, ranking.ScopeMatches(entry, "custom:m:none"));
        Assert.Equal(0, ranking.ScopeMatches(entry, null));
        Assert.Equal(0, ranking.ScopeMatches(entry, ""));
        Assert.Throws<ArgumentNullException>(() => ranking.ScopeMatches(null!, Lore));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("(")]
    public void ScopeMatchesIsZeroWithoutTextEvenForAMatchAllText(string text)
    {
        var ranking = new HandbookRanking(text);
        Assert.Equal(0, ranking.ScopeMatches(E("a", "Dragon"), Lore));
        Assert.Equal(0, ranking.ScopeMatches(E("a", "Dragon") with { ScopeTexts = null! }, Lore));
        // With a text, the match-all text matches it everywhere (Length + 1).
        Assert.Equal(3, ranking.ScopeMatches(E("a", "Dragon", lore: "ab"), Lore));
    }

    // ---- boosts: Compare / CompareComponents ---------------------------------------------------------------------------------------

    private static HandbookHit Hit(HandbookEntry entry, HandbookMatch match = default) => new(entry, match);

    [Fact]
    public void CompareUsesSearchWeightPlusBoost()
    {
        var match = new HandbookMatch(1, 1, 0);
        HandbookHit boosted = Hit(E("boosted", "Same", weight: 1f, boost: 2f, order: 9), match);
        HandbookHit heavy = Hit(E("heavy", "Same", weight: 2f, order: 0), match);
        Assert.True(HandbookRanking.Compare(boosted, heavy) < 0);
        Assert.True(HandbookRanking.Compare(heavy, boosted) > 0);
        // A negative boost sinks a page below an equal one.
        HandbookHit sunk = Hit(E("sunk", "Same", weight: 2f, boost: -1.5f, order: 0), match);
        HandbookHit plain = Hit(E("plain", "Same", weight: 1f, order: 9), match);
        Assert.True(HandbookRanking.Compare(plain, sunk) < 0);
    }

    [Fact]
    public void BoostNeverBeatsTheMatchCounts()
    {
        HandbookHit title = Hit(E("title", "Copper", boost: -10f), new HandbookMatch(1, 1, 0));
        HandbookHit keyword = Hit(E("keyword", "Ingot", boost: 10f), new HandbookMatch(0, 0, 5, 1));
        HandbookHit body = Hit(E("body", "Anvil", boost: 10f), new HandbookMatch(0, 0, 9));
        Assert.True(HandbookRanking.Compare(title, keyword) < 0);
        Assert.True(HandbookRanking.Compare(keyword, body) < 0);
    }

    [Fact]
    public void CompareComponentsUsesSearchWeightPlusBoostFirst()
    {
        HandbookHit boosted = Hit(E("boosted", "Much longer title", weight: 1f, boost: 1.5f, order: 9));
        HandbookHit heavy = Hit(E("heavy", "Short", weight: 2f, order: 0));
        Assert.True(HandbookTiers.CompareComponents(boosted, heavy) < 0);
        HandbookHit tie = Hit(E("tie", "Short", weight: 2.5f, order: 9));
        // RankWeight 2.5 each: the shorter title wins.
        Assert.True(HandbookTiers.CompareComponents(tie, boosted) < 0);
    }

    [Fact]
    public void ABoostReordersEqualMatchesWithoutChangingTheMatchSet()
    {
        HandbookEntry[] plain =
        {
            E("a", "Copper ingot", order: 0),
            E("b", "Copper plate", order: 1),
            E("c", "Anvil", body: "copper", order: 2),
            E("d", "Bowl", order: 3),
        };
        HandbookEntry[] boosted = plain.Select(p => p.Key switch
        {
            "b" => p with { Boost = 3f },
            "d" => p with { Boost = 10f }, // no match: a boost never adds one
            _ => p,
        }).ToArray();
        string[] before = Keys(HandbookLinearSearch.Search(plain, new HandbookQuery { Text = "copper" }).Hits);
        string[] after = Keys(HandbookLinearSearch.Search(boosted, new HandbookQuery { Text = "copper" }).Hits);
        Assert.Equal(new[] { "a", "b", "c" }, before);
        Assert.Equal(new[] { "b", "a", "c" }, after);
        Assert.Equal(before.OrderBy(k => k), after.OrderBy(k => k));
        // The browse order ignores boosts.
        Assert.Equal(Keys(HandbookLinearSearch.Browse(plain, new HandbookQuery()).Hits), Keys(HandbookLinearSearch.Browse(boosted, new HandbookQuery()).Hits));
        Assert.Equal(Shape(HandbookTiers.Rank(plain, "", HandbookSearchScope.All)), Shape(HandbookTiers.Rank(boosted, "", HandbookSearchScope.All)));
    }

    [Fact]
    public void ABoostReordersTheComponentsGroup()
    {
        HandbookEntry[] pages =
        {
            new() { Key = "a", Title = "Pickaxe", Components = "copper", Order = 0, CategoryCode = "stack", Kind = HandbookKind.Stack },
            new() { Key = "b", Title = "Saw", Components = "copper", Order = 1, CategoryCode = "stack", Kind = HandbookKind.Stack, Boost = -0.5f },
            new() { Key = "c", Title = "Hammer", Components = "copper", Order = 2, CategoryCode = "stack", Kind = HandbookKind.Stack, Boost = 0.5f },
        };
        Assert.Equal(new[] { "Components: c, a, b" }, Shape(HandbookTiers.Rank(pages, "copper", HandbookSearchScope.Components)));
    }

    // ---- RankScope -----------------------------------------------------------------------------------------------------------------

    private static readonly HandbookEntry[] ScopePages =
    {
        E("title-only", "Dragon", body: "dragon", order: 0), // matches the title and body, not the scope
        E("lore", "Sword", lore: "a dragon slayer", order: 1),
        E("lore-boost", "Shield of the long name", lore: "dragon", boost: 2f, order: 2),
        E("lore-short", "Axe", lore: "dragon", order: 3),
        E("other", "Bow", other: "dragon", order: 4),
        E("tut", "Taming", lore: "dragon riding", kind: HandbookKind.Tutorial, order: 5),
        E("tut-heavy", "Riding basics", lore: "dragon", kind: HandbookKind.Tutorial, weight: 2f, order: 6),
        E("hidden", "Egg", lore: "dragon egg", excluded: true, order: 7),
    };

    [Fact]
    public void RankScopeListsOnlyScopeTextMatchesInTheScopeGroup()
    {
        List<HandbookTierGroup> groups = HandbookTiers.RankScope(ScopePages, "dragon", Lore);
        // Order inside both groups: RankWeight desc, shorter title, page order.
        Assert.Equal(new[] { "Tutorials: tut-heavy, tut", "Scope: lore-boost, lore-short, lore" }, Shape(groups));
    }

    [Fact]
    public void RankScopeOtherScopeAndNoMatch()
    {
        Assert.Equal(new[] { "Scope: other" }, Shape(HandbookTiers.RankScope(ScopePages, "dragon", Other)));
        Assert.Empty(HandbookTiers.RankScope(ScopePages, "dragon", "custom:m:unknown"));
        Assert.Empty(HandbookTiers.RankScope(ScopePages, "griffin", Lore));
    }

    [Fact]
    public void RankScopeWithoutTutorialsHasOnlyTheScopeGroup()
        => Assert.Equal(new[] { "Scope: lore" }, Shape(HandbookTiers.RankScope(ScopePages, "slayer", Lore)));

    [Fact]
    public void RankScopeEmptyTextBrowses()
        => Assert.Equal(Shape(HandbookTiers.Rank(ScopePages, "", HandbookSearchScope.All)), Shape(HandbookTiers.RankScope(ScopePages, "", Lore)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void RankScopeWithoutAScopeIsRankAll(string? scope)
    {
        foreach (string text in new[] { "dragon", "", "sword" })
        {
            Assert.Equal(Shape(HandbookTiers.Rank(ScopePages, text, HandbookSearchScope.All)), Shape(HandbookTiers.RankScope(ScopePages, text, scope)));
        }
    }

    [Fact]
    public void ScopeAllDoesNotSearchScopeTexts()
    {
        Assert.DoesNotContain("lore", Shape(HandbookTiers.Rank(ScopePages, "slayer", HandbookSearchScope.All)).SelectMany(s => s.Split(", ")));
        Assert.Empty(HandbookLinearSearch.Search(ScopePages, new HandbookQuery { Text = "slayer" }).Hits);
    }

    [Fact]
    public void RankScopeArgumentsMustNotBeNull()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.RankScope(null!, "x", Lore));
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.RankScope(ScopePages, null!, Lore));
    }

    [Fact]
    public void ScopeTierCode()
    {
        Assert.Equal("scope", HandbookTierCodes.Code(HandbookTier.Scope));
        Assert.Equal("evenbetterhandbook:group-scope", HandbookTierCodes.LangKey(HandbookTier.Scope));
        Assert.True(HandbookTiers.ShowHeaders(new[] { HandbookTier.Scope }));
    }

    // ---- HandbookIndex.SearchScope -------------------------------------------------------------------------------------------------

    private static List<HandbookEntry> ScopeCorpus()
    {
        var pages = new List<HandbookEntry>(ScopePages);
        var random = new Random(11);
        string[] words = { "dragon", "wyrm", "fire", "écaille", "egg", "slayer", "red" };
        for (int i = 0; i < 80; i++)
        {
            string Text() => string.Join(" ", Enumerable.Range(0, random.Next(0, 4)).Select(_ => words[random.Next(words.Length)]));
            pages.Add(E("gen" + i, "Page " + words[random.Next(words.Length)] + " " + i, lore: Text(), other: Text(), body: Text(),
                kind: random.Next(6) == 0 ? HandbookKind.Tutorial : HandbookKind.Stack, order: 100 + i, weight: random.Next(1, 3),
                boost: random.Next(-1, 2), excluded: random.Next(10) == 0));
        }
        return pages;
    }

    [Theory]
    [InlineData("dragon")]
    [InlineData("DRAGON fire")]
    [InlineData("ecaille")]
    [InlineData("écaille")]
    [InlineData("rag")]
    [InlineData("zzz")]
    [InlineData("slayer egg")]
    public void SearchScopeLuceneAgreesWithTheLinearScan(string text)
    {
        using var index = new HandbookIndex();
        index.Upsert(ScopeCorpus());
        foreach (string scope in new[] { Lore, Other, "custom:m:unknown" })
        {
            foreach (HandbookQuery query in new[] { new HandbookQuery { Text = text }, new HandbookQuery { Text = text, CategoryCode = "tutorial" } })
            {
                List<HandbookTierGroup> lucene = index.SearchScope(query, scope);
                List<HandbookTierGroup> linear = index.SearchScope(query, scope, forceLinear: true);
                Assert.Equal(Shape(linear), Shape(lucene));
                // And the pure reference over every entry.
                Assert.Equal(Shape(HandbookTiers.RankScope(index.GetEntries().Where(query.Matches), text, scope)), Shape(linear));
            }
        }
    }

    [Fact]
    public void SearchScopeOnlySearchesThatScopesField()
    {
        using var index = new HandbookIndex();
        index.Upsert(ScopePages);
        Assert.Equal(new[] { "Scope: lore" }, Shape(index.SearchScope(new HandbookQuery { Text = "slayer" }, Lore)));
        Assert.Empty(index.SearchScope(new HandbookQuery { Text = "slayer" }, Other));
        // The built-in scopes and Search never look at scope texts.
        Assert.Empty(index.SearchTiers(new HandbookQuery { Text = "slayer" }, HandbookSearchScope.All));
        Assert.Empty(index.Search(new HandbookQuery { Text = "slayer" }).Hits);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void SearchScopeWithoutAScopeIsSearchTiersAll(string? scope)
    {
        using var index = new HandbookIndex();
        index.Upsert(ScopePages);
        var query = new HandbookQuery { Text = "dragon" };
        Assert.Equal(Shape(index.SearchTiers(query, HandbookSearchScope.All)), Shape(index.SearchScope(query, scope)));
    }

    [Fact]
    public void ALongScopeTextRunIsAlwaysACandidate()
    {
        string run = new string('x', 252) + "dragon" + new string('y', 10);
        using var index = new HandbookIndex();
        index.Upsert(new[] { E("long", "Sword", lore: run), E("short", "Axe", lore: "wyrm") });
        Assert.Equal(new[] { "Scope: long" }, Shape(index.SearchScope(new HandbookQuery { Text = "dragon" }, Lore)));
        Assert.Equal(Shape(index.SearchScope(new HandbookQuery { Text = "dragon" }, Lore, forceLinear: true)),
            Shape(index.SearchScope(new HandbookQuery { Text = "dragon" }, Lore)));
    }
}
