using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EvenBetterHandbook.PageIndex;

/// <summary>One stack "Ingredient for" shows for a grid recipe (pure).</summary>
/// <param name="Recipe">The number of the recipe among those the item was looked for in.</param>
/// <param name="Part">What of the recipe: <see cref="Output"/>, <see cref="Live"/>, or the number of the ingredient (from 1) whose returned
/// stack it is.</param>
internal readonly record struct PageOutputStep(int Recipe, int Part)
{
    /// <summary>The recipe's output.</summary>
    public const int Output = 0;

    /// <summary>What it makes is not known: the recipe has to be asked at every page.</summary>
    public const int Live = -1;
}

/// <summary>What "Ingredient for" shows of the grid recipes on one item's page (pure).</summary>
/// <param name="Key">The item's <see cref="PageKey"/>.</param>
/// <param name="Hash">The hash of everything it was made from.</param>
/// <param name="LastSeenDay">The last day it was used (days since 1970, refreshed once a week).</param>
/// <param name="Recipes">How many recipes the item was looked for in.</param>
/// <param name="Steps">The stacks, in the page's order; of known ones that are equal the first only.</param>
internal sealed record PageOutputsEntry(string Key, ulong Hash, int LastSeenDay, int Recipes, PageOutputStep[] Steps);

/// <summary>
/// The saved outputs of items used in many recipes (pure). A world with other mods or recipes has other hashes: a few per item are kept, so
/// changing worlds does not make them again. Not for use by two threads.
/// </summary>
internal sealed class PageOutputsTable
{
    public const string Extension = ".ebhuses";

    /// <summary>The owner of the one file.</summary>
    public const string Owner = "outputs";

    /// <summary>How many are kept per item.</summary>
    public const int KeepPerItem = 4;

    private const int RefreshDays = 7;

    private readonly Dictionary<string, List<PageOutputsEntry>> byKey = new(StringComparer.Ordinal);
    private readonly int today;

    /// <param name="entries">What was saved; entries not used for <see cref="PageFactsCache.RetentionDays"/> are left out.</param>
    /// <param name="today">The day now (<see cref="PageFactsCache.Day"/>).</param>
    public PageOutputsTable(IEnumerable<PageOutputsEntry> entries, int today)
    {
        ArgumentNullException.ThrowIfNull(entries);
        this.today = today;
        foreach (PageOutputsEntry entry in entries.Where(e => today - e.LastSeenDay <= PageFactsCache.RetentionDays).OrderBy(e => e.LastSeenDay))
        {
            Put(entry);
        }
        Changed = false;
    }

    /// <summary>Whether there is something to write: a new entry, a removed one, or a used one with a new day.</summary>
    public bool Changed { get; private set; }

    /// <summary>Whether something is saved for <paramref name="key"/>, whatever its hash.</summary>
    public bool Knows(string key) => byKey.ContainsKey(key);

    /// <summary>The entry for exactly this item and hash, or null.</summary>
    public PageOutputsEntry? Find(string key, ulong hash)
    {
        PageOutputsEntry? found = byKey.GetValueOrDefault(key)?.Find(e => e.Hash == hash);
        if (found is not null && today - found.LastSeenDay >= RefreshDays)
        {
            Put(found = found with { LastSeenDay = today });
        }
        return found;
    }

    /// <summary>Adds what was made today, instead of any entry with the same hash.</summary>
    public void Add(string key, ulong hash, int recipes, PageOutputStep[] steps) => Put(new PageOutputsEntry(key, hash, today, recipes, steps));

    /// <summary>Drops an item whose entry turned out wrong.</summary>
    public void Remove(string key) => Changed |= byKey.Remove(key);

    /// <summary>What to write, for another thread too: entries never change.</summary>
    public PageOutputsEntry[] TakeChanges()
    {
        Changed = false;
        return byKey.OrderBy(p => p.Key, StringComparer.Ordinal).SelectMany(p => p.Value).ToArray();
    }

    private void Put(PageOutputsEntry entry)
    {
        if (!byKey.TryGetValue(entry.Key, out List<PageOutputsEntry>? list))
        {
            byKey[entry.Key] = list = new List<PageOutputsEntry>(1);
        }
        list.RemoveAll(e => e.Hash == entry.Hash);
        list.Add(entry);
        if (list.Count > KeepPerItem)
        {
            // The one used last is at the end.
            list.RemoveAt(0);
        }
        Changed = true;
    }

    public static void Write(BinaryWriter writer, IReadOnlyCollection<PageOutputsEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(entries);
        writer.Write7BitEncodedInt(entries.Count);
        foreach (PageOutputsEntry entry in entries)
        {
            writer.Write(entry.Key);
            writer.Write(entry.Hash);
            writer.Write(entry.LastSeenDay);
            writer.Write7BitEncodedInt(entry.Recipes);
            writer.Write7BitEncodedInt(entry.Steps.Length);
            foreach (PageOutputStep step in entry.Steps)
            {
                writer.Write7BitEncodedInt(step.Recipe);
                writer.Write7BitEncodedInt(step.Part + 1);
            }
        }
    }

    public static List<PageOutputsEntry> Read(BinaryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        int count = PageIndexFile.ReadCount(reader, 15);
        var entries = new List<PageOutputsEntry>(count);
        for (int i = 0; i < count; i++)
        {
            string key = reader.ReadString();
            ulong hash = reader.ReadUInt64();
            int day = reader.ReadInt32();
            int recipes = reader.Read7BitEncodedInt();
            var steps = new PageOutputStep[PageIndexFile.ReadCount(reader, 2)];
            for (int s = 0; s < steps.Length; s++)
            {
                steps[s] = new PageOutputStep(reader.Read7BitEncodedInt(), reader.Read7BitEncodedInt() - 1);
                if ((uint)steps[s].Recipe >= (uint)recipes || steps[s].Part < PageOutputStep.Live)
                {
                    throw new InvalidDataException("bad recipe number");
                }
            }
            entries.Add(new PageOutputsEntry(key, hash, day, recipes, steps));
        }
        return entries;
    }
}
