using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookValstacksPlanner"/>: cache usability, pending stacks, <see cref="HandbookValstacksPlanner.TryRestore"/> (refusals,
/// mapping universe matches to current indices incl. identical stacks and removed ones), <see cref="HandbookValstacksPlanner.Merge"/>,
/// <see cref="HandbookValstacksPlanner.Build"/> (universe order, left-out matches and recipes) and the full Build / Write / Read /
/// TryRestore cycle.
/// </summary>
public sealed class HandbookValstacksPlannerTests
{
    private const ulong Key = 0xABCDUL;

    private static HandbookValstackMatch M(int stack, int size) => new(stack, size);

    private static (string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients) Recipe(string code,
        params (ulong Hash, HandbookValstackMatch[]? Matches)[] ingredients)
        => (code, Array.ConvertAll(ingredients, i => (i.Hash, (IReadOnlyList<HandbookValstackMatch>)i.Matches!)));

    /// <summary>Universe [10, 20, 40]; recipe "meal" ingredient 0 (hash 100) matched universe 0, 1, 2; ingredient 1 (hash 200) nothing.</summary>
    private static HandbookValstacksCache StoredCache() => new(Key, new ulong[] { 10, 20, 40 }, new[]
    {
        new HandbookValstacksRecipe("meal", new[]
        {
            new HandbookValstacksIngredient(100UL, new[] { M(0, 1), M(1, 2), M(2, 3) }),
            new HandbookValstacksIngredient(200UL, Array.Empty<HandbookValstackMatch>()),
        }),
        new HandbookValstacksRecipe("pie", new[] { new HandbookValstacksIngredient(300UL, new[] { M(1, 5) }) }),
    });

    // Current stacks: 0 = 10, 1 = none, 2 = 20, 3 = 10 (identical to 0), 4 = 30 (new); 40 is gone.
    private static readonly ulong?[] Current = { 10, null, 20, 10, 30 };

    // ---- Usability and pending stacks ----

