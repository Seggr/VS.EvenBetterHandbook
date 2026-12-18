using System;

namespace EvenBetterHandbook.Core;

/// <summary>
/// What a handbook window searched: the text (empty: browse), the tab code (null: Everything), the category filter code (null: none) and
/// the search scope code (null: not known / default). Strings compare ordinally.
/// </summary>
public readonly record struct HandbookSearchState(string Query, string? Tab, string? Category, string? Scope)
{
    /// <summary>Whether <paramref name="other"/> has the same tab, category and scope (only the text may differ).</summary>
    public bool SameFilters(HandbookSearchState other)
        => string.Equals(Tab, other.Tab, StringComparison.Ordinal)
            && string.Equals(Category, other.Category, StringComparison.Ordinal)
            && string.Equals(Scope, other.Scope, StringComparison.Ordinal);
}

/// <summary>
/// When to raise the public API's <c>SearchChanged</c> event (pure, main thread): once per executed search whose state differs from the
/// last one raised, with the typing debounced. A search that only changed the text (the same tab, category and scope as the last raised
/// or pending one) is held for <see cref="DebounceMs"/> and raised by <see cref="Poll"/> once no newer text arrived in that time, so typing
/// "copper" raises once, not six times; any other change (a tab, category or scope, the first search, a search opened by a link or the
/// API: <c>immediate</c>) is raised at once and replaces a pending one. A search equal to the last raised one raises nothing and drops a
/// pending one (the user typed and deleted again).
/// </summary>
public sealed class HandbookSearchNotifier
{
    private HandbookSearchState? lastRaised;
    private HandbookSearchState? pending;
    private long dueMs;

    /// <summary>A notifier holding typed text for <paramref name="debounceMs"/> (negative values count as 0).</summary>
    public HandbookSearchNotifier(long debounceMs) => DebounceMs = Math.Max(0, debounceMs);

    /// <summary>How long a text-only change is held before it is raised.</summary>
    public long DebounceMs { get; }

    /// <summary>The last state raised, if any.</summary>
    public HandbookSearchState? LastRaised => lastRaised;

    /// <summary>The state waiting for the debounce, if any.</summary>
    public HandbookSearchState? Pending => pending;

    /// <summary>
    /// An executed search at <paramref name="nowMs"/>: returns the state to raise now, or null (unchanged, or held for the debounce).
    /// <paramref name="immediate"/> skips the debounce.
    /// </summary>
    public HandbookSearchState? Observe(HandbookSearchState state, long nowMs, bool immediate = false)
    {
        state = state with { Query = state.Query ?? "" };
        if (lastRaised is { } last && last == state)
        {
            pending = null;
            return null;
        }
        HandbookSearchState? reference = pending ?? lastRaised;
        bool typing = !immediate && DebounceMs > 0 && reference is { } r && r.SameFilters(state);
        if (typing)
        {
            pending = state;
            dueMs = nowMs + DebounceMs;
            return null;
        }
        pending = null;
        lastRaised = state;
        return state;
    }

    /// <summary>The pending state, once its debounce elapsed at <paramref name="nowMs"/> (it becomes the last raised); else null.</summary>
    public HandbookSearchState? Poll(long nowMs)
    {
        if (pending is not { } state || nowMs < dueMs)
        {
            return null;
        }
        pending = null;
        lastRaised = state;
        return state;
    }

    /// <summary>Forgets the last raised and the pending state (a new world session).</summary>
    public void Reset()
    {
        lastRaised = null;
        pending = null;
        dueMs = 0;
    }
}
