using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookResume"/>: what of an unfinished build still holds, and that ingredient matching interrupted after any recipe, as often as
/// one likes, ends with the cache an uninterrupted one makes.
/// </summary>
public sealed class HandbookResumeTests
{
    private const ulong Key = 7;
    private static readonly DateTime Now = new(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);

    private static HandbookShardEntry Entry(string code, ulong? fingerprint, string text = "text", bool inactive = false)
        => new(new HandbookEntry { Key = code, Title = code, Body = text, IsItemPage = true, Domain = "game" }, fingerprint, inactive, Now);

    private static HandbookCurrentPage Page(string code, ulong? fingerprint, string owner = "game") => new(code, owner, fingerprint);

    // ---------- pages and names ----------

    [Fact]
    public void OnlyPagesWithTheFingerprintOfNowAreTaken()
    {
        HandbookResumed resumed = HandbookResume.Select([], [Entry("same", 1), Entry("changed", 2), Entry("gone", 3), Entry("unknown", null), Entry("unread", 5), Entry("inactive", 6, inactive: true)], [],
            [Page("same", 1), Page("changed", 20), Page("unknown", 4), Page("unread", null), Page("inactive", 6)]);
        Assert.Equal(["same"], resumed.Pages);
        Assert.Equal("same", Assert.Single(Assert.Single(resumed.Shards).Entries).PageCode);
    }

    [Fact]
    public void WhatTheFinishedCacheHasIsNotTakenTwiceButANewerPageBeatsAStaleOne()
    {
        var cache = new HandbookShard("game", [Entry("kept", 1, "cache"), Entry("stale", 2, "cache")]);
        HandbookCurrentPage[] pages = [Page("kept", 1), Page("stale", 20)];
        HandbookResumed resumed = HandbookResume.Select([cache], [Entry("kept", 1, "saved"), Entry("stale", 20, "saved")], [], pages);
        Assert.Equal(["stale"], resumed.Pages);
        HandbookReusePlan plan = HandbookReusePlanner.Plan(new[] { cache }.Concat(resumed.Shards), ["game"], pages, Now);
        Assert.Equal(2, plan.ReuseCount);
        Assert.True(plan.TryGetDecision("kept", out HandbookPageDecision kept) && plan.TryGetDecision("stale", out HandbookPageDecision stale) && stale.Cached!.Entry.Body == "saved"
            && kept.Cached!.Entry.Body == "cache");
    }

    [Fact]
    public void PagesGoToTheOwnerTheyHaveNowAndNamesOnlyStandInForPagesToBuild()
    {
        HandbookResumed resumed = HandbookResume.Select([], [Entry("a", 1), Entry("b", 2)], [Entry("a", 1), Entry("c", 3), Entry("d", 4)],
            [Page("a", 1, "one"), Page("b", 2, "two"), Page("c", 3), Page("d", 40)]);
        Assert.Equal(["one", "two"], resumed.Shards.Select(s => s.Owner));
        Assert.Equal(["c"], resumed.Names.Keys);
        // A name is no page: the plan still builds it.
        HandbookReusePlan plan = HandbookReusePlanner.Plan(resumed.Shards, [], [Page("a", 1, "one"), Page("b", 2, "two"), Page("c", 3)], Now);
        Assert.Equal(2, plan.ReuseCount);
        Assert.Equal(1, plan.RebuildCount);
    }

    // ---------- ingredient matches ----------

    private static readonly ulong?[] Stacks = Enumerable.Range(0, 60).Select(i => i % 13 == 5 ? null : (ulong?)(1000 + (i % 29 == 3 ? 0 : i))).ToArray();

    private static readonly string[] Recipes = Enumerable.Range(0, 9).Select(i => "recipe-" + i).ToArray();

    /// <summary>A stand-in for the game's matching: depends on the ingredient and on what the fingerprint stands for only.</summary>
    private static List<HandbookValstackMatch> Matched(int recipe, int ingredient, IEnumerable<int> stacks, ulong?[] prints)
        => stacks.Where(s => ((prints[s] ?? (ulong)s) * 31 + (ulong)(recipe * 7 + ingredient)) % 4 == 0).Select(s => new HandbookValstackMatch(s, 1 + ingredient)).ToList();

