using System;
using EvenBetterHandbook.Core;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// The public API's contract 3 events (<c>HandbookApi.PageOpened</c>, <c>SearchChanged</c>, <c>Ready</c>, <c>BookmarksChanged</c>):
/// subscriptions and raising. Raised on the main thread; a handler that throws is logged once per handler method per game session
/// (Warning naming its mod) and the other handlers still run. Cleared with every other registration when the game session ends
/// (<see cref="HandbookExtensions.Clear"/>), together with the contract 1 <c>Changed</c> event.
/// <para>
/// Presenter routing: while EvenBetterHandbook calls a skin presenter for an open it routes (<see cref="BeginRouting"/>), the presenter's
/// own <c>NotifyPageOpened</c> / <c>NotifySearchChanged</c> calls are raised as usual and remembered; when the presenter did not report
/// the open itself, EvenBetterHandbook raises it afterwards from what it asked for (<see cref="EndRouting"/>). So each open is raised once
/// whether or not the skin reports its own navigation.
/// </para>
/// </summary>
internal static class HandbookEvents
{
    /// <summary>How long typed text is held before <c>SearchChanged</c> is raised for it (<see cref="HandbookSearchNotifier"/>).</summary>
    public const long SearchDebounceMs = 400;

    private static readonly object Gate = new();
    private static Action<string>? pageOpened;
    private static Action<string, string?, string?, string?>? searchChanged;
    private static Action? ready;
    private static Action<string, bool>? bookmarksChanged;
    private static readonly HandbookOnceLog Failures = new();
    private static readonly HandbookSearchNotifier Notifier = new(SearchDebounceMs);

    private static int routing;
    private static bool routedPageReported;
    private static bool routedSearchReported;

    public static event Action<string>? PageOpened
    {
        add { lock (Gate) { pageOpened += value; } }
        remove { lock (Gate) { pageOpened -= value; } }
    }

    public static event Action<string, string?, string?, string?>? SearchChanged
    {
        add { lock (Gate) { searchChanged += value; } }
        remove { lock (Gate) { searchChanged -= value; } }
    }

    public static event Action? Ready
    {
        add { lock (Gate) { ready += value; } }
        remove { lock (Gate) { ready -= value; } }
    }

    public static event Action<string, bool>? BookmarksChanged
    {
        add { lock (Gate) { bookmarksChanged += value; } }
        remove { lock (Gate) { bookmarksChanged -= value; } }
    }

    // ---------- raising ----------

    /// <summary>A page was shown (<paramref name="pageCode"/>). Main thread.</summary>
    public static void RaisePageOpened(string? pageCode)
    {
        if (string.IsNullOrEmpty(pageCode))
        {
            return;
        }
        if (routing > 0)
        {
            routedPageReported = true;
        }
        Action<string>? handlers;
        lock (Gate)
        {
            handlers = pageOpened;
        }
        Invoke(handlers, d => ((Action<string>)d)(pageCode), "PageOpened");
    }

    /// <summary>
    /// A search was executed with <paramref name="state"/> at <paramref name="nowMs"/> (typing is debounced, see
    /// <see cref="HandbookSearchNotifier"/>; <paramref name="immediate"/> skips that). Main thread.
    /// </summary>
    public static void ObserveSearch(HandbookSearchState state, long nowMs, bool immediate = false)
    {
        if (routing > 0)
        {
            routedSearchReported = true;
        }
        if (Notifier.Observe(state, nowMs, immediate) is { } raise)
        {
            RaiseSearchChanged(raise);
        }
    }

    /// <summary>Raises a debounced search whose time came. Main thread, every frame (cheap).</summary>
    public static void PollSearch(long nowMs)
    {
        if (Notifier.Poll(nowMs) is { } raise)
        {
            RaiseSearchChanged(raise);
        }
    }

    private static void RaiseSearchChanged(HandbookSearchState state)
    {
        Action<string, string?, string?, string?>? handlers;
        lock (Gate)
        {
            handlers = searchChanged;
        }
        Invoke(handlers, d => ((Action<string, string?, string?, string?>)d)(state.Query, state.Tab, state.Category, state.Scope), "SearchChanged");
    }

    /// <summary>The build finished (also after a rebuild). Main thread.</summary>
    public static void RaiseReady()
    {
        Action? handlers;
        lock (Gate)
        {
            handlers = ready;
        }
        Invoke(handlers, d => ((Action)d)(), "Ready");
    }

    /// <summary>A bookmark was added or removed. Main thread.</summary>
    public static void RaiseBookmarksChanged(string pageCode, bool bookmarked)
    {
        Action<string, bool>? handlers;
        lock (Gate)
        {
            handlers = bookmarksChanged;
        }
        Invoke(handlers, d => ((Action<string, bool>)d)(pageCode, bookmarked), "BookmarksChanged");
    }

    // ---------- presenter routing ----------

    /// <summary>EvenBetterHandbook starts calling a presenter for an open it routes (nesting allowed). Pair with <see cref="EndRouting"/>.</summary>
    public static void BeginRouting()
    {
        if (routing++ == 0)
        {
            routedPageReported = false;
            routedSearchReported = false;
        }
    }

    /// <summary>
    /// The routed call ended: returns which events the presenter reported itself during the outermost call (inner calls report false:
    /// the outermost one decides).
    /// </summary>
    public static (bool PageReported, bool SearchReported) EndRouting()
    {
        if (routing == 0 || --routing > 0)
        {
            return (true, true);
        }
        return (routedPageReported, routedSearchReported);
    }

    // ---------- lifetime ----------

    /// <summary>A new world session: the last search state is forgotten (the first search of the new world is raised).</summary>
    public static void ResetSearch() => Notifier.Reset();

    /// <summary>Drops every subscription (end of the game session).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            pageOpened = null;
            searchChanged = null;
            ready = null;
            bookmarksChanged = null;
        }
        Notifier.Reset();
        Failures.Clear();
        routing = 0;
    }

    private static void Invoke(Delegate? handlers, Action<Delegate> call, string name)
    {
        if (handlers is null)
        {
            return;
        }
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try
            {
                call(d);
            }
            catch (Exception ex)
            {
                string method = (d.Method.DeclaringType?.FullName ?? "?") + "." + d.Method.Name;
                if (Failures.First(name + "|" + method))
                {
                    ILogger? logger = HandbookRuntime.Current?.Logger;
                    logger?.Warning("[EvenBetterHandbook] a handbook {0} handler of {1} ({2}) failed (further failures of it this session are not logged): {3}",
                        name, HandbookRuntime.Current?.DescribeOwner(d.Method) ?? "?", method, ex);
                }
            }
        }
    }
}
