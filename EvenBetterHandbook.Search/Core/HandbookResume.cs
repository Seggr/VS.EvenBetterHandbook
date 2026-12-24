using System;
using System.Collections.Generic;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>What the current build can take over from the segments of an unfinished one (<see cref="HandbookResume.Select"/>).</summary>
/// <param name="Shards">The usable item pages, by the owner they have now: planned together with the cache's own shards.</param>
/// <param name="Pages">Their page codes.</param>
/// <param name="Names">The usable names by page code, of pages that have to be built.</param>
public sealed record HandbookResumed(IReadOnlyList<HandbookShard> Shards, IReadOnlySet<string> Pages, IReadOnlyDictionary<string, HandbookEntry> Names)
{
    /// <summary>Nothing to take over.</summary>
    public static HandbookResumed None { get; } = new(Array.Empty<HandbookShard>(), new HashSet<string>(), new Dictionary<string, HandbookEntry>());
}

/// <summary>
/// Which results of an unfinished build still hold (pure). Every entry is checked by itself, against the current page of its code: only one
/// whose fingerprint is the page's fingerprint now is taken, exactly as for an entry of the finished cache. What the finished cache has for
/// the page already is not taken twice.
/// </summary>
public static class HandbookResume
{
    /// <summary>
    /// The smallest part of the newer universe the two caches of <see cref="Merge"/> must share: every stack outside the common universe is
    /// matched again for every recipe, which soon costs more than the older recipes save.
    /// </summary>
    public const double MinSharedUniverse = 0.9;

    /// <param name="shards">The finished cache's shards.</param>
    /// <param name="pages">The entries of the page segments, oldest first.</param>
    /// <param name="names">The entries of the name segments, oldest first.</param>
    /// <param name="current">This session's stack pages; of several with one page code the last counts, as in <see cref="HandbookReusePlanner"/>.</param>
    public static HandbookResumed Select(IEnumerable<HandbookShard> shards, IEnumerable<HandbookShardEntry> pages, IEnumerable<HandbookShardEntry> names,
        IEnumerable<HandbookCurrentPage> current)
    {
        ArgumentNullException.ThrowIfNull(shards);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(current);
        var now = new Dictionary<string, HandbookCurrentPage>(StringComparer.Ordinal);
        foreach (HandbookCurrentPage page in current)
        {
            if (!string.IsNullOrEmpty(page.PageCode))
            {
                now[page.PageCode] = page;
            }
        }
        // The finished cache as the planner reads it: an owner's last entry of a code.
        var cached = new Dictionary<(string Owner, string Code), ulong?>();
        foreach (HandbookShard shard in shards)
        {
            foreach (HandbookShardEntry entry in shard.Entries)
            {
                cached[(shard.Owner, entry.PageCode)] = entry.Fingerprint;
            }
        }
        bool Usable(HandbookShardEntry entry, out HandbookCurrentPage page)
            => now.TryGetValue(entry.PageCode, out page) && page.Fingerprint is { } fingerprint && entry.Fingerprint == fingerprint && !entry.Inactive
                && entry.Entry.IsItemPage && !(cached.TryGetValue((page.Owner ?? "", entry.PageCode), out ulong? known) && known == fingerprint);

        var byOwner = new SortedDictionary<string, List<HandbookShardEntry>>(StringComparer.Ordinal);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (HandbookShardEntry entry in pages)
        {
            if (Usable(entry, out HandbookCurrentPage page) && codes.Add(entry.PageCode))
            {
                string owner = page.Owner ?? "";
                if (!byOwner.TryGetValue(owner, out List<HandbookShardEntry>? list))
                {
                    byOwner[owner] = list = new List<HandbookShardEntry>();
                }
                list.Add(entry);
            }
        }
        var named = new Dictionary<string, HandbookEntry>(StringComparer.Ordinal);
        foreach (HandbookShardEntry entry in names)
        {
            if (Usable(entry, out _) && !codes.Contains(entry.PageCode))
            {
                named[entry.PageCode] = entry.Entry;
            }
        }
        var result = new List<HandbookShard>(byOwner.Count);
        foreach ((string owner, List<HandbookShardEntry> list) in byOwner)
        {
            result.Add(new HandbookShard(owner, list));
        }
        return new HandbookResumed(result, codes, named);
    }

    /// <summary>
    /// The matches of an unfinished build after another part of it: <paramref name="newer"/>'s recipes, and those of <paramref name="older"/>
    /// it does not have. A cache says of every stack fingerprint in its universe that it was matched against every ingredient, so the result's
    /// universe is what both know. Without a common matching key, or when they share too few stacks (<see cref="MinSharedUniverse"/>),
    /// <paramref name="newer"/> alone is the result.
    /// </summary>
    public static HandbookValstacksCache Merge(HandbookValstacksCache newer, HandbookValstacksCache? older)
    {
        ArgumentNullException.ThrowIfNull(newer);
        if (older is null || older.MatchingKey != newer.MatchingKey)
        {
            return newer;
        }
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (HandbookValstacksRecipe recipe in newer.Recipes)
        {
            codes.Add(recipe.Code);
        }
        var missing = new List<HandbookValstacksRecipe>();
        foreach (HandbookValstacksRecipe recipe in older.Recipes)
        {
            if (codes.Add(recipe.Code))
            {
                missing.Add(recipe);
            }
        }
        if (missing.Count == 0)
        {
            return newer;
        }
        var known = new HashSet<ulong>(older.Universe);
        var universe = new List<ulong>(newer.Universe.Count);
        var index = new Dictionary<ulong, int>(newer.Universe.Count);
        foreach (ulong fingerprint in newer.Universe)
        {
            if (known.Contains(fingerprint))
            {
                index[fingerprint] = universe.Count;
                universe.Add(fingerprint);
            }
        }
        if (universe.Count < newer.Universe.Count * MinSharedUniverse)
        {
            return newer;
        }
        var recipes = new List<HandbookValstacksRecipe>(newer.Recipes.Count + missing.Count);
        foreach (HandbookValstacksRecipe recipe in newer.Recipes)
        {
            recipes.Add(Over(recipe, newer.Universe, index));
        }
        foreach (HandbookValstacksRecipe recipe in missing)
        {
            recipes.Add(Over(recipe, older.Universe, index));
        }
        return new HandbookValstacksCache(newer.MatchingKey, universe, recipes);
    }

    /// <summary><paramref name="recipe"/> with its matches over another universe; matches of stacks that are not in it are left out.</summary>
    private static HandbookValstacksRecipe Over(HandbookValstacksRecipe recipe, IReadOnlyList<ulong> from, Dictionary<ulong, int> to)
    {
        var ingredients = new HandbookValstacksIngredient[recipe.Ingredients.Count];
        for (int i = 0; i < ingredients.Length; i++)
        {
            HandbookValstacksIngredient ingredient = recipe.Ingredients[i];
            var matches = new List<HandbookValstackMatch>(ingredient.Matches.Count);
            foreach (HandbookValstackMatch match in ingredient.Matches)
            {
                if (to.TryGetValue(from[match.Stack], out int stack))
                {
                    matches.Add(new HandbookValstackMatch(stack, match.StackSize));
                }
            }
            matches.Sort(static (a, b) => a.Stack.CompareTo(b.Stack));
            ingredients[i] = new HandbookValstacksIngredient(ingredient.Hash, matches);
        }
        return new HandbookValstacksRecipe(recipe.Code, ingredients);
    }
}
