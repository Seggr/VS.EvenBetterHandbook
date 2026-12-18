using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The incremental plan of the meal recipe ingredient matching (pure; DES-0003 step 2) over one build's handbook stacks: which stored
/// matches (<see cref="HandbookValstacksCache"/>) still hold, which stacks must be matched again, and the cache to store afterwards.
/// <para>
/// A stack's match result is known when its fingerprint is in the stored universe (same fingerprint, same match result: the fingerprint
/// covers every input of the matching that comes from the stack); a stack without a fingerprint or with a new one is pending: matched
/// against every ingredient (<see cref="PendingStacks"/>). Stacks that are gone simply drop out (nothing refers to them any more). An
/// ingredient's stored matches are used only when the cache is usable (<see cref="CacheUsable"/>: same matching key) and the stored
/// ingredient at that position of the recipe of that code has the same definition hash; otherwise the caller matches every stack.
/// Results are in stack order (vanilla adds the matched copies in stack order).
/// </para>
/// Not thread safe; immutable after construction except for reads.
/// </summary>
public sealed class HandbookValstacksPlanner
{
    private readonly HandbookValstacksCache? cache;
    private readonly IReadOnlyList<ulong?> fingerprints;
    private readonly Dictionary<string, HandbookValstacksRecipe> recipes = new(StringComparer.Ordinal);

    // Universe index -> the current stack indices with that fingerprint (ascending); only for a usable cache.
    private readonly List<int>?[] current;
    private readonly int[] pending;

    /// <param name="cache">The stored cache, or null (nothing known: every ingredient is matched in full).</param>
    /// <param name="matchingKey">The matching key of this session: a cache with another key is not used.</param>
    /// <param name="fingerprints">Per current handbook stack (by index) its fingerprint, or null when it has none.</param>
    public HandbookValstacksPlanner(HandbookValstacksCache? cache, ulong matchingKey, IReadOnlyList<ulong?> fingerprints)
    {
        ArgumentNullException.ThrowIfNull(fingerprints);
        this.fingerprints = fingerprints;
        CacheUsable = cache is not null && cache.MatchingKey == matchingKey;
        this.cache = CacheUsable ? cache : null;
        if (this.cache is null)
        {
            current = Array.Empty<List<int>?>();
            var all = new int[fingerprints.Count];
            for (int i = 0; i < all.Length; i++)
            {
                all[i] = i;
            }
            pending = all;
            return;
        }
        foreach (HandbookValstacksRecipe recipe in this.cache.Recipes)
        {
            recipes.TryAdd(recipe.Code, recipe);
        }
        var universeIndex = new Dictionary<ulong, int>(this.cache.Universe.Count);
        for (int u = 0; u < this.cache.Universe.Count; u++)
        {
            universeIndex.TryAdd(this.cache.Universe[u], u);
        }
        current = new List<int>?[this.cache.Universe.Count];
        var open = new List<int>();
        for (int i = 0; i < fingerprints.Count; i++)
        {
            if (fingerprints[i] is { } fingerprint && universeIndex.TryGetValue(fingerprint, out int u))
            {
                (current[u] ??= new List<int>(1)).Add(i);
            }
            else
            {
                open.Add(i);
            }
        }
        pending = open.ToArray();
    }

    /// <summary>Whether the stored cache can be used at all (present, same matching key).</summary>
    public bool CacheUsable { get; }

    /// <summary>
    /// The current stack indices (ascending) whose match result is not known: no fingerprint, or one the stored universe does not hold.
    /// Every stack when the cache is not usable.
    /// </summary>
    public IReadOnlyList<int> PendingStacks => pending;

    /// <summary>
    /// The known matches (current stack indices, ascending) of ingredient <paramref name="ingredientIndex"/> of the recipe
    /// <paramref name="recipeCode"/> whose definition hash is now <paramref name="ingredientHash"/>, when the cache holds that ingredient
    /// with that hash; the caller then matches only <see cref="PendingStacks"/> and merges (<see cref="Merge"/>). False: match every stack.
    /// </summary>
    public bool TryRestore(string recipeCode, int ingredientIndex, ulong ingredientHash, out List<HandbookValstackMatch> known)
    {
        known = new List<HandbookValstackMatch>();
        if (cache is null || recipeCode is null || !recipes.TryGetValue(recipeCode, out HandbookValstacksRecipe? recipe)
            || (uint)ingredientIndex >= (uint)recipe.Ingredients.Count || recipe.Ingredients[ingredientIndex].Hash != ingredientHash)
        {
            return false;
        }
        foreach (HandbookValstackMatch match in recipe.Ingredients[ingredientIndex].Matches)
        {
            if ((uint)match.Stack < (uint)current.Length && current[match.Stack] is { } stacks)
            {
                foreach (int index in stacks)
                {
                    known.Add(new HandbookValstackMatch(index, match.StackSize));
                }
            }
        }
        // Several current stacks may share a fingerprint (identical stacks): their indices interleave with other matches.
        known.Sort(static (a, b) => a.Stack.CompareTo(b.Stack));
        return true;
    }

