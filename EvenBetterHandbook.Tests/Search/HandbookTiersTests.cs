using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookTiers"/> (the tiered search grouping and order, browse split, the resolve-and-limit step, header rows),
/// <see cref="HandbookSearchScopes"/> and <see cref="HandbookTierCodes"/> (public API codes and lang keys).
/// </summary>
public sealed class HandbookTiersTests
{
    private static HandbookEntry E(string key, string title, string body = "", string components = "", HandbookKind kind = HandbookKind.Stack,
        int order = 0, float weight = 1f) => new()
    {
        Key = key,
        Title = title,
        Body = body,
        Components = components,
        Kind = kind,
        CategoryCode = kind switch
        {
            HandbookKind.Tutorial => "tutorial",
            HandbookKind.Guide => "guide",
            HandbookKind.Stack => "stack",
            _ => "other",
        },
        Order = order,
        SearchWeight = weight,
    };

    private static HandbookHit Hit(HandbookEntry entry) => new(entry, default);

    /// <summary>Groups as comparable strings: <c>Tier: key1, key2</c>.</summary>
    private static string[] Format(IEnumerable<(HandbookTier Tier, string[] Keys)> groups)
        => groups.Select(g => g.Tier + ": " + string.Join(", ", g.Keys)).ToArray();

    private static string[] Shape(IEnumerable<HandbookTierGroup> groups)
        => Format(groups.Select(g => (g.Tier, g.Hits.Select(h => h.Key).ToArray())));

    private static void AssertGroups(IEnumerable<HandbookTierGroup> actual, params (HandbookTier Tier, string[] Keys)[] expected)
        => Assert.Equal(Format(expected), Shape(actual));

    // ---- Rank: groups ----------------------------------------------------------------------------------------------------------

    private static readonly HandbookEntry[] Mixed =
    {
        E("title", "Iron ingot", order: 1),
        E("parts", "Pickaxe", components: "iron ore\ncharcoal", order: 2),
        E("body", "Anvil", body: "made of iron", order: 3),
        E("none", "Bowl", body: "clay", components: "clay", order: 4),
        E("tut-body", "Getting started", body: "find iron", kind: HandbookKind.Tutorial, order: 5),
        E("tut-title", "Iron age", kind: HandbookKind.Tutorial, order: 6),
        E("tut-parts", "Crafting", components: "iron", kind: HandbookKind.Tutorial, order: 7),
        E("tut-none", "Moving", body: "walk", kind: HandbookKind.Tutorial, order: 8),
    };

    [Fact]
    public void EveryMatchingPageGoesIntoItsGroup()
    {
        List<HandbookTierGroup> groups = HandbookTiers.Rank(Mixed, "iron", HandbookSearchScope.All);
        // Tutorials: vanilla's comparator (strict title match first, then the shorter title "Crafting" before "Getting started").
        AssertGroups(groups,
            (HandbookTier.Tutorials, new[] { "tut-title", "tut-parts", "tut-body" }),
            (HandbookTier.Title, new[] { "title" }),
            (HandbookTier.Components, new[] { "parts" }),
            (HandbookTier.Body, new[] { "body" }));
    }

    [Fact]
    public void HitsCarryVanillasMatchCounts()
    {
        List<HandbookTierGroup> groups = HandbookTiers.Rank(Mixed, "iron", HandbookSearchScope.All);
        var ranking = new HandbookRanking("iron");
        foreach (HandbookHit hit in groups.SelectMany(g => g.Hits))
        {
            Assert.Equal(ranking.Match(hit.Entry), hit.Match);
        }
    }

    [Fact]
    public void ThePageGoesIntoItsHighestGroupOnly()
    {
        var entries = new[]
        {
            E("all-three", "Iron pickaxe", body: "iron", components: "iron ore", order: 1),
            E("parts-and-body", "Pickaxe", body: "iron", components: "iron ore", order: 2),
            E("title-and-body", "Iron axe", body: "iron", order: 3),
        };
        List<HandbookTierGroup> groups = HandbookTiers.Rank(entries, "iron", HandbookSearchScope.All);
        AssertGroups(groups,
            (HandbookTier.Title, new[] { "title-and-body", "all-three" }), // shorter title first
            (HandbookTier.Components, new[] { "parts-and-body" }));
        string[] all = groups.SelectMany(g => g.Hits).Select(h => h.Key).ToArray();
        Assert.Equal(all.Length, all.Distinct().Count());
    }

