using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The difference between a page list before and after other mods' patches ran over it (pure; items compared by reference, the way
/// a list of page objects changes when a patch inserts, removes or replaces pages).
/// </summary>
/// <typeparam name="T">The item type (a page).</typeparam>
public sealed class HandbookListDiff<T> where T : class
{
    private HandbookListDiff(IReadOnlyList<T> added, IReadOnlyList<T> removed, bool reordered, int kept)
    {
        Added = added;
        Removed = removed;
        Reordered = reordered;
        Kept = kept;
    }

    /// <summary>Items in the new list that were not in the old one, in new-list order (each once).</summary>
    public IReadOnlyList<T> Added { get; }

    /// <summary>Items of the old list missing from the new one, in old-list order (each once).</summary>
    public IReadOnlyList<T> Removed { get; }

    /// <summary>Whether the items both lists hold appear in a different relative order (or with different repeat counts).</summary>
    public bool Reordered { get; }

    /// <summary>Number of distinct items both lists hold.</summary>
    public int Kept { get; }

    /// <summary>Whether the lists hold the same items in the same order.</summary>
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && !Reordered;

    /// <summary>
    /// Compares <paramref name="before"/> with <paramref name="after"/>. Null items are ignored. Never throws for null lists (treated as
    /// empty).
    /// </summary>
    public static HandbookListDiff<T> Compute(IReadOnlyList<T?>? before, IReadOnlyList<T?>? after)
    {
        before ??= Array.Empty<T?>();
        after ??= Array.Empty<T?>();
        var oldSet = new HashSet<T>(ReferenceEqualityComparer.Instance);
        foreach (T? item in before)
        {
            if (item is not null)
            {
                oldSet.Add(item);
            }
        }
        var newSet = new HashSet<T>(ReferenceEqualityComparer.Instance);
        var added = new List<T>();
        foreach (T? item in after)
        {
            if (item is not null && newSet.Add(item) && !oldSet.Contains(item))
            {
                added.Add(item);
            }
        }
        var removed = new List<T>();
        var removedSeen = new HashSet<T>(ReferenceEqualityComparer.Instance);
        foreach (T? item in before)
        {
            if (item is not null && !newSet.Contains(item) && removedSeen.Add(item))
            {
                removed.Add(item);
            }
        }

        // Relative order (with repeats) of the kept items in both lists.
        var oldKept = new List<T>();
        foreach (T? item in before)
        {
            if (item is not null && newSet.Contains(item))
            {
                oldKept.Add(item);
            }
        }
        var newKept = new List<T>();
        foreach (T? item in after)
        {
            if (item is not null && oldSet.Contains(item))
            {
                newKept.Add(item);
            }
        }
        bool reordered = oldKept.Count != newKept.Count;
        for (int i = 0; !reordered && i < oldKept.Count; i++)
        {
            reordered = !ReferenceEquals(oldKept[i], newKept[i]);
        }
        int kept = 0;
        foreach (T item in newSet)
        {
            if (oldSet.Contains(item))
            {
                kept++;
            }
        }
        return new HandbookListDiff<T>(added, removed, reordered, kept);
    }
}