    /// <summary>
    /// <paramref name="known"/> and <paramref name="computed"/> (each ascending by stack index, disjoint) merged into one list ascending by
    /// stack index.
    /// </summary>
    public static List<HandbookValstackMatch> Merge(IReadOnlyList<HandbookValstackMatch> known, IReadOnlyList<HandbookValstackMatch> computed)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(computed);
        var merged = new List<HandbookValstackMatch>(known.Count + computed.Count);
        int a = 0;
        int b = 0;
        while (a < known.Count && b < computed.Count)
        {
            merged.Add(known[a].Stack <= computed[b].Stack ? known[a++] : computed[b++]);
        }
        while (a < known.Count)
        {
            merged.Add(known[a++]);
        }
        while (b < computed.Count)
        {
            merged.Add(computed[b++]);
        }
        return merged;
    }

    /// <summary>
    /// The cache to store after this build: the universe is every distinct fingerprint of the current stacks (first occurrence order), and
    /// each recipe of <paramref name="results"/> (code; per ingredient its definition hash and its matches as current stack indices) keeps
    /// its matches mapped to universe indices. Matches of stacks without a fingerprint are left out (those stacks are always matched again).
    /// A recipe is left out entirely when its code is null, empty, already taken or not valid UTF-16, when it has more than
    /// <see cref="HandbookValstacksFormat.MaxIngredients"/> ingredients, or when two stacks with the same fingerprint got different
    /// results in one ingredient (it cannot be represented or written; it is matched in full next time).
    /// </summary>
    public HandbookValstacksCache Build(ulong matchingKey, IEnumerable<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var universe = new List<ulong>();
        var universeIndex = new Dictionary<ulong, int>();
        var stackUniverse = new int[fingerprints.Count];
        for (int i = 0; i < fingerprints.Count; i++)
        {
            if (fingerprints[i] is { } fingerprint)
            {
                if (!universeIndex.TryGetValue(fingerprint, out int u))
                {
                    u = universe.Count;
                    universe.Add(fingerprint);
                    universeIndex[fingerprint] = u;
                }
                stackUniverse[i] = u;
            }
            else
            {
                stackUniverse[i] = -1;
            }
        }
        // Per universe index, how many current stacks carry it: a match must cover all of them or none.
        var carriers = new int[universe.Count];
        foreach (int u in stackUniverse)
        {
            if (u >= 0)
            {
                carriers[u]++;
            }
        }
        var recipesOut = new List<HandbookValstacksRecipe>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> ingredients) in results)
        {
            // The code is taken before the format's write-time limits (HandbookValstacksFormat.Validate) are checked, as for a recipe that
            // is not representable: a later recipe with the same code is still left out. A recipe breaking a limit is left out, not the
            // whole cache.
            if (string.IsNullOrEmpty(code) || ingredients is null || !codes.Add(code)
                || ingredients.Count > HandbookValstacksFormat.MaxIngredients || !HandbookValstacksFormat.IsWritableCode(code))
            {
                continue;
            }
            var stored = new List<HandbookValstacksIngredient>(ingredients.Count);
            bool representable = true;
            foreach ((ulong hash, IReadOnlyList<HandbookValstackMatch> matches) in ingredients)
            {
                var byUniverse = new SortedDictionary<int, (int Size, int Count)>();
                foreach (HandbookValstackMatch match in matches ?? Array.Empty<HandbookValstackMatch>())
                {
                    if ((uint)match.Stack >= (uint)stackUniverse.Length || stackUniverse[match.Stack] is not (>= 0 and var u))
                    {
                        continue;
                    }
                    if (byUniverse.TryGetValue(u, out (int Size, int Count) seen))
                    {
                        if (seen.Size != match.StackSize)
                        {
                            representable = false;
                            break;
                        }
                        byUniverse[u] = (seen.Size, seen.Count + 1);
                    }
                    else
                    {
                        byUniverse[u] = (match.StackSize, 1);
                    }
                }
                if (!representable)
                {
                    break;
                }
                var list = new List<HandbookValstackMatch>(byUniverse.Count);
                foreach (KeyValuePair<int, (int Size, int Count)> pair in byUniverse)
                {
                    if (pair.Value.Count != carriers[pair.Key])
                    {
                        // Identical stacks with different results: not representable.
                        representable = false;
                        break;
                    }
                    list.Add(new HandbookValstackMatch(pair.Key, pair.Value.Size));
                }
                if (!representable)
                {
                    break;
                }
                stored.Add(new HandbookValstacksIngredient(hash, list));
            }
            if (representable)
            {
                recipesOut.Add(new HandbookValstacksRecipe(code, stored));
            }
        }
        return new HandbookValstacksCache(matchingKey, universe, recipesOut);
    }
}
