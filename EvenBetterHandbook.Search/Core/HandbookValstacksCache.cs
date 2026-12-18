using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// One handbook stack an ingredient matched (pure): <see cref="Stack"/> is a stack index (into the cache's
/// <see cref="HandbookValstacksCache.Universe"/> in a stored cache, into the build's handbook stacks at run time) and
/// <see cref="StackSize"/> the stack size vanilla gives the matched copy (the matching recipe stack's size, times the liquid portion
/// for a liquid).
/// </summary>
public readonly record struct HandbookValstackMatch(int Stack, int StackSize);

/// <summary>
/// The cached matches of one recipe ingredient (pure): the hash of the ingredient's definition as it was matched (after vanilla's
/// <c>Resolve</c>; any change makes the ingredient match again) and the stacks it matched, ascending by <see cref="HandbookValstackMatch.Stack"/>,
/// at most one match per stack.
/// </summary>
public sealed record HandbookValstacksIngredient(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches);

/// <summary>The cached matches of one recipe (pure), by recipe code, one entry per ingredient in the recipe's ingredient order.</summary>
public sealed record HandbookValstacksRecipe(string Code, IReadOnlyList<HandbookValstacksIngredient> Ingredients);

/// <summary>
/// The incremental cache of vanilla's meal recipe ingredient matching (DES-0003 step 2; ObjectCache <c>valstacksbying-&lt;code&gt;</c>,
/// built by vanilla's <c>CreateCachedMealRecipeStacks</c>): which handbook stacks each ingredient of each meal / pie recipe matched,
/// with the matched copy's stack size. Pure and immutable.
/// <para>
/// <see cref="MatchingKey"/> identifies the matching code (the foreign Harmony patches on the methods the matching calls, the ignored stack
/// attributes): a different key makes the whole cache unusable. <see cref="Universe"/> is every distinct stack fingerprint (per-stack
/// fingerprints of the handbook cache, DES-0002) that was matched against every ingredient when the cache was made; a match refers to a
/// stack by its index in it. A stack whose fingerprint is in the universe has the same match result as then (the fingerprint covers every
/// input of the matching that comes from the stack), so only stacks with a new fingerprint, or none, are matched again.
/// </para>
/// </summary>
public sealed record HandbookValstacksCache(ulong MatchingKey, IReadOnlyList<ulong> Universe, IReadOnlyList<HandbookValstacksRecipe> Recipes)
{
    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> hold the same content (key, universe in order, recipes in order with their
    /// codes, ingredient hashes and matches). Null equals only null.
    /// </summary>
    public static bool ContentEquals(HandbookValstacksCache? a, HandbookValstacksCache? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }
        if (a is null || b is null || a.MatchingKey != b.MatchingKey || a.Universe.Count != b.Universe.Count || a.Recipes.Count != b.Recipes.Count)
        {
            return false;
        }
        for (int i = 0; i < a.Universe.Count; i++)
        {
            if (a.Universe[i] != b.Universe[i])
            {
                return false;
            }
        }
        for (int r = 0; r < a.Recipes.Count; r++)
        {
            HandbookValstacksRecipe x = a.Recipes[r];
            HandbookValstacksRecipe y = b.Recipes[r];
            if (!string.Equals(x.Code, y.Code, StringComparison.Ordinal) || x.Ingredients.Count != y.Ingredients.Count)
            {
                return false;
            }
            for (int i = 0; i < x.Ingredients.Count; i++)
            {
                HandbookValstacksIngredient p = x.Ingredients[i];
                HandbookValstacksIngredient q = y.Ingredients[i];
                if (p.Hash != q.Hash || p.Matches.Count != q.Matches.Count)
                {
                    return false;
                }
                for (int m = 0; m < p.Matches.Count; m++)
                {
                    if (p.Matches[m] != q.Matches[m])
                    {
                        return false;
                    }
                }
            }
        }
        return true;
    }
}

/// <summary>
/// Compares two computations of the meal recipe ingredient matches (pure; the debug verification of the valstacks cache): per recipe
/// code, per ingredient, the matched stacks in order as comparable texts (whatever identifies a matched stack copy: e.g. its collectible
/// code, attributes and stack size; null for vanilla's "may be left out" entry).
/// </summary>
public static class HandbookValstacksVerify
{
    /// <summary>
    /// The number of ingredients whose matches differ between <paramref name="expected"/> and <paramref name="actual"/> (ordinal, in
    /// order), counting every ingredient of a recipe that only one side has, and the recipe codes with a difference (in
    /// <paramref name="expected"/>'s order, then <paramref name="actual"/>'s extra codes).
    /// </summary>
    public static (int Mismatches, List<string> Recipes) Compare(IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<string?>>> expected,
        IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<string?>>> actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        int mismatches = 0;
        var recipes = new List<string>();
        foreach (KeyValuePair<string, IReadOnlyList<IReadOnlyList<string?>>> pair in expected)
        {
            int differ = actual.TryGetValue(pair.Key, out IReadOnlyList<IReadOnlyList<string?>>? other)
                ? Differ(pair.Value, other)
                : pair.Value.Count;
            if (differ > 0 || other is null)
            {
                mismatches += differ;
                recipes.Add(pair.Key);
            }
        }
        foreach (KeyValuePair<string, IReadOnlyList<IReadOnlyList<string?>>> pair in actual)
        {
            if (!expected.ContainsKey(pair.Key))
            {
                mismatches += pair.Value.Count;
                recipes.Add(pair.Key);
            }
        }
        return (mismatches, recipes);
    }

    private static int Differ(IReadOnlyList<IReadOnlyList<string?>> a, IReadOnlyList<IReadOnlyList<string?>> b)
    {
        int differ = Math.Abs(a.Count - b.Count);
        int shared = Math.Min(a.Count, b.Count);
        for (int i = 0; i < shared; i++)
        {
            IReadOnlyList<string?> x = a[i];
            IReadOnlyList<string?> y = b[i];
            bool same = x.Count == y.Count;
            for (int k = 0; same && k < x.Count; k++)
            {
                same = string.Equals(x[k], y[k], StringComparison.Ordinal);
            }
            if (!same)
            {
                differ++;
            }
        }
        return differ;
    }
}