    [Fact]
    public void TutorialsArePinnedFirstWhateverFieldMatched()
    {
        var entries = new[]
        {
            E("page", "Iron ingot", order: 0, weight: 5f),
            E("tut", "Basics", body: "iron", kind: HandbookKind.Tutorial, order: 9),
        };
        AssertGroups(HandbookTiers.Rank(entries, "iron", HandbookSearchScope.All),
            (HandbookTier.Tutorials, new[] { "tut" }),
            (HandbookTier.Title, new[] { "page" }));
    }

    [Fact]
    public void OnlyTutorialsMatching()
    {
        AssertGroups(HandbookTiers.Rank(Mixed, "walk", HandbookSearchScope.All), (HandbookTier.Tutorials, new[] { "tut-none" }));
    }

    [Fact]
    public void NoMatchGivesNoGroups()
    {
        Assert.Empty(HandbookTiers.Rank(Mixed, "zzz", HandbookSearchScope.All));
        Assert.Empty(HandbookTiers.Rank(Array.Empty<HandbookEntry>(), "iron", HandbookSearchScope.All));
    }

    [Fact]
    public void TitleScopeLooksAtTheTitleOnly()
    {
        AssertGroups(HandbookTiers.Rank(Mixed, "iron", HandbookSearchScope.Title),
            (HandbookTier.Tutorials, new[] { "tut-title" }),
            (HandbookTier.Title, new[] { "title" }));
    }

    [Fact]
    public void ComponentsScopeLooksAtTheComponentsOnly()
    {
        var entries = Mixed.Append(E("title-and-parts", "Iron pickaxe", components: "iron ore", order: 9)).ToArray();
        // A title match does not hide the components match when the scope does not look at the title.
        AssertGroups(HandbookTiers.Rank(entries, "iron", HandbookSearchScope.Components),
            (HandbookTier.Tutorials, new[] { "tut-parts" }),
            (HandbookTier.Components, new[] { "parts", "title-and-parts" }));
    }

    [Fact]
    public void BodyScopeLooksAtTheBodyOnly()
    {
        var entries = Mixed.Append(E("all-three", "Iron pickaxe", body: "iron", components: "iron ore", order: 9)).ToArray();
        // The body group keeps vanilla's comparator, whose title counts come first even in the Body scope ("all-three" has a strict
        // title match), so the page whose title also matches leads.
        AssertGroups(HandbookTiers.Rank(entries, "iron", HandbookSearchScope.Body),
            (HandbookTier.Tutorials, new[] { "tut-body" }),
            (HandbookTier.Body, new[] { "all-three", "body" }));
    }

    [Fact]
    public void UnknownScopeValueSearchesNothing()
    {
        // Out-of-range values look at no field (SearchesTitle/Components/Body all false).
        Assert.Empty(HandbookTiers.Rank(Mixed, "iron", (HandbookSearchScope)42));
    }

    // ---- Rank: order inside the groups -----------------------------------------------------------------------------------------

    [Fact]
    public void TitleAndBodyGroupsUseVanillasComparator()
    {
        var entries = new[]
        {
            E("substring", "Ironwood plank", order: 0), // title match, no strict match
            E("strict", "Iron plank", order: 1), // strict title match
            E("twice", "Iron iron", order: 2), // two strict matches
            E("heavy", "Ironbark", order: 3, weight: 2f),
            E("b-long", "Anvil block", body: "iron", order: 0),
            E("b-short", "Anvil", body: "iron", order: 1),
            E("b-more", "Anvil", body: "iron iron", order: 2),
        };
        List<HandbookTierGroup> groups = HandbookTiers.Rank(entries, "iron", HandbookSearchScope.All);
        var title = groups.Single(g => g.Tier == HandbookTier.Title).Hits.Select(h => h.Key).ToArray();
        var body = groups.Single(g => g.Tier == HandbookTier.Body).Hits.Select(h => h.Key).ToArray();
        Assert.Equal(new[] { "twice", "strict", "heavy", "substring" }, title);
        Assert.Equal(new[] { "b-more", "b-short", "b-long" }, body);

        foreach (HandbookTierGroup group in groups)
        {
            var copy = group.Hits.ToList();
            copy.Sort(HandbookRanking.Compare);
            Assert.Equal(copy.Select(h => h.Key), group.Hits.Select(h => h.Key));
        }
    }

