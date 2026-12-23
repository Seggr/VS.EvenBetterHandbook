using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.PageIndex;

/// <summary>An item that may fit an ingredient (pure).</summary>
/// <param name="Key">Its <see cref="PageKey"/>.</param>
/// <param name="Hash">The hash of everything besides its code that decides what it fits (its tags by name).</param>
internal readonly record struct PageMatchItem(string Key, ulong Hash);

/// <summary>A wildcard or tag ingredient (pure).</summary>
/// <param name="Hash">The hash of everything that decides what fits it.</param>
/// <param name="IsBlock">Whether it takes blocks, else items.</param>
/// <param name="Prefix">What the code path of everything that fits starts with
/// (<see cref="HandbookPrefixIndex{T}.LiteralPrefix"/>; empty: anything).</param>
internal readonly record struct PageIngredient(ulong Hash, bool IsBlock, string Prefix);

/// <summary>
/// The saved matches of a set of items (pure): which of <see cref="Items"/> fit each ingredient.
/// </summary>
/// <param name="MatchingKey">The hash of the code that decided it (other mods' patches on the matching).</param>
/// <param name="Items">The items asked, sorted by key.</param>
/// <param name="Ingredients">For every ingredient hash the numbers of the items in <paramref name="Items"/> that fit, ascending.</param>
internal sealed record PageIngredientTable(ulong MatchingKey, PageMatchItem[] Items, Dictionary<ulong, int[]> Ingredients)
{
    public const string Extension = ".ebhmatch";

    /// <summary>The most ingredients kept: ones no recipe uses any more stay only below it.</summary>
    public const int MaxIngredients = 100_000;

    /// <summary>
    /// The name (owner) of the file for a set of items: worlds with other mods get one each, so changing worlds does not match again.
    /// </summary>
    public static string NameFor(ulong matchingKey, IEnumerable<PageMatchItem> items)
    {
        var fp = new HandbookFingerprint().Add("ebh-page-match").Add(matchingKey);
        foreach (PageMatchItem item in items.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            fp.Add(item.Key).Add(item.Hash);
        }
        return "ingredients-" + HandbookFingerprint.ToHex(fp.GetHash());
    }

    public void Write(BinaryWriter writer)
    {
        writer.Write(MatchingKey);
        writer.Write7BitEncodedInt(Items.Length);
        foreach (PageMatchItem item in Items)
        {
            writer.Write(item.Key);
            writer.Write(item.Hash);
        }
        writer.Write7BitEncodedInt(Ingredients.Count);
        foreach ((ulong hash, int[] members) in Ingredients.OrderBy(i => i.Key))
        {
            writer.Write(hash);
            writer.Write7BitEncodedInt(members.Length);
            int last = 0;
            foreach (int member in members)
            {
                writer.Write7BitEncodedInt(member - last);
                last = member;
            }
        }
    }

    public static PageIngredientTable Read(BinaryReader reader)
    {
        ulong matchingKey = reader.ReadUInt64();
        var items = new PageMatchItem[PageIndexFile.ReadCount(reader, 9)];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = new PageMatchItem(reader.ReadString(), reader.ReadUInt64());
        }
        int count = PageIndexFile.ReadCount(reader, 9);
        var ingredients = new Dictionary<ulong, int[]>(count);
        for (int i = 0; i < count; i++)
        {
            ulong hash = reader.ReadUInt64();
            var members = new int[PageIndexFile.ReadCount(reader)];
            int last = 0;
            for (int m = 0; m < members.Length; m++)
            {
                int step = reader.Read7BitEncodedInt();
                last += step;
                if (step < 0 || (step == 0 && m > 0) || (uint)last >= (uint)items.Length)
                {
                    throw new InvalidDataException("bad item number");
                }
                members[m] = last;
            }
            ingredients[hash] = members;
        }
        return new PageIngredientTable(matchingKey, items, ingredients);
    }
}

/// <summary>The outcome of <see cref="PageIngredients.Match"/>.</summary>
/// <param name="Matches">For every ingredient the numbers of the items that fit, ascending; null: asking failed, the matches are not known.</param>
/// <param name="Table">What to save.</param>
/// <param name="Restored">Ingredients taken from the saved table without a single question.</param>
/// <param name="Tests">How often an item was asked whether it fits.</param>
/// <param name="Changed">Whether <paramref name="Table"/> differs from the saved one.</param>
internal sealed record PageIngredientResult(int[]?[] Matches, PageIngredientTable Table, int Restored, int Tests, bool Changed);

