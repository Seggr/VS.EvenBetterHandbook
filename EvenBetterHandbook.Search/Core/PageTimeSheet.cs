using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.Core;

/// <summary>What one kind of work took while a page was built.</summary>
/// <param name="Part">The part of the page it was done for (a section of the page builder).</param>
/// <param name="Owner">Whose code it was; empty: the game's (with whatever no one else is named for).</param>
/// <param name="Ticks">The time in it, without the time in other entries that ran inside it.</param>
/// <param name="Calls">How often it was called.</param>
public readonly record struct PageTimeEntry(string Part, string Owner, long Ticks, int Calls);

/// <summary>
/// Splits the time of one page among parts and owners (pure; the caller brings the clock). Every moment counts once, for the innermost work
/// that is running. Work that was left by an exception does no harm: leaving anything around it ends it too.
/// </summary>
public sealed class PageTimeSheet
{
    private readonly record struct Key(string Part, string Owner);

    private readonly Dictionary<Key, (long Ticks, int Calls)> spent = new();
    private readonly List<Key> running = new();
    private Key root = new("", "");
    private long mark;

    /// <summary>Starts over; <paramref name="part"/> is what counts while nothing else runs.</summary>
    public void Start(string part, long now)
    {
        spent.Clear();
        running.Clear();
        root = new Key(part, "");
        mark = now;
    }

    /// <summary><paramref name="part"/> is what counts from <paramref name="now"/> on while nothing else runs.</summary>
    public void Rest(string part, long now)
    {
        Spend(now);
        root = new Key(part, "");
    }

    /// <summary>A part of the page starts. Returns what <see cref="Leave"/> takes.</summary>
    public int EnterPart(string part, long now) => Enter(new Key(part, ""), now);

    /// <summary>Code of <paramref name="owner"/> starts, for the part that is running. Returns what <see cref="Leave"/> takes.</summary>
    public int EnterOwner(string owner, long now) => Enter(new Key(Now.Part, owner), now);

    /// <summary>What was entered as <paramref name="entered"/> is over, and everything in it.</summary>
    public void Leave(int entered, long now)
    {
        if (entered < 1 || entered > running.Count)
        {
            return;
        }
        Spend(now);
        running.RemoveRange(entered - 1, running.Count - entered + 1);
    }

    /// <summary>Everything is over. The entries, longest first.</summary>
    public IReadOnlyList<PageTimeEntry> End(long now)
    {
        Spend(now);
        running.Clear();
        return spent.Select(s => new PageTimeEntry(s.Key.Part, s.Key.Owner, s.Value.Ticks, s.Value.Calls))
            .OrderByDescending(e => e.Ticks).ThenBy(e => e.Part, StringComparer.Ordinal).ThenBy(e => e.Owner, StringComparer.Ordinal).ToList();
    }

    private Key Now => running.Count > 0 ? running[^1] : root;

    private int Enter(Key key, long now)
    {
        Spend(now);
        running.Add(key);
        (long ticks, int calls) = spent.GetValueOrDefault(key);
        spent[key] = (ticks, calls + 1);
        return running.Count;
    }

    private void Spend(long now)
    {
        Key key = Now;
        (long ticks, int calls) = spent.GetValueOrDefault(key);
        spent[key] = (ticks + Math.Max(0, now - mark), calls);
        mark = now;
    }
}