    /// <summary>
    /// One build's matching as <c>HandbookRecipeStage</c> does it, ended after <paramref name="recipes"/> recipes. Returns the matches per
    /// recipe, how many ingredients were matched against every stack, and the cache of what was done.
    /// </summary>
    private static (List<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)> Results, int Full, HandbookValstacksCache Cache) Build(
        HandbookValstacksCache? finished, HandbookValstacksCache? unfinished, int recipes, ulong?[] prints)
    {
        var planner = new HandbookValstacksPlanner(finished, Key, prints);
        var resumed = new HandbookValstacksPlanner(unfinished, Key, prints);
        var results = new List<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)>();
        int full = 0;
        for (int r = 0; r < recipes; r++)
        {
            var ingredients = new List<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)>();
            for (int i = 0; i < 3; i++)
            {
                ulong hash = (ulong)(r * 10 + i);
                HandbookValstacksPlanner source = resumed;
                if (!source.TryRestore(Recipes[r], i, hash, out List<HandbookValstackMatch> known) && !(source = planner).TryRestore(Recipes[r], i, hash, out known))
                {
                    full++;
                    ingredients.Add((hash, Matched(r, i, Enumerable.Range(0, prints.Length), prints)));
                    continue;
                }
                ingredients.Add((hash, HandbookValstacksPlanner.Merge(known, Matched(r, i, source.PendingStacks, prints))));
            }
            results.Add((Recipes[r], ingredients));
        }
        return (results, full, planner.Build(Key, results));
    }

    private static void Same(IReadOnlyList<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)> expected,
        IReadOnlyList<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)> actual)
        => Assert.Equal(expected.SelectMany(r => r.Ingredients.SelectMany(i => i.Matches.Select(m => (r.Code, i.Hash, m)))),
            actual.SelectMany(r => r.Ingredients.SelectMany(i => i.Matches.Select(m => (r.Code, i.Hash, m)))));

    [Fact]
    public void InterruptedAfterAnyRecipeItEndsLikeAnUninterruptedOne()
    {
        var whole = Build(null, null, Recipes.Length, Stacks);
        Assert.Equal(Recipes.Length * 3, whole.Full);
        for (int first = 0; first <= Recipes.Length; first++)
        {
            for (int second = 0; second <= Recipes.Length; second++)
            {
                HandbookValstacksCache saved = Build(null, null, first, Stacks).Cache;
                // The second one may end before it came to where the first was: nothing is lost.
                saved = HandbookResume.Merge(Build(null, saved, second, Stacks).Cache, saved);
                Assert.Equal(Math.Max(first, second), saved.Recipes.Count);
                var resumed = Build(null, saved, Recipes.Length, Stacks);
                Same(whole.Results, resumed.Results);
                Assert.Equal((Recipes.Length - Math.Max(first, second)) * 3, resumed.Full);
                Assert.True(HandbookValstacksCache.ContentEquals(whole.Cache, resumed.Cache));
            }
        }
    }

    [Fact]
    public void ItEndsTheSameWhenStacksChangedBetweenTheInterruptions()
    {
        var changed = (ulong?[])Stacks.Clone();
        changed[8] = 5000;
        changed[20] = null;
        changed[40] = 5001;
        var whole = Build(null, null, Recipes.Length, changed);
        HandbookValstacksCache finished = Build(null, null, Recipes.Length, Stacks).Cache;
        HandbookValstacksCache saved = Build(null, null, 6, Stacks).Cache;
        saved = HandbookResume.Merge(Build(null, saved, 2, changed).Cache, saved);
        Assert.Equal(6, saved.Recipes.Count);
        var resumed = Build(null, saved, Recipes.Length, changed);
        Same(whole.Results, resumed.Results);
        Assert.True(HandbookValstacksCache.ContentEquals(whole.Cache, resumed.Cache));
        // With the finished cache of an earlier build besides, nothing at all is matched against every stack.
        var both = Build(finished, saved, Recipes.Length, changed);
        Same(whole.Results, both.Results);
        Assert.Equal(0, both.Full);
    }

    [Fact]
    public void MatchesOfOtherCodeOrOfOtherStacksAreNotMixedIn()
    {
        HandbookValstacksCache newer = Build(null, null, 2, Stacks).Cache;
        HandbookValstacksCache older = Build(null, null, 6, Stacks).Cache;
        Assert.Same(newer, HandbookResume.Merge(newer, null));
        Assert.Same(newer, HandbookResume.Merge(newer, older with { MatchingKey = Key + 1 }));
        ulong?[] others = Stacks.Select((s, i) => i % 2 == 0 ? s : s + 100_000).ToArray();
        Assert.Same(newer, HandbookResume.Merge(newer, Build(null, null, 6, others).Cache));
        // A recipe both have is the newer one's.
        HandbookValstacksCache fewer = older with { Recipes = [older.Recipes[0] with { Ingredients = [] }] };
        Assert.Equal(3, HandbookResume.Merge(newer, fewer).Recipes[0].Ingredients.Count);
    }
}