/// <summary>
/// Which items fit each wildcard and tag ingredient (pure): from a saved table for everything that is the same as then, by asking for the
/// rest. An unchanged world asks nothing; a new or changed item is asked for every ingredient, a new ingredient asks every item.
/// </summary>
internal static class PageIngredients
{
    /// <param name="matchingKey">The hash of the code that decides what fits.</param>
    /// <param name="items">The items (each key once).</param>
    /// <param name="ingredients">The ingredients (each hash once).</param>
    /// <param name="saved">A saved table, not necessarily of the same items, or null.</param>
    /// <param name="fits">Whether item (number) fits ingredient (number). What it throws makes the ingredient's matches unknown.</param>
    /// <param name="cancel">Ends it with an <see cref="OperationCanceledException"/>.</param>
    public static PageIngredientResult Match(ulong matchingKey, IReadOnlyList<PageMatchItem> items, IReadOnlyList<PageIngredient> ingredients,
        PageIngredientTable? saved, Func<int, int, bool> fits, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(ingredients);
        ArgumentNullException.ThrowIfNull(fits);
        if (saved is not null && saved.MatchingKey != matchingKey)
        {
            saved = null;
        }
        int[] order = Enumerable.Range(0, items.Count).OrderBy(i => items[i].Key, StringComparer.Ordinal).ToArray();

        // The saved table's item numbers as numbers of today's items (-1: gone or changed), and the items it does not know.
        int[] today = Array.Empty<int>();
        var known = new bool[items.Count];
        if (saved is not null)
        {
            var numbers = new Dictionary<string, int>(items.Count, StringComparer.Ordinal);
            for (int i = 0; i < items.Count; i++)
            {
                numbers[items[i].Key] = i;
            }
            today = new int[saved.Items.Length];
            for (int i = 0; i < today.Length; i++)
            {
                today[i] = numbers.TryGetValue(saved.Items[i].Key, out int number) && items[number].Hash == saved.Items[i].Hash ? number : -1;
                if (today[i] >= 0)
                {
                    known[today[i]] = true;
                }
            }
        }
        var added = new List<int>();
        for (int i = 0; i < known.Length; i++)
        {
            if (!known[i])
            {
                added.Add(i);
            }
        }
        bool sameItems = saved is not null && added.Count == 0 && Array.TrueForAll(today, t => t >= 0);
        Finder all = null!, onlyAdded = new(items, added);

        int restored = 0, tests = 0;
        bool changed = !sameItems;
        var matches = new int[]?[ingredients.Count];
        for (int n = 0; n < ingredients.Count; n++)
        {
            cancel.ThrowIfCancellationRequested();
            PageIngredient ingredient = ingredients[n];
            var found = new List<int>();
            Finder ask;
            if (saved is not null && saved.Ingredients.TryGetValue(ingredient.Hash, out int[]? members))
            {
                found.AddRange(members.Select(m => today[m]).Where(t => t >= 0));
                ask = onlyAdded;
                restored++;
            }
            else
            {
                all ??= new Finder(items, Enumerable.Range(0, items.Count));
                ask = all;
                changed = true;
            }
            try
            {
                foreach (int item in ask.For(ingredient))
                {
                    if ((++tests & 0xFFF) == 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                    }
                    if (fits(item, n))
                    {
                        found.Add(item);
                    }
                }
                found.Sort();
                matches[n] = found.ToArray();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                matches[n] = null;
            }
        }
        return new PageIngredientResult(matches, Table(), restored, tests, changed);

        PageIngredientTable Table()
        {
            if (!changed)
            {
                return saved!;
            }
            var places = new int[order.Length];
            for (int i = 0; i < order.Length; i++)
            {
                places[order[i]] = i;
            }
            var result = new Dictionary<ulong, int[]>(ingredients.Count);
            for (int n = 0; n < ingredients.Count; n++)
            {
                if (matches[n] is { } list)
                {
                    int[] members = Array.ConvertAll(list, item => places[item]);
                    Array.Sort(members);
                    result[ingredients[n].Hash] = members;
                }
            }
            if (sameItems)
            {
                // Recipes that are not here now (another world, a switched off option) may come back.
                foreach ((ulong hash, int[] members) in saved!.Ingredients)
                {
                    if (result.Count >= PageIngredientTable.MaxIngredients)
                    {
                        break;
                    }
                    result.TryAdd(hash, members);
                }
            }
            return new PageIngredientTable(matchingKey, Array.ConvertAll(order, i => items[i]), result);
        }
    }

    /// <summary>Finds the items an ingredient could take by the start of their code.</summary>
    private sealed class Finder
    {
        private readonly HandbookPrefixIndex<int> blocks;
        private readonly HandbookPrefixIndex<int> others;

        public Finder(IReadOnlyList<PageMatchItem> items, IEnumerable<int> numbers)
        {
            var blockList = new List<(string, int)>();
            var itemList = new List<(string, int)>();
            foreach (int number in numbers)
            {
                string key = items[number].Key;
                (key.StartsWith("b:", StringComparison.Ordinal) ? blockList : itemList).Add((key[(key.LastIndexOf(':') + 1)..], number));
            }
            blocks = new HandbookPrefixIndex<int>(blockList);
            others = new HandbookPrefixIndex<int>(itemList);
        }

        public IEnumerable<int> For(PageIngredient ingredient) => (ingredient.IsBlock ? blocks : others).WithPrefix(ingredient.Prefix);
    }
}
