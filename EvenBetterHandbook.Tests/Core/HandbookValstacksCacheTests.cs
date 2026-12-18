using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookValstacksCache.ContentEquals"/> (every field, nulls, separate list instances) and
/// <see cref="HandbookValstacksVerify.Compare"/> (mismatch counts, recipe order, ordinal comparison incl. null entries).
/// </summary>
public sealed class HandbookValstacksCacheTests
{
    private static HandbookValstacksCache Make(ulong key = 1, ulong[]? universe = null, string code = "meal", ulong hash = 7,
        HandbookValstackMatch[]? matches = null, int ingredients = 2, int recipes = 2)
    {
        var list = new List<HandbookValstacksRecipe>();
        for (int r = 0; r < recipes; r++)
        {
            var items = new HandbookValstacksIngredient[ingredients];
            for (int i = 0; i < ingredients; i++)
            {
                items[i] = new HandbookValstacksIngredient(r == 0 && i == 0 ? hash : 99,
                    r == 0 && i == 0 ? matches ?? new HandbookValstackMatch[] { new(0, 1), new(2, 4) } : new HandbookValstackMatch[] { new(1, 1) });
            }
            list.Add(new HandbookValstacksRecipe(r == 0 ? code : "pie" + r, items));
        }
        return new HandbookValstacksCache(key, universe ?? new ulong[] { 10, 20, 30 }, list);
    }

    // ---- ContentEquals ----

    [Fact]
    public void SeparateInstancesWithTheSameContentAreEqual()
    {
        HandbookValstacksCache a = Make();
        HandbookValstacksCache b = Make();
        Assert.NotSame(a.Universe, b.Universe);
        Assert.True(HandbookValstacksCache.ContentEquals(a, b));
        Assert.True(HandbookValstacksCache.ContentEquals(b, a));
        Assert.True(HandbookValstacksCache.ContentEquals(a, a));
    }

    [Fact]
    public void EmptyCachesAreEqual()
        => Assert.True(HandbookValstacksCache.ContentEquals(
            new HandbookValstacksCache(0, Array.Empty<ulong>(), Array.Empty<HandbookValstacksRecipe>()),
            new HandbookValstacksCache(0, new List<ulong>(), new List<HandbookValstacksRecipe>())));

    [Fact]
    public void NullEqualsOnlyNull()
    {
        Assert.True(HandbookValstacksCache.ContentEquals(null, null));
        Assert.False(HandbookValstacksCache.ContentEquals(Make(), null));
        Assert.False(HandbookValstacksCache.ContentEquals(null, Make()));
    }

    public static TheoryData<string> Differences => new()
    {
        "key", "universe value", "universe order", "universe count", "recipe count", "code", "code case", "ingredient count", "hash",
        "match count", "match stack", "match size",
    };

