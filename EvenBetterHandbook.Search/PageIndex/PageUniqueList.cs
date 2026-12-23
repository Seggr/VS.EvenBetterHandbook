using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// Adds to a list what nothing in it equals (pure), with the outcome of asking every entry in turn: only entries that can equal at all are
/// asked. Others may add to the list in between; when it was changed in another way it is looked through anew.
/// </summary>
/// <param name="list">The list.</param>
/// <param name="kindOf">The kind of an entry.</param>
/// <param name="ownKindOnly">Whether an entry of the list is known to equal entries of its own kind only; false: it is always asked.</param>
/// <param name="equal">Whether an entry of the list (first) equals the new one.</param>
internal sealed class PageUniqueList<T>(List<T> list, Func<T, long> kindOf, Func<T, bool> ownKindOnly, Func<T, T, bool> equal) where T : class?
{
    private readonly Dictionary<long, List<T>> byKind = new();
    private readonly List<T> asked = new();
    private T? last;
    private int seen;

    /// <summary>The list.</summary>
    public List<T> List { get; } = list;

    /// <summary>Adds <paramref name="entry"/> when nothing in the list equals it; returns whether it did.</summary>
    public bool Add(T entry)
    {
        CatchUp();
        if ((byKind.TryGetValue(kindOf(entry), out List<T>? same) && Any(same, entry)) || Any(asked, entry))
        {
            return false;
        }
        List.Add(entry);
        CatchUp();
        return true;
    }

    private bool Any(List<T> entries, T entry)
    {
        foreach (T other in entries)
        {
            if (equal(other, entry))
            {
                return true;
            }
        }
        return false;
    }

    private void CatchUp()
    {
        if (List.Count < seen || (seen > 0 && !ReferenceEquals(List[seen - 1], last)))
        {
            byKind.Clear();
            asked.Clear();
            seen = 0;
        }
        for (; seen < List.Count; seen++)
        {
            last = List[seen];
            if (!ownKindOnly(last))
            {
                asked.Add(last);
                continue;
            }
            long kind = kindOf(last);
            if (!byKind.TryGetValue(kind, out List<T>? same))
            {
                byKind[kind] = same = new List<T>(1);
            }
            same.Add(last);
        }
    }
}
