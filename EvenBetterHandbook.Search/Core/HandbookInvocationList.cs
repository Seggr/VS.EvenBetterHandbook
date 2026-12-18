using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Edits of an event's invocation list that keep every other subscriber's position (pure; works on any list, e.g. the
/// <see cref="Delegate"/>[] of <see cref="Delegate.GetInvocationList"/>). EvenBetterHandbook puts its own handler into the slot of
/// vanilla's handbook LevelFinalize handler, so subscribers after vanilla's (that rely on what vanilla's handler did) still run after
/// it, and puts vanilla's handler back into that same slot when it steps aside.
/// </summary>
public static class HandbookInvocationList
{
    /// <summary>Index of the first item <paramref name="match"/> accepts, or -1 (also for a null list).</summary>
    public static int IndexOf<T>(IReadOnlyList<T>? list, Func<T, bool> match)
    {
        if (list is null)
        {
            return -1;
        }
        for (int i = 0; i < list.Count; i++)
        {
            if (match(list[i]))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// A copy of <paramref name="list"/> with the first item <paramref name="match"/> accepts replaced by
    /// <paramref name="replacement"/> (every other item keeps its position), and that item's <paramref name="index"/>. Null (index -1)
    /// when no item matches. Never changes <paramref name="list"/>.
    /// </summary>
    public static T[]? ReplaceFirst<T>(IReadOnlyList<T>? list, Func<T, bool> match, T replacement, out int index)
    {
        index = IndexOf(list, match);
        if (index < 0)
        {
            return null;
        }
        var copy = new T[list!.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = i == index ? replacement : list[i];
        }
        return copy;
    }

    /// <summary>
    /// Whether a replacement took effect: no item of <paramref name="list"/> is accepted by <paramref name="isOld"/> any more and the
    /// item at <paramref name="index"/> is accepted by <paramref name="isNew"/>. False for a null list or an index out of range.
    /// </summary>
    public static bool IsReplacedAt<T>(IReadOnlyList<T>? list, int index, Func<T, bool> isOld, Func<T, bool> isNew)
        => list is not null
            && index >= 0
            && index < list.Count
            && IndexOf(list, isOld) < 0
            && isNew(list[index]);
}

/// <summary>
/// The result of a step that more than one caller may start in one round but that must run only once per round (pure, thread-safe):
/// the first <see cref="TryClaim"/> wins, the winner stores its result with <see cref="Complete"/> (or gives the claim back with
/// <see cref="Reset"/> when it failed), and the consumer <see cref="Take"/>s the result, which also opens the next round.
/// </summary>
/// <typeparam name="T">The step's result.</typeparam>
public sealed class HandbookOncePerRound<T> where T : class
{
    private readonly object gate = new();
    private bool claimed;
    private T? value;

    /// <summary>Whether this round's step was claimed (running or done, not taken yet).</summary>
    public bool Claimed
    {
        get
        {
            lock (gate)
            {
                return claimed;
            }
        }
    }

    /// <summary>Whether this round's result is waiting to be taken.</summary>
    public bool HasResult
    {
        get
        {
            lock (gate)
            {
                return value is not null;
            }
        }
    }

    /// <summary>True for the first caller of the round (it runs the step); false once the round was claimed.</summary>
    public bool TryClaim()
    {
        lock (gate)
        {
            if (claimed)
            {
                return false;
            }
            claimed = true;
            return true;
        }
    }

    /// <summary>Stores the claimed step's result (the round stays claimed until <see cref="Take"/> or <see cref="Reset"/>).</summary>
    public void Complete(T result)
    {
        lock (gate)
        {
            claimed = true;
            value = result;
        }
    }

    /// <summary>The round's result (null when the step did not run or failed); opens the next round.</summary>
    public T? Take()
    {
        lock (gate)
        {
            T? result = value;
            value = null;
            claimed = false;
            return result;
        }
    }

    /// <summary>Drops the round's claim and result (a failed step, or the result is no longer wanted).</summary>
    public void Reset()
    {
        lock (gate)
        {
            value = null;
            claimed = false;
        }
    }
}