    [Theory]
    [MemberData(nameof(Differences))]
    public void EveryFieldDifferenceIsSeen(string field)
    {
        HandbookValstacksCache other = field switch
        {
            "key" => Make(key: 2),
            "universe value" => Make(universe: new ulong[] { 10, 20, 31 }),
            "universe order" => Make(universe: new ulong[] { 20, 10, 30 }),
            "universe count" => Make(universe: new ulong[] { 10, 20, 30, 40 }),
            "recipe count" => Make(recipes: 3),
            "code" => Make(code: "meal2"),
            "code case" => Make(code: "Meal"),
            "ingredient count" => Make(ingredients: 3),
            "hash" => Make(hash: 8),
            "match count" => Make(matches: new HandbookValstackMatch[] { new(0, 1) }),
            "match stack" => Make(matches: new HandbookValstackMatch[] { new(0, 1), new(1, 4) }),
            "match size" => Make(matches: new HandbookValstackMatch[] { new(0, 1), new(2, 5) }),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        Assert.False(HandbookValstacksCache.ContentEquals(Make(), other), field);
        Assert.False(HandbookValstacksCache.ContentEquals(other, Make()), field);
    }

    // ---- HandbookValstacksVerify.Compare ----

    private static Dictionary<string, IReadOnlyList<IReadOnlyList<string?>>> Matches(params (string Code, string?[][] Ingredients)[] recipes)
    {
        var map = new Dictionary<string, IReadOnlyList<IReadOnlyList<string?>>>(StringComparer.Ordinal);
        foreach ((string code, string?[][] ingredients) in recipes)
        {
            map[code] = ingredients;
        }
        return map;
    }

    [Fact]
    public void CompareOfEqualMatches()
    {
        var a = Matches(("meal", new[] { new[] { "a", null, "b" }, Array.Empty<string?>() }), ("pie", new[] { new string?[] { "x" } }));
        var b = Matches(("meal", new[] { new[] { "a", null, "b" }, Array.Empty<string?>() }), ("pie", new[] { new string?[] { "x" } }));
        (int mismatches, List<string> recipes) = HandbookValstacksVerify.Compare(a, b);
        Assert.Equal(0, mismatches);
        Assert.Empty(recipes);
    }

    [Fact]
    public void CompareOfEmptySides()
    {
        (int mismatches, List<string> recipes) = HandbookValstacksVerify.Compare(Matches(), Matches());
        Assert.Equal(0, mismatches);
        Assert.Empty(recipes);
    }

    [Fact]
    public void CompareCountsADifferingIngredient()
    {
        var a = Matches(("meal", new[] { new string?[] { "a" }, new string?[] { "b", "c" }, new string?[] { "d" } }));
        var b = Matches(("meal", new[] { new string?[] { "a" }, new string?[] { "c", "b" }, new string?[] { "e" } }));
        (int mismatches, List<string> recipes) = HandbookValstacksVerify.Compare(a, b);
        Assert.Equal(2, mismatches);
        Assert.Equal(new[] { "meal" }, recipes);
    }

    [Fact]
    public void CompareCountsAnIngredientWithMoreOrFewerMatches()
    {
        var a = Matches(("meal", new[] { new string?[] { "a", "b" } }));
        var b = Matches(("meal", new[] { new string?[] { "a" } }));
        Assert.Equal(1, HandbookValstacksVerify.Compare(a, b).Mismatches);
        Assert.Equal(1, HandbookValstacksVerify.Compare(b, a).Mismatches);
    }

    [Fact]
    public void CompareCountsADifferingIngredientCount()
    {
        var a = Matches(("meal", new[] { new string?[] { "a" }, new string?[] { "b" }, new string?[] { "c" } }));
        var b = Matches(("meal", new[] { new string?[] { "a" } }));
        foreach ((int mismatches, List<string> recipes) in new[] { HandbookValstacksVerify.Compare(a, b), HandbookValstacksVerify.Compare(b, a) })
        {
            Assert.Equal(2, mismatches);
            Assert.Equal(new[] { "meal" }, recipes);
        }
        // A missing ingredient plus a differing shared one.
        var c = Matches(("meal", new[] { new string?[] { "z" } }));
        Assert.Equal(3, HandbookValstacksVerify.Compare(a, c).Mismatches);
    }

    [Fact]
    public void CompareCountsARecipeOnOneSideOnly()
    {
        var expected = Matches(("meal", new[] { new string?[] { "a" }, new string?[] { "b" } }), ("same", new[] { new string?[] { "s" } }),
            ("empty", Array.Empty<string?[]>()));
        var actual = Matches(("same", new[] { new string?[] { "s" } }), ("extra", new[] { new string?[] { "x" } }),
            ("extraEmpty", Array.Empty<string?[]>()));
        (int mismatches, List<string> recipes) = HandbookValstacksVerify.Compare(expected, actual);
        Assert.Equal(3, mismatches); // meal 2, empty 0, extra 1, extraEmpty 0
        Assert.Equal(new[] { "meal", "empty", "extra", "extraEmpty" }, recipes);
    }

    [Fact]
    public void CompareListsRecipesInExpectedOrderThenActualExtras()
    {
        var expected = Matches(("b", new[] { new string?[] { "1" } }), ("a", new[] { new string?[] { "1" } }));
        var actual = Matches(("z", new[] { new string?[] { "1" } }), ("a", new[] { new string?[] { "2" } }), ("b", new[] { new string?[] { "2" } }));
        Assert.Equal(new[] { "b", "a", "z" }, HandbookValstacksVerify.Compare(expected, actual).Recipes);
    }

    [Theory]
    [InlineData("a", "A")]
    [InlineData("a", null)]
    [InlineData(null, "a")]
    [InlineData(null, "")]
    [InlineData("é", "é")]
    [InlineData("a", "a ")]
    public void CompareIsOrdinalAndNullIsDistinct(string? x, string? y)
    {
        var a = Matches(("meal", new[] { new[] { x } }));
        var b = Matches(("meal", new[] { new[] { y } }));
        Assert.Equal(1, HandbookValstacksVerify.Compare(a, b).Mismatches);
    }

    [Fact]
    public void CompareOfNullEntriesOnBothSidesIsEqual()
    {
        var a = Matches(("meal", new[] { new string?[] { null, "a", null } }));
        var b = Matches(("meal", new[] { new string?[] { null, "a", null } }));
        Assert.Equal(0, HandbookValstacksVerify.Compare(a, b).Mismatches);
    }

    [Fact]
    public void CompareRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookValstacksVerify.Compare(null!, Matches()));
        Assert.Throws<ArgumentNullException>(() => HandbookValstacksVerify.Compare(Matches(), null!));
    }
}