    [Fact]
    public void NoCacheIsNotUsableAndEveryStackIsPending()
    {
        var planner = new HandbookValstacksPlanner(null, Key, Current);
        Assert.False(planner.CacheUsable);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, planner.PendingStacks);
        Assert.False(planner.TryRestore("meal", 0, 100UL, out List<HandbookValstackMatch> known));
        Assert.Empty(known);
    }

    [Fact]
    public void OtherMatchingKeyIsNotUsableAndEveryStackIsPending()
    {
        var planner = new HandbookValstacksPlanner(StoredCache(), Key + 1, Current);
        Assert.False(planner.CacheUsable);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, planner.PendingStacks);
        Assert.False(planner.TryRestore("meal", 0, 100UL, out _));
    }

    [Fact]
    public void NoStacksMeansNothingPending()
    {
        Assert.Empty(new HandbookValstacksPlanner(null, Key, Array.Empty<ulong?>()).PendingStacks);
        Assert.Empty(new HandbookValstacksPlanner(StoredCache(), Key, Array.Empty<ulong?>()).PendingStacks);
    }

    [Fact]
    public void PendingAreStacksWithoutFingerprintOrWithANewOne()
    {
        var planner = new HandbookValstacksPlanner(StoredCache(), Key, Current);
        Assert.True(planner.CacheUsable);
        Assert.Equal(new[] { 1, 4 }, planner.PendingStacks);
    }

    [Fact]
    public void AllKnownStacksLeaveNothingPending()
        => Assert.Empty(new HandbookValstacksPlanner(StoredCache(), Key, new ulong?[] { 40, 10, 20, 10 }).PendingStacks);

    [Fact]
    public void ConstructorRejectsNullFingerprints()
        => Assert.Throws<ArgumentNullException>(() => new HandbookValstacksPlanner(StoredCache(), Key, null!));

    // ---- TryRestore ----

    [Theory]
    [InlineData("soup", 0, 100UL)] // unknown code
    [InlineData("MEAL", 0, 100UL)] // ordinal
    [InlineData("meal", -1, 100UL)]
    [InlineData("meal", 2, 100UL)] // index out of range
    [InlineData("meal", 0, 101UL)] // hash mismatch
    [InlineData("meal", 1, 100UL)] // hash of another ingredient
    [InlineData(null, 0, 100UL)]
    public void TryRestoreRefuses(string? code, int index, ulong hash)
    {
        var planner = new HandbookValstacksPlanner(StoredCache(), Key, Current);
        Assert.False(planner.TryRestore(code!, index, hash, out List<HandbookValstackMatch> known));
        Assert.NotNull(known);
        Assert.Empty(known);
    }

    [Fact]
    public void TryRestoreMapsToCurrentIndicesAscending()
    {
        var planner = new HandbookValstacksPlanner(StoredCache(), Key, Current);
        Assert.True(planner.TryRestore("meal", 0, 100UL, out List<HandbookValstackMatch> known));
        // Universe 0 (10) -> stacks 0 and 3, universe 1 (20) -> stack 2, universe 2 (40) gone.
        Assert.Equal(new[] { M(0, 1), M(2, 2), M(3, 1) }, known);
    }

    [Fact]
    public void TryRestoreOfAnIngredientThatMatchedNothing()
    {
        var planner = new HandbookValstacksPlanner(StoredCache(), Key, Current);
        Assert.True(planner.TryRestore("meal", 1, 200UL, out List<HandbookValstackMatch> known));
        Assert.Empty(known);
    }

    [Fact]
    public void TryRestoreFollowsReorderedStacks()
    {
        // Same fingerprints in another order, 40 back, 10 three times.
        var planner = new HandbookValstacksPlanner(StoredCache(), Key, new ulong?[] { 20, 10, 40, null, 10, 10 });
        Assert.Equal(new[] { 3 }, planner.PendingStacks);
        Assert.True(planner.TryRestore("meal", 0, 100UL, out List<HandbookValstackMatch> meal));
        Assert.Equal(new[] { M(0, 2), M(1, 1), M(2, 3), M(4, 1), M(5, 1) }, meal);
        Assert.True(planner.TryRestore("pie", 0, 300UL, out List<HandbookValstackMatch> pie));
        Assert.Equal(new[] { M(0, 5) }, pie);
    }

    [Fact]
    public void TryRestoreWhenEveryMatchedStackIsGone()
    {
        var planner = new HandbookValstacksPlanner(StoredCache(), Key, new ulong?[] { 40, 99 });
        Assert.True(planner.TryRestore("pie", 0, 300UL, out List<HandbookValstackMatch> known));
        Assert.Empty(known);
    }

    [Fact]
    public void TryRestoreReturnsAFreshListEachTime()
    {
        var planner = new HandbookValstacksPlanner(StoredCache(), Key, Current);
        planner.TryRestore("meal", 0, 100UL, out List<HandbookValstackMatch> first);
        first.Clear();
        Assert.True(planner.TryRestore("meal", 0, 100UL, out List<HandbookValstackMatch> second));
        Assert.Equal(3, second.Count);
    }

    // ---- Merge ----

    [Fact]
    public void MergeIsAscending()
        => Assert.Equal(new[] { M(0, 1), M(1, 5), M(3, 1), M(4, 5), M(9, 2) },
            HandbookValstacksPlanner.Merge(new[] { M(0, 1), M(3, 1), M(9, 2) }, new[] { M(1, 5), M(4, 5) }));

    [Fact]
    public void MergeWithAnEmptySide()
    {
        Assert.Equal(new[] { M(2, 1) }, HandbookValstacksPlanner.Merge(new[] { M(2, 1) }, Array.Empty<HandbookValstackMatch>()));
        Assert.Equal(new[] { M(2, 1) }, HandbookValstacksPlanner.Merge(Array.Empty<HandbookValstackMatch>(), new[] { M(2, 1) }));
        Assert.Empty(HandbookValstacksPlanner.Merge(Array.Empty<HandbookValstackMatch>(), Array.Empty<HandbookValstackMatch>()));
    }

    [Fact]
    public void MergeOfOneSideEntirelyBeforeTheOther()
        => Assert.Equal(new[] { M(0, 1), M(1, 1), M(5, 2), M(6, 2) },
            HandbookValstacksPlanner.Merge(new[] { M(5, 2), M(6, 2) }, new[] { M(0, 1), M(1, 1) }));

    [Fact]
    public void MergeRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookValstacksPlanner.Merge(null!, Array.Empty<HandbookValstackMatch>()));
        Assert.Throws<ArgumentNullException>(() => HandbookValstacksPlanner.Merge(Array.Empty<HandbookValstackMatch>(), null!));
    }

    // ---- Build ----

    [Fact]
    public void BuildUniverseIsDistinctInFirstOccurrenceOrder()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 30, null, 10, 30, 20, 10, null });
        HandbookValstacksCache cache = planner.Build(Key + 5, Array.Empty<(string, IReadOnlyList<(ulong, IReadOnlyList<HandbookValstackMatch>)>)>());
        Assert.Equal(Key + 5, cache.MatchingKey);
        Assert.Equal(new ulong[] { 30, 10, 20 }, cache.Universe);
        Assert.Empty(cache.Recipes);
    }

    [Fact]
    public void BuildMapsMatchesToTheUniverseAndLeavesOutStacksWithoutFingerprint()
    {
        // Stacks: 0 = 30, 1 = none, 2 = 10, 3 = 30, 4 = 20.
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 30, null, 10, 30, 20 });
        HandbookValstacksCache cache = planner.Build(Key, new[]
        {
            Recipe("a", (1UL, new[] { M(0, 1), M(1, 9), M(2, 4), M(3, 1) }), (2UL, Array.Empty<HandbookValstackMatch>())),
            Recipe("b", (3UL, new[] { M(4, 7) })),
        });
        Assert.Equal(2, cache.Recipes.Count);
        Assert.Equal("a", cache.Recipes[0].Code);
        Assert.Equal(1UL, cache.Recipes[0].Ingredients[0].Hash);
        Assert.Equal(new[] { M(0, 1), M(1, 4) }, cache.Recipes[0].Ingredients[0].Matches);
        Assert.Equal(2UL, cache.Recipes[0].Ingredients[1].Hash);
        Assert.Empty(cache.Recipes[0].Ingredients[1].Matches);
        Assert.Equal("b", cache.Recipes[1].Code);
        Assert.Equal(new[] { M(2, 7) }, cache.Recipes[1].Ingredients[0].Matches);
    }

    [Fact]
    public void BuildMatchesComeOutAscendingByUniverseIndex()
    {
        // Universe [30, 10, 20]; stack 4 (20) and stack 2 (10) given out of universe order.
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 30, null, 10, 30, 20 });
        HandbookValstacksCache cache = planner.Build(Key, new[] { Recipe("a", (1UL, new[] { M(4, 1), M(2, 2) })) });
        Assert.Equal(new[] { M(1, 2), M(2, 1) }, cache.Recipes[0].Ingredients[0].Matches);
    }

    [Fact]
    public void BuildSkipsDuplicateAndEmptyCodesAndNullIngredients()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 1, 2 });
        HandbookValstacksCache cache = planner.Build(Key, new[]
        {
            Recipe("a", (1UL, new[] { M(0, 1) })),
            Recipe("a", (9UL, new[] { M(1, 1) })),
            Recipe("", (1UL, new[] { M(0, 1) })),
            Recipe(null!, (1UL, new[] { M(0, 1) })),
            ("n", null!),
            Recipe("b", (2UL, new[] { M(1, 3) })),
        });
        Assert.Equal(new[] { "a", "b" }, cache.Recipes.Select(r => r.Code));
        Assert.Equal(1UL, cache.Recipes[0].Ingredients[0].Hash);
    }

    [Fact]
    public void BuildIgnoresNullMatchesAndStackIndicesOutOfRange()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 1, 2 });
        HandbookValstacksCache cache = planner.Build(Key, new[] { Recipe("a", (1UL, null), (2UL, new[] { M(-1, 1), M(1, 4), M(2, 1) })) });
        Assert.Empty(cache.Recipes[0].Ingredients[0].Matches);
        Assert.Equal(new[] { M(1, 4) }, cache.Recipes[0].Ingredients[1].Matches);
    }

    [Fact]
    public void BuildLeavesOutARecipeWhenIdenticalStacksGotDifferentSizes()
    {
        // Stacks 0 and 2 share fingerprint 5.
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 5, 6, 5 });
        HandbookValstacksCache cache = planner.Build(Key, new[]
        {
            Recipe("bad", (1UL, new[] { M(1, 1) }), (2UL, new[] { M(0, 1), M(2, 2) })),
            Recipe("good", (1UL, new[] { M(0, 3), M(2, 3) })),
        });
        Assert.Single(cache.Recipes);
        Assert.Equal("good", cache.Recipes[0].Code);
        Assert.Equal(new[] { M(0, 3) }, cache.Recipes[0].Ingredients[0].Matches);
    }

    [Fact]
    public void BuildLeavesOutARecipeWhenOnlySomeIdenticalStacksMatched()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 5, 6, 5 });
        HandbookValstacksCache cache = planner.Build(Key, new[]
        {
            Recipe("first", (1UL, new[] { M(0, 1) })),
            Recipe("last", (1UL, new[] { M(1, 1), M(2, 1) })),
            Recipe("ok", (1UL, new[] { M(1, 1) })),
        });
        Assert.Single(cache.Recipes);
        Assert.Equal("ok", cache.Recipes[0].Code);
    }

    [Fact]
    public void BuildIgnoresTheStoredCache()
    {
        var planner = new HandbookValstacksPlanner(StoredCache(), Key, new ulong?[] { 7 });
        HandbookValstacksCache cache = planner.Build(Key, new[] { Recipe("x", (1UL, new[] { M(0, 1) })) });
        Assert.Equal(new ulong[] { 7 }, cache.Universe);
        Assert.Single(cache.Recipes);
    }

    [Fact]
    public void BuildRejectsNullResults()
        => Assert.Throws<ArgumentNullException>(() => new HandbookValstacksPlanner(null, Key, Current).Build(Key, null!));

    // ---- Full cycle ----

    [Fact]
    public void BuildWriteReadTryRestoreReturnsTheOriginalMatches()
    {
        ulong?[] stacks = { 10, null, 20, 10, 30, null, 40 };
        var original = new Dictionary<(string, int), HandbookValstackMatch[]>
        {
            [("meal", 0)] = new[] { M(0, 1), M(1, 2), M(3, 1), M(6, 4) },
            [("meal", 1)] = Array.Empty<HandbookValstackMatch>(),
            [("pie", 0)] = new[] { M(2, 8), M(4, 1), M(5, 3) },
        };
        var first = new HandbookValstacksPlanner(null, Key, stacks);
        HandbookValstacksCache built = first.Build(Key, new[]
        {
            Recipe("meal", (100UL, original[("meal", 0)]), (200UL, original[("meal", 1)])),
            Recipe("pie", (300UL, original[("pie", 0)])),
        });

        const ulong ctx = 42UL;
        using var ms = new MemoryStream();
        HandbookValstacksFormat.Write(ms, ctx, built);
        HandbookValstacksReadResult read = HandbookValstacksFormat.Read(new MemoryStream(ms.ToArray()), ctx);
        Assert.True(read.Success, read.Error);
        Assert.True(HandbookValstacksCache.ContentEquals(built, read.Cache));

        var next = new HandbookValstacksPlanner(read.Cache, Key, stacks);
        Assert.True(next.CacheUsable);
        Assert.Equal(new[] { 1, 5 }, next.PendingStacks);
        foreach (((string code, int index), HandbookValstackMatch[] matches) in original)
        {
            ulong hash = code == "pie" ? 300UL : index == 0 ? 100UL : 200UL;
            Assert.True(next.TryRestore(code, index, hash, out List<HandbookValstackMatch> known));
            // The pending stacks are matched again by the caller: only those come from "computed".
            var computed = Array.FindAll(matches, m => stacks[m.Stack] is null);
            Assert.Equal(matches, HandbookValstacksPlanner.Merge(known, computed));
        }
    }

    // ---- Build: only writable recipes ----

    private static (ulong Hash, HandbookValstackMatch[]? Matches)[] Ingredients(int count)
        => Enumerable.Range(0, count).Select(i => ((ulong)i, (HandbookValstackMatch[]?)new[] { M(0, 1) })).ToArray();

    private static byte[] WriteBytes(HandbookValstacksCache cache)
    {
        using var ms = new MemoryStream();
        HandbookValstacksFormat.Write(ms, 1UL, cache);
        return ms.ToArray();
    }

    [Fact]
    public void BuildLeavesOutARecipeWithTooManyIngredients()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 1 });
        HandbookValstacksCache cache = planner.Build(Key, new[]
        {
            Recipe("before", (1UL, new[] { M(0, 1) })),
            Recipe("huge", Ingredients(HandbookValstacksFormat.MaxIngredients + 1)),
            Recipe("after", (2UL, new[] { M(0, 2) })),
        });
        Assert.Equal(new[] { "before", "after" }, cache.Recipes.Select(r => r.Code));
        Assert.True(HandbookValstacksFormat.Read(new MemoryStream(WriteBytes(cache)), 1UL).Success);
    }

    [Fact]
    public void BuildKeepsARecipeWithExactlyMaxIngredients()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 1 });
        HandbookValstacksCache cache = planner.Build(Key, new[] { Recipe("full", Ingredients(HandbookValstacksFormat.MaxIngredients)) });
        Assert.Single(cache.Recipes);
        Assert.Equal(HandbookValstacksFormat.MaxIngredients, cache.Recipes[0].Ingredients.Count);
        HandbookValstacksReadResult read = HandbookValstacksFormat.Read(new MemoryStream(WriteBytes(cache)), 1UL);
        Assert.True(read.Success, read.Error);
        Assert.True(HandbookValstacksCache.ContentEquals(cache, read.Cache));
    }

    [Fact]
    public void BuildLeavesOutLoneSurrogateCodes()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 1 });
        HandbookValstacksCache cache = planner.Build(Key, new[]
        {
            Recipe("a\uD800", (1UL, new[] { M(0, 1) })),
            Recipe("\uDC00b", (1UL, new[] { M(0, 1) })),
            Recipe("ok", (1UL, new[] { M(0, 1) })),
        });
        Assert.Equal(new[] { "ok" }, cache.Recipes.Select(r => r.Code));
        Assert.True(HandbookValstacksFormat.Read(new MemoryStream(WriteBytes(cache)), 1UL).Success);
    }

    [Fact]
    public void BuildKeepsAValidSurrogatePairCodeAndItRoundTrips()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 1 });
        HandbookValstacksCache cache = planner.Build(Key, new[] { Recipe("a😀", (1UL, new[] { M(0, 3) })) });
        Assert.Equal(new[] { "a😀" }, cache.Recipes.Select(r => r.Code));
        HandbookValstacksReadResult read = HandbookValstacksFormat.Read(new MemoryStream(WriteBytes(cache)), 1UL);
        Assert.True(read.Success, read.Error);
        Assert.Equal("a😀", read.Cache!.Recipes[0].Code);
        Assert.True(HandbookValstacksCache.ContentEquals(cache, read.Cache));
    }

    [Fact]
    public void BuildOversizedRecipeStillClaimsItsCode()
    {
        var planner = new HandbookValstacksPlanner(null, Key, new ulong?[] { 1 });
        HandbookValstacksCache cache = planner.Build(Key, new[]
        {
            Recipe("dup", Ingredients(HandbookValstacksFormat.MaxIngredients + 1)),
            Recipe("dup", (1UL, new[] { M(0, 1) })),
        });
        Assert.Empty(cache.Recipes);
    }
}
