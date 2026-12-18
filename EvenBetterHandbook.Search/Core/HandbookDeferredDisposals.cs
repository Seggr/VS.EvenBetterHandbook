using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Pages that left the handbook but may still be drawn (an open list holds them): queued here and handed back for disposal only
/// once nothing uses them (pure; reference identity, each item at most once).
/// </summary>
/// <typeparam name="T">The item type (a page).</typeparam>
public sealed class HandbookDeferredDisposals<T> where T : class
{
    private readonly List<T> queue = new();
    private readonly HashSet<T> queued = new(ReferenceEqualityComparer.Instance);

    /// <summary>Items waiting.</summary>
    public int Count => queue.Count;

    /// <summary>Queues <paramref name="item"/> (ignored when null or already queued). Returns whether it was queued now.</summary>
    public bool Retire(T? item)
    {
        if (item is null || !queued.Add(item))
        {
            return false;
        }
        queue.Add(item);
        return true;
    }

    /// <summary>Whether <paramref name="item"/> is queued.</summary>
    public bool Contains(T item) => queued.Contains(item);

    /// <summary>A copy of the waiting items (oldest first); they stay queued.</summary>
    public List<T> Snapshot() => new(queue);

    /// <summary>Takes back an item that is in use again (e.g. re-registered): it will not be handed out for disposal.</summary>
    public bool Revive(T item)
    {
        if (!queued.Remove(item))
        {
            return false;
        }
        // By reference: List.Remove compares with Equals and could drop another, equal item that is still waiting.
        int at = queue.FindIndex(x => ReferenceEquals(x, item));
        if (at >= 0)
        {
            queue.RemoveAt(at);
        }
        return true;
    }

    /// <summary>
    /// Removes and returns the queued items <paramref name="inUse"/> does not report (oldest first); the others stay queued.
    /// <paramref name="inUse"/> null: every item.
    /// </summary>
    public List<T> TakeUnused(Func<T, bool>? inUse)
    {
        var result = new List<T>();
        for (int i = 0; i < queue.Count; i++)
        {
            T item = queue[i];
            if (inUse is not null && inUse(item))
            {
                continue;
            }
            result.Add(item);
        }
        foreach (T item in result)
        {
            queued.Remove(item);
        }
        queue.RemoveAll(item => !queued.Contains(item));
        return result;
    }

    /// <summary>Removes and returns every queued item.</summary>
    public List<T> TakeAll() => TakeUnused(null);
}
