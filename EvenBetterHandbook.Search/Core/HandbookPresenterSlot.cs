using System;
using System.Collections.Generic;
using System.Threading;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Who shows the handbook (pure): registrations stack, the presenter of the newest one is <see cref="Current"/>; disposing a
/// registration removes exactly that registration (the one below it, if any, takes over). Every <see cref="Register"/> call is a
/// registration of its own, compared by reference identity: the same (or an equal) presenter registered twice is two registrations,
/// and disposing one leaves the other. Without a registration the caller uses its own window. Thread-safe; <see cref="Revision"/>
/// increments on every change.
/// </summary>
/// <typeparam name="T">The presenter type.</typeparam>
public sealed class HandbookPresenterSlot<T> where T : class
{
    private readonly object gate = new();
    private readonly List<Entry> entries = new();
    private long revision;

    /// <summary>The active presenter (the newest registration's), or null.</summary>
    public T? Current
    {
        get
        {
            lock (gate)
            {
                return entries.Count > 0 ? entries[^1].Presenter : null;
            }
        }
    }

    /// <summary>Number of registrations.</summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    /// <summary>Increments whenever a registration is added or removed.</summary>
    public long Revision => Interlocked.Read(ref revision);

    /// <summary>
    /// Registers <paramref name="presenter"/> as the active one (a new registration, also when it is registered already). Dispose the
    /// result to remove exactly this registration (idempotent).
    /// </summary>
    public IDisposable Register(T presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        var entry = new Entry(presenter);
        lock (gate)
        {
            entries.Add(entry);
            Interlocked.Increment(ref revision);
        }
        return new Registration(this, entry);
    }

    /// <summary>
    /// Removes every registration of <paramref name="presenter"/> (by reference identity; e.g. a presenter that failed). Returns whether
    /// it was registered.
    /// </summary>
    public bool Remove(T presenter)
    {
        lock (gate)
        {
            if (entries.RemoveAll(e => ReferenceEquals(e.Presenter, presenter)) == 0)
            {
                return false;
            }
            Interlocked.Increment(ref revision);
            return true;
        }
    }

    /// <summary>Removes every registration (end of the game session).</summary>
    public void Clear()
    {
        lock (gate)
        {
            if (entries.Count == 0)
            {
                return;
            }
            entries.Clear();
            Interlocked.Increment(ref revision);
        }
    }

    private bool RemoveEntry(Entry entry)
    {
        lock (gate)
        {
            int at = entries.FindIndex(e => ReferenceEquals(e, entry));
            if (at < 0)
            {
                return false;
            }
            entries.RemoveAt(at);
            Interlocked.Increment(ref revision);
            return true;
        }
    }

    /// <summary>One registration (its identity is the token).</summary>
    private sealed class Entry
    {
        public Entry(T presenter) => Presenter = presenter;

        public T Presenter { get; }
    }

    private sealed class Registration : IDisposable
    {
        private HandbookPresenterSlot<T>? slot;
        private readonly Entry entry;

        public Registration(HandbookPresenterSlot<T> slot, Entry entry)
        {
            this.slot = slot;
            this.entry = entry;
        }

        public void Dispose() => Interlocked.Exchange(ref slot, null)?.RemoveEntry(entry);
    }
}
