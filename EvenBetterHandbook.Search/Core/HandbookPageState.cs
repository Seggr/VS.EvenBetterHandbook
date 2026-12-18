using System;
using System.Collections.Generic;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>
/// What the search index holds of a page, read from the page itself (vanilla re-reads these on every search): its
/// <c>GetPageText</c> title and text, <c>CategoryCode</c>, <c>IsDuplicate</c>, search weight (<c>1 + SearchWeightOffset</c>) and
/// <c>Visible</c>. Two states are equal when every value is (strings ordinally, the weight by <see cref="float.Equals(float)"/>, so
/// NaN equals NaN). Null title / text count as "" (the index stores "").
/// </summary>
public readonly record struct HandbookPageState(string Title, string Text, string? CategoryCode, bool IsDuplicate, float SearchWeight, bool Visible)
{
    /// <summary>The state from the page's values (<paramref name="searchWeightOffset"/> is vanilla's offset; the weight is 1 + it).</summary>
    public static HandbookPageState Read(string? title, string? text, string? categoryCode, bool isDuplicate, float searchWeightOffset, bool visible)
        => new(title ?? "", text ?? "", categoryCode, isDuplicate, 1f + searchWeightOffset, visible);

    /// <summary>The state an index entry was made from.</summary>
    public static HandbookPageState Of(HandbookEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new HandbookPageState(entry.Title ?? "", entry.Body ?? "", entry.CategoryCode, entry.IsDuplicate, entry.SearchWeight, entry.Visible);
    }
}

/// <summary>Pure change detection over page states (which pages must be re-indexed because a value the index holds changed).</summary>
public static class HandbookPageChanges
{
    /// <summary>
    /// The items of <paramref name="items"/> whose state in <paramref name="before"/> differs from the one in <paramref name="after"/>
    /// (same positions), in item order, each item once. A null state means "could not be read": null vs null is unchanged, null vs a
    /// state is a change (the page became readable or stopped being readable). Null items are skipped; positions missing from a shorter
    /// state list count as null. Never throws for null lists (treated as empty).
    /// </summary>
    public static List<T> Changed<T>(IReadOnlyList<T?>? items, IReadOnlyList<HandbookPageState?>? before, IReadOnlyList<HandbookPageState?>? after)
        where T : class
    {
        var changed = new List<T>();
        if (items is null)
        {
            return changed;
        }
        var seen = new HashSet<T>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not { } item)
            {
                continue;
            }
            HandbookPageState? old = before is not null && i < before.Count ? before[i] : null;
            HandbookPageState? now = after is not null && i < after.Count ? after[i] : null;
            if (!Nullable.Equals(old, now) && seen.Add(item))
            {
                changed.Add(item);
            }
        }
        return changed;
    }

    /// <summary>
    /// The items whose current state (<paramref name="current"/>) differs from the state <paramref name="known"/> remembers for them
    /// (no remembered state counts as null; null vs null is unchanged, as in the list overload), in item order. <paramref name="current"/> is called once per non-null item; an exception from it counts as null (unreadable).
    /// </summary>
    public static List<T> Changed<T>(IReadOnlyList<T?>? items, Func<T, HandbookPageState?> known, Func<T, HandbookPageState?> current)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(current);
        if (items is null)
        {
            return new List<T>();
        }
        var before = new HandbookPageState?[items.Count];
        var after = new HandbookPageState?[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not { } item)
            {
                continue;
            }
            before[i] = known(item);
            try
            {
                after[i] = current(item);
            }
            catch (Exception)
            {
                after[i] = null;
            }
        }
        return Changed(items, before, after);
    }
}
