using System;
using System.Collections.Generic;
using System.Threading;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Who shows the handbook (pure): registered presenters stack, the newest one is <see cref="Current"/>; disposing a registration
/// removes that presenter (the previous one, if still registered, takes over). Without a presenter the caller uses its own window.
/// Thread-safe; <see cref="Revision"/> increments on every change.
/// </summary>
/// <typeparam name="T">The presenter type.</typeparam>
public sealed class HandbookPresenterSlot<T> where T : class
{
    private readonly object gate = new();
    private readonly List<T> presenters = new();
    private long revision;

    /// <summary>The active presenter (the newest registered), or null.</summary>
    public T? Current
    {
        get
        {
            lock (gate)
            {
                return presenters.Count > 0 ? presenters[^1] : null;
            }
        }
    }

    /// <summary>Number of registered presenters.</summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return presenters.Count;
            }
        }
    }

    /// <summary>Increments whenever a presenter is registered or removed.</summary>
    public long Revision => Interlocked.Read(ref revision);

    /// <summary>Registers <paramref name="presenter"/> as the active one. Dispose the result to remove it (idempotent).</summary>
    public IDisposable Register(T presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        lock (gate)
        {
            presenters.Remove(presenter);
            presenters.Add(presenter);
            Interlocked.Increment(ref revision);
        }
        return new Registration(this, presenter);
    }

    /// <summary>Removes <paramref name="presenter"/>. Returns whether it was registered.</summary>
    public bool Remove(T presenter)
    {
        lock (gate)
        {
            if (!presenters.Remove(presenter))
            {
                return false;
            }
            Interlocked.Increment(ref revision);
            return true;
        }
    }

    /// <summary>Removes every presenter (end of the game session).</summary>
    public void Clear()
    {
        lock (gate)
        {
            if (presenters.Count == 0)
            {
                return;
            }
            presenters.Clear();
            Interlocked.Increment(ref revision);
        }
    }

    private sealed class Registration : IDisposable
    {
        private HandbookPresenterSlot<T>? slot;
        private readonly T presenter;

        public Registration(HandbookPresenterSlot<T> slot, T presenter)
        {
            this.slot = slot;
            this.presenter = presenter;
        }

        public void Dispose() => Interlocked.Exchange(ref slot, null)?.Remove(presenter);
    }
}