    [Fact]
    public void ComponentsGroupIsWeightThenTitleLengthThenOrder()
    {
        var entries = new[]
        {
            E("long", "Long title here", components: "iron", order: 0),
            E("short-late", "Short", components: "iron", order: 9),
            E("short-early", "Small", components: "iron", order: 3),
            E("heavy", "The longest title of them all", components: "iron", order: 50, weight: 2f),
            // More component matches do not rank higher.
            E("many", "Long title here", components: "iron\niron\niron ore\niron nugget", order: 1),
        };
        List<HandbookTierGroup> groups = HandbookTiers.Rank(entries, "iron", HandbookSearchScope.All);
        AssertGroups(groups, (HandbookTier.Components, new[] { "heavy", "short-early", "short-late", "long", "many" }));
    }

    [Fact]
    public void TutorialsAreOrderedWithVanillasComparator()
    {
        var entries = new[]
        {
            E("t-body", "Basics of survival", body: "iron", kind: HandbookKind.Tutorial, order: 0),
            E("t-title", "Iron tools", kind: HandbookKind.Tutorial, order: 5),
            E("t-parts", "Crafting", components: "iron", kind: HandbookKind.Tutorial, order: 1),
        };
        AssertGroups(HandbookTiers.Rank(entries, "iron", HandbookSearchScope.All),
            (HandbookTier.Tutorials, new[] { "t-title", "t-parts", "t-body" }));
    }

