using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Search;

/// <summary>
/// One step of the handbook's browse history: a page (by page code) or a search (vanilla <c>BrowseHistoryElement</c>, which holds
/// the page object; the page code is the stable handle here). <see cref="PosY"/> is the remembered scroll position of a page.
/// </summary>
public sealed class HandbookHistoryEntry
{
    /// <summary>A page step.</summary>
    public HandbookHistoryEntry(string pageCode)
    {
        PageCode = pageCode ?? throw new ArgumentNullException(nameof(pageCode));
    }

    private HandbookHistoryEntry(string? pageCode, string? searchText)
    {
        PageCode = pageCode;
        SearchText = searchText;
    }

    /// <summary>A search step (vanilla <c>Search(text)</c>, e.g. a <c>handbooksearch://</c> link).</summary>
    public static HandbookHistoryEntry ForSearch(string searchText)
        => new(null, searchText ?? throw new ArgumentNullException(nameof(searchText)));

    /// <summary>The page shown by this step; null for a search step.</summary>
    public string? PageCode { get; }

    /// <summary>The search text of a search step; null for a page step.</summary>
    public string? SearchText { get; }

    /// <summary>Whether this is a search step (the overview shows while it is on top).</summary>
    public bool IsSearch => SearchText is not null;

    /// <summary>The page's scroll position (0 = not scrolled yet: the page opens at the search text, like vanilla).</summary>
    public float PosY { get; set; }
}

/// <summary>
/// Vanilla's handbook browse history (VS 1.22.7 <c>GuiDialogHandbook.browseHistory</c> and its users), pure:
/// <list type="bullet">
/// <item><see cref="PushPage"/> = <c>OpenDetailPageFor</c>: no push when the same page is already on top.</item>
/// <item><see cref="PushListClick"/> = <c>onLeftClickListElement</c>: always pushes (vanilla does not dedupe list clicks).</item>
/// <item><see cref="PushSearch"/> = <c>Search(text)</c>: no push when the same search is already on top.</item>
/// <item><see cref="Back"/> = <c>OnButtonBack</c>: pops one step; the new top (if any) is shown.</item>
/// <item><see cref="Clear"/> = Overview button, a tab click on the detail page, closing the dialog.</item>
/// </list>
/// The overview shows while the history is empty or a search step is on top (<see cref="ShowsOverview"/>).
/// </summary>
public sealed class HandbookBrowseHistory
{
    private readonly Stack<HandbookHistoryEntry> steps = new();

    /// <summary>Number of steps.</summary>
    public int Count => steps.Count;

    /// <summary>The top step, or null when empty.</summary>
    public HandbookHistoryEntry? Top => steps.Count > 0 ? steps.Peek() : null;

    /// <summary>Vanilla's composer choice: the overview when empty or a search step is on top, else the detail page.</summary>
    public bool ShowsOverview => steps.Count == 0 || steps.Peek().IsSearch;

    /// <summary>Vanilla enables the overview's Back button only when there is something to go back from.</summary>
    public bool CanGoBack => steps.Count > 0;

    /// <summary>
    /// Opens <paramref name="pageCode"/> (vanilla <c>OpenDetailPageFor</c>). Returns false (nothing pushed) when the same page is
    /// already on top; the caller then keeps the current page (vanilla still returns true to its caller).
    /// </summary>
    public bool PushPage(string pageCode)
    {
        ArgumentNullException.ThrowIfNull(pageCode);
        if (steps.Count > 0 && string.Equals(steps.Peek().PageCode, pageCode, StringComparison.Ordinal))
        {
            return false;
        }
        steps.Push(new HandbookHistoryEntry(pageCode));
        return true;
    }

    /// <summary>A click on a list row (vanilla <c>onLeftClickListElement</c>): always pushes.</summary>
    public void PushListClick(string pageCode)
    {
        ArgumentNullException.ThrowIfNull(pageCode);
        steps.Push(new HandbookHistoryEntry(pageCode));
    }

    /// <summary>
    /// A search (vanilla <c>Search(text)</c>): pushes a search step unless the same search is already on top. Returns whether a
    /// step was pushed (vanilla plays the click sound only then).
    /// </summary>
    public bool PushSearch(string searchText)
    {
        ArgumentNullException.ThrowIfNull(searchText);
        if (steps.Count > 0 && string.Equals(steps.Peek().SearchText, searchText, StringComparison.Ordinal))
        {
            return false;
        }
        steps.Push(HandbookHistoryEntry.ForSearch(searchText));
        return true;
    }

    /// <summary>
    /// Vanilla <c>OnButtonBack</c>: pops the top step (nothing when empty) and returns the new top, or null when the history is now
    /// empty (the overview shows with the current search text).
    /// </summary>
    public HandbookHistoryEntry? Back()
    {
        if (steps.Count == 0)
        {
            return null;
        }
        steps.Pop();
        return Top;
    }

    /// <summary>Empties the history.</summary>
    public void Clear() => steps.Clear();
}
