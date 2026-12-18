using System;
using System.Collections.Generic;
using System.Threading;

namespace EvenBetterHandbook.Core;

/// <summary>One registration of a <see cref="HandbookRegistry{T}"/>: the registering mod and what it registered.</summary>
/// <param name="Owner">The registering mod's id ("?" when it gave none).</param>
/// <param name="Value">What it registered (a callback, a page's keywords, ...).</param>
/// <typeparam name="T">The registered value's type.</typeparam>
public sealed record HandbookRegistration<T>(string Owner, T Value);

/// <summary>
/// The registrations of one public API extension point (keyword providers, search exclusions, ...), pure and thread-safe. Every
/// <see cref="Register"/> call is a registration of its own (also for an equal value): disposing its result removes exactly that one
/// (idempotent). <see cref="Snapshot"/> is the registrations in registration order, cached until the next change, so iterating it per
/// page costs nothing extra. The constructor's <c>changed</c> callback is told about every registration added or removed (not about
/// <see cref="Clear"/>, the end of the game session), outside the lock, on the thread that made the change.
/// </summary>
/// <typeparam name="T">The registered value's type.</typeparam>
public sealed class HandbookRegistry<T>
{
    private readonly object gate = new();
    private readonly List<HandbookRegistration<T>> entries = new();
    private readonly Action<HandbookRegistration<T>, bool>? changed;
    private HandbookRegistration<T>[]? snapshot;
    private long revision;

    /// <summary>A registry; <paramref name="changed"/>(registration, added) is called after each registration and removal.</summary>
    public HandbookRegistry(Action<HandbookRegistration<T>, bool>? changed = null) => this.changed = changed;

    /// <summary>Increments on every registration, removal and (non-empty) <see cref="Clear"/>.</summary>
    public long Revision => Interlocked.Read(ref revision);

    /// <summary>The number of registrations.</summary>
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

    /// <summary>The registrations in registration order (a shared array: do not change it). Empty when there are none.</summary>
    public IReadOnlyList<HandbookRegistration<T>> Snapshot
    {
        get
        {
            lock (gate)
            {
                return snapshot ??= entries.ToArray();
            }
        }
    }

    /// <summary>
    /// Registers <paramref name="value"/> for <paramref name="owner"/> (null / empty / whitespace owner: "?"). Dispose the result to remove
    /// exactly this registration (idempotent; a removal after <see cref="Clear"/> does nothing).
    /// </summary>
    public IDisposable Register(string? owner, T value)
    {
        var entry = new HandbookRegistration<T>(string.IsNullOrWhiteSpace(owner) ? "?" : owner.Trim(), value);
        lock (gate)
        {
            entries.Add(entry);
            snapshot = null;
            Interlocked.Increment(ref revision);
        }
        changed?.Invoke(entry, true);
        return new Token(this, entry);
    }

    /// <summary>Removes every registration without telling <c>changed</c> (end of the game session).</summary>
    public void Clear()
    {
        lock (gate)
        {
            if (entries.Count == 0)
            {
                return;
            }
            entries.Clear();
            snapshot = null;
            Interlocked.Increment(ref revision);
        }
    }

    private void Remove(HandbookRegistration<T> entry)
    {
        lock (gate)
        {
            int at = entries.FindIndex(e => ReferenceEquals(e, entry));
            if (at < 0)
            {
                return;
            }
            entries.RemoveAt(at);
            snapshot = null;
            Interlocked.Increment(ref revision);
        }
        changed?.Invoke(entry, false);
    }

    private sealed class Token : IDisposable
    {
        private HandbookRegistry<T>? registry;
        private readonly HandbookRegistration<T> entry;

        public Token(HandbookRegistry<T> registry, HandbookRegistration<T> entry)
        {
            this.registry = registry;
            this.entry = entry;
        }

        public void Dispose() => Interlocked.Exchange(ref registry, null)?.Remove(entry);
    }
}