    [Fact]
    public void CompareComponentsWeightLengthOrderKey()
    {
        HandbookHit H(string key, string title, int order = 0, float weight = 1f, int titleMatches = 0)
            => new(E(key, title, order: order, weight: weight), new HandbookMatch(titleMatches, titleMatches, 0));

        // Weight desc.
        Assert.True(HandbookTiers.CompareComponents(H("a", "aaaaaaaa", weight: 2f), H("b", "b", weight: 1f)) < 0);
        // Title length asc.
        Assert.True(HandbookTiers.CompareComponents(H("a", "aaa"), H("b", "b")) > 0);
        // Order asc, then key ordinal.
        Assert.True(HandbookTiers.CompareComponents(H("z", "x", order: 1), H("a", "x", order: 2)) < 0);
        Assert.True(HandbookTiers.CompareComponents(H("B", "x"), H("a", "x")) < 0);
        Assert.Equal(0, HandbookTiers.CompareComponents(H("a", "x"), H("a", "x")));
        // Match counts are not part of it.
        Assert.True(HandbookTiers.CompareComponents(H("a", "x", titleMatches: 0), H("b", "x", titleMatches: 9)) < 0);
        // A null title counts as length 0.
        HandbookHit nullTitle = new(new HandbookEntry { Key = "n", Title = null! }, default);
        Assert.True(HandbookTiers.CompareComponents(nullTitle, H("b", "x")) < 0);

        Assert.Throws<ArgumentNullException>(() => HandbookTiers.CompareComponents(null!, H("a", "x")));
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.CompareComponents(H("a", "x"), null!));
    }

    // ---- Rank: browse and odd texts -----------------------------------------------------------------------------------------

    [Fact]
    public void EmptyTextBrowsesTutorialsThenPagesInOrder()
    {
        List<HandbookTierGroup> groups = HandbookTiers.Rank(Mixed.Reverse(), "", HandbookSearchScope.All);
        AssertGroups(groups,
            (HandbookTier.Tutorials, new[] { "tut-body", "tut-title", "tut-parts", "tut-none" }),
            (HandbookTier.Pages, new[] { "title", "parts", "body", "none" }));
        Assert.All(groups.SelectMany(g => g.Hits), h => Assert.Equal(default, h.Match));

        // The scope does not matter for a browse.
        foreach (HandbookSearchScope scope in HandbookSearchScopes.Ordered)
        {
            Assert.Equal(Shape(groups), Shape(HandbookTiers.Rank(Mixed, "", scope)));
        }
    }

    [Fact]
    public void EmptyTextBrowseTiesByKeyAndSkipsNulls()
    {
        var entries = new HandbookEntry?[] { E("b", "x", order: 1), null, E("a", "y", order: 1), E("c", "z", order: 0) };
        AssertGroups(HandbookTiers.Rank(entries!, "", HandbookSearchScope.All), (HandbookTier.Pages, new[] { "c", "a", "b" }));
        Assert.Empty(HandbookTiers.Rank(Array.Empty<HandbookEntry>(), "", HandbookSearchScope.All));
    }

    [Fact]
    public void EmptyTextWithOnlyPagesHasOnlyThePagesGroup()
    {
        AssertGroups(HandbookTiers.Rank(new[] { E("a", "x") }, "", HandbookSearchScope.Title), (HandbookTier.Pages, new[] { "a" }));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void WhitespaceOnlyTextMatchesEveryPageLikeVanilla(string text)
    {
        // Vanilla's regex for whitespace-only text is "()": it matches everywhere, so every page matches (no browse).
        // Each page is listed once: tutorials pinned, every other page in the first group the scope looks at.
        List<HandbookTierGroup> all = HandbookTiers.Rank(Mixed, text, HandbookSearchScope.All);
        Assert.Equal(new[] { HandbookTier.Tutorials, HandbookTier.Title }, all.Select(g => g.Tier));
        Assert.Equal(4, all[0].Hits.Count);
        Assert.Equal(4, all[1].Hits.Count);
        Assert.Equal(Mixed.Length, all.SelectMany(g => g.Hits).Select(h => h.Key).Distinct().Count());

        Assert.Equal(new[] { HandbookTier.Tutorials, HandbookTier.Components },
            HandbookTiers.Rank(Mixed, text, HandbookSearchScope.Components).Select(g => g.Tier));
        Assert.Equal(new[] { HandbookTier.Tutorials, HandbookTier.Body },
            HandbookTiers.Rank(Mixed, text, HandbookSearchScope.Body).Select(g => g.Tier));
    }

    [Fact]
    public void RankSkipsNullCandidates()
    {
        var entries = new HandbookEntry?[] { null, E("a", "Iron"), null };
        AssertGroups(HandbookTiers.Rank(entries!, "iron", HandbookSearchScope.All), (HandbookTier.Title, new[] { "a" }));
    }

    [Fact]
    public void RankMatchesCaseInsensitiveSubstringsAndOrsTheWords()
    {
        var entries = new[]
        {
            E("a", "Copper ingot", order: 0),
            E("b", "Pickaxe", components: "TIN BRONZE", order: 1),
            E("c", "Chest", body: "ironwood", order: 2),
        };
        AssertGroups(HandbookTiers.Rank(entries, "COPPER bronze iron", HandbookSearchScope.All),
            (HandbookTier.Title, new[] { "a" }),
            (HandbookTier.Components, new[] { "b" }),
            (HandbookTier.Body, new[] { "c" }));
    }

    [Fact]
    public void RankNullArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.Rank(null!, "x", HandbookSearchScope.All));
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.Rank(Mixed, null!, HandbookSearchScope.All));
    }

    // ---- Browse / SplitBrowse --------------------------------------------------------------------------------------------------

    [Fact]
    public void BrowseKeepsTheGivenOrder()
    {
        var hits = new[]
        {
            Hit(E("p2", "x", order: 9)), Hit(E("t1", "x", kind: HandbookKind.Tutorial, order: 5)), Hit(E("p1", "x", order: 1)),
            Hit(E("t2", "x", kind: HandbookKind.Tutorial, order: 0)),
        };
        AssertGroups(HandbookTiers.Browse(hits),
            (HandbookTier.Tutorials, new[] { "t1", "t2" }),
            (HandbookTier.Pages, new[] { "p2", "p1" }));
        Assert.Empty(HandbookTiers.Browse(Array.Empty<HandbookHit>()));
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.Browse(null!));
    }

    [Fact]
    public void SplitBrowseKeepsOrderSkipsNullsAndDropsEmptyGroups()
    {
        var items = new[] { "p1", null, "t1", "p2", "t2", null };
        List<(HandbookTier Tier, List<string?> Items)> groups = HandbookTiers.SplitBrowse<string?>(items, s => s!.StartsWith('t'));
        Assert.Equal(2, groups.Count);
        Assert.Equal(HandbookTier.Tutorials, groups[0].Tier);
        Assert.Equal(new[] { "t1", "t2" }, groups[0].Items);
        Assert.Equal(HandbookTier.Pages, groups[1].Tier);
        Assert.Equal(new[] { "p1", "p2" }, groups[1].Items);

        var onlyPages = HandbookTiers.SplitBrowse(new[] { "a", "b" }, _ => false);
        Assert.Equal(HandbookTier.Pages, Assert.Single(onlyPages).Tier);
        var onlyTutorials = HandbookTiers.SplitBrowse(new[] { "a", "b" }, _ => true);
        Assert.Equal(HandbookTier.Tutorials, Assert.Single(onlyTutorials).Tier);
        Assert.Empty(HandbookTiers.SplitBrowse(new string?[] { null, null }, _ => true));
        Assert.Empty(HandbookTiers.SplitBrowse(Array.Empty<string>(), _ => true));
    }

    [Fact]
    public void SplitBrowseNeverCallsThePredicateForNulls()
    {
        int calls = 0;
        HandbookTiers.SplitBrowse(new[] { "a", null, "b" }, s => { calls++; Assert.NotNull(s); return false; });
        Assert.Equal(2, calls);
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.SplitBrowse<string>(null!, _ => true));
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.SplitBrowse(new[] { "a" }, null!));
    }

    // ---- Take ------------------------------------------------------------------------------------------------------------------

    private static IEnumerable<(HandbookTier Tier, IEnumerable<string> Items)> G(params (HandbookTier Tier, string[] Items)[] groups)
        => groups.Select(g => (g.Tier, (IEnumerable<string>)g.Items));

    private static string? Resolve(string code) => code.StartsWith('x') ? null : code.ToUpperInvariant();

    private static string[] Shape(List<(HandbookTier Tier, List<string> Items)> groups)
        => Format(groups.Select(g => (g.Tier, g.Items.ToArray())));

    [Fact]
    public void TakeResolvesAndDoesNotCountUnresolvedItems()
    {
        var (groups, total) = HandbookTiers.Take(G((HandbookTier.Title, new[] { "a", "x1", "b" }), (HandbookTier.Body, new[] { "x2", "c" })),
            Resolve, 0);
        Assert.Equal(3, total);
        Assert.Equal(Format(new[] { (HandbookTier.Title, new[] { "A", "B" }), (HandbookTier.Body, new[] { "C" }) }), Shape(groups));
    }

    [Fact]
    public void TakeLimitSpansTheGroupsAndTotalCountsEverything()
    {
        var input = G((HandbookTier.Tutorials, new[] { "t1", "t2" }), (HandbookTier.Title, new[] { "a", "x", "b", "c" }),
            (HandbookTier.Body, new[] { "d" }));
        var (groups, total) = HandbookTiers.Take(input, Resolve, 3);
        Assert.Equal(6, total);
        Assert.Equal(Format(new[] { (HandbookTier.Tutorials, new[] { "T1", "T2" }), (HandbookTier.Title, new[] { "A" }) }), Shape(groups));
    }

    [Fact]
    public void TakeDropsGroupsCutToNothing()
    {
        var input = G((HandbookTier.Title, new[] { "a", "b" }), (HandbookTier.Components, new[] { "c" }), (HandbookTier.Body, new[] { "d" }));
        var (groups, total) = HandbookTiers.Take(input, Resolve, 2);
        Assert.Equal(4, total);
        Assert.Equal(Format(new[] { (HandbookTier.Title, new[] { "A", "B" }) }), Shape(groups));

        // A group whose items all fail to resolve is dropped too.
        var (unresolved, unresolvedTotal) = HandbookTiers.Take(G((HandbookTier.Title, new[] { "x1", "x2" }), (HandbookTier.Body, new[] { "d" })),
            Resolve, 10);
        Assert.Equal(1, unresolvedTotal);
        Assert.Equal(Format(new[] { (HandbookTier.Body, new[] { "D" }) }), Shape(unresolved));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void TakeWithoutALimitKeepsEverything(int max)
    {
        var input = G((HandbookTier.Title, new[] { "a", "b" }), (HandbookTier.Body, new[] { "c" }));
        var (groups, total) = HandbookTiers.Take(input, Resolve, max);
        Assert.Equal(3, total);
        Assert.Equal(Format(new[] { (HandbookTier.Title, new[] { "A", "B" }), (HandbookTier.Body, new[] { "C" }) }), Shape(groups));
    }

    [Fact]
    public void TakeSkipsNullItemListsAndHandlesNoGroups()
    {
        var input = new (HandbookTier, IEnumerable<string>)[] { (HandbookTier.Title, null!), (HandbookTier.Body, new[] { "a" }) };
        var (groups, total) = HandbookTiers.Take(input, Resolve, 5);
        Assert.Equal(1, total);
        Assert.Equal(Format(new[] { (HandbookTier.Body, new[] { "A" }) }), Shape(groups));

        var (none, noneTotal) = HandbookTiers.Take(G(), Resolve, 5);
        Assert.Empty(none);
        Assert.Equal(0, noneTotal);

        Assert.Throws<ArgumentNullException>(() => HandbookTiers.Take<string, string>(null!, Resolve, 1));
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.Take<string, string>(G(), null!, 1));
    }

    [Fact]
    public void TakeOfRankedGroups()
    {
        // The session's use: ranked groups -> keys -> listable pages.
        List<HandbookTierGroup> ranked = HandbookTiers.Rank(Mixed, "iron", HandbookSearchScope.All);
        var (groups, total) = HandbookTiers.Take(ranked.Select(g => (g.Tier, g.Hits.Select(h => h.Key))),
            key => key == "tut-body" ? null : key, 4);
        Assert.Equal(5, total);
        Assert.Equal(Format(new[] { (HandbookTier.Tutorials, new[] { "tut-title", "tut-parts" }), (HandbookTier.Title, new[] { "title" }),
            (HandbookTier.Components, new[] { "parts" }) }), Shape(groups));
    }

    // ---- ShowHeaders -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void ShowHeaders()
    {
        Assert.False(HandbookTiers.ShowHeaders(Array.Empty<HandbookTier>()));
        Assert.False(HandbookTiers.ShowHeaders(new[] { HandbookTier.Pages }));
        Assert.True(HandbookTiers.ShowHeaders(new[] { HandbookTier.Tutorials }));
        Assert.True(HandbookTiers.ShowHeaders(new[] { HandbookTier.Title }));
        Assert.True(HandbookTiers.ShowHeaders(new[] { HandbookTier.Components }));
        Assert.True(HandbookTiers.ShowHeaders(new[] { HandbookTier.Body }));
        Assert.True(HandbookTiers.ShowHeaders(new[] { HandbookTier.Tutorials, HandbookTier.Pages }));
        Assert.True(HandbookTiers.ShowHeaders(new[] { HandbookTier.Title, HandbookTier.Body }));
        Assert.Throws<ArgumentNullException>(() => HandbookTiers.ShowHeaders(null!));
    }

    // ---- Scopes and tier codes -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("all", HandbookSearchScope.All)]
    [InlineData("title", HandbookSearchScope.Title)]
    [InlineData("components", HandbookSearchScope.Components)]
    [InlineData("body", HandbookSearchScope.Body)]
    [InlineData(null, HandbookSearchScope.All)]
    [InlineData("", HandbookSearchScope.All)]
    [InlineData("Title", HandbookSearchScope.All)] // ordinal
    [InlineData("BODY", HandbookSearchScope.All)]
    [InlineData(" title", HandbookSearchScope.All)]
    [InlineData("everything", HandbookSearchScope.All)]
    public void ScopeParse(string? code, HandbookSearchScope expected) => Assert.Equal(expected, HandbookSearchScopes.Parse(code));

    [Fact]
    public void ScopeCodesRoundTrip()
    {
        Assert.Equal("all", HandbookSearchScopes.All);
        Assert.Equal("title", HandbookSearchScopes.Title);
        Assert.Equal("components", HandbookSearchScopes.Components);
        Assert.Equal("body", HandbookSearchScopes.Body);
        foreach (HandbookSearchScope scope in Enum.GetValues<HandbookSearchScope>())
        {
            Assert.Equal(scope, HandbookSearchScopes.Parse(HandbookSearchScopes.Code(scope)));
            Assert.Equal("evenbetterhandbook:scope-" + HandbookSearchScopes.Code(scope), HandbookSearchScopes.LangKey(scope));
        }
        Assert.Equal("all", HandbookSearchScopes.Code((HandbookSearchScope)99));
        Assert.Equal("evenbetterhandbook:scope-title", HandbookSearchScopes.LangKey(HandbookSearchScope.Title));
        string[] codes = Enum.GetValues<HandbookSearchScope>().Select(HandbookSearchScopes.Code).ToArray();
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ScopeOrderAndValues()
    {
        Assert.Equal(new[] { HandbookSearchScope.All, HandbookSearchScope.Title, HandbookSearchScope.Components, HandbookSearchScope.Body },
            HandbookSearchScopes.Ordered);
        Assert.Equal(0, (int)HandbookSearchScope.All);
        Assert.Equal(Enum.GetValues<HandbookSearchScope>().Length, HandbookSearchScopes.Ordered.Count);
    }

    [Theory]
    [InlineData(HandbookSearchScope.All, true, true, true)]
    [InlineData(HandbookSearchScope.Title, true, false, false)]
    [InlineData(HandbookSearchScope.Components, false, true, false)]
    [InlineData(HandbookSearchScope.Body, false, false, true)]
    [InlineData((HandbookSearchScope)99, false, false, false)]
    public void ScopeSearches(HandbookSearchScope scope, bool title, bool components, bool body)
    {
        Assert.Equal(title, HandbookSearchScopes.SearchesTitle(scope));
        Assert.Equal(components, HandbookSearchScopes.SearchesComponents(scope));
        Assert.Equal(body, HandbookSearchScopes.SearchesBody(scope));
    }

    [Theory]
    [InlineData(HandbookTier.Tutorials, "tutorials")]
    [InlineData(HandbookTier.Title, "title")]
    [InlineData(HandbookTier.Components, "components")]
    [InlineData(HandbookTier.Body, "body")]
    [InlineData(HandbookTier.Pages, "pages")]
    [InlineData((HandbookTier)99, "pages")]
    public void TierCodes(HandbookTier tier, string code)
    {
        Assert.Equal(code, HandbookTierCodes.Code(tier));
        Assert.Equal("evenbetterhandbook:group-" + code, HandbookTierCodes.LangKey(tier));
    }

    [Fact]
    public void TierOrderIsTheDisplayOrder()
    {
        // Scope (contract 3) is appended, keeping the earlier values: it only ever follows Tutorials (a custom scope search), and Pages
        // only a browse, so the two never meet in one result.
        Assert.Equal(new[]
        {
            HandbookTier.Tutorials, HandbookTier.Title, HandbookTier.Components, HandbookTier.Body, HandbookTier.Pages, HandbookTier.Scope,
        }, Enum.GetValues<HandbookTier>());
        Assert.Equal(4, (int)HandbookTier.Pages);
        string[] codes = Enum.GetValues<HandbookTier>().Select(HandbookTierCodes.Code).ToArray();
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void EveryScopeAndGroupLangKeyIsTranslated()
    {
        string path = Path.Combine(RepoRoot(), "EvenBetterHandbook", "assets", "evenbetterhandbook", "lang", "en.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var keys = doc.RootElement.EnumerateObject().Select(p => "evenbetterhandbook:" + p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (HandbookSearchScope scope in Enum.GetValues<HandbookSearchScope>())
        {
            Assert.Contains(HandbookSearchScopes.LangKey(scope), keys);
        }
        foreach (HandbookTier tier in Enum.GetValues<HandbookTier>())
        {
            Assert.Contains(HandbookTierCodes.LangKey(tier), keys);
        }
    }

    private static string RepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EvenBetterHandbook.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("EvenBetterHandbook.sln not found above " + AppContext.BaseDirectory);
    }
}
