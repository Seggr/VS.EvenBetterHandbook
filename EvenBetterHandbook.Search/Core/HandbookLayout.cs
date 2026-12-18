using System;

namespace EvenBetterHandbook.Core;

/// <summary>An axis-aligned rectangle in unscaled GUI units (dialog-relative).</summary>
public readonly record struct HandbookRect(float X, float Y, float Width, float Height)
{
    /// <summary>X + Width.</summary>
    public float Right => X + Width;

    /// <summary>Y + Height.</summary>
    public float Bottom => Y + Height;
}

/// <summary>
/// Geometry of EvenBetterHandbook's own handbook window (overview and detail page share one frame, so switching does not jump). The
/// LAYOUT mirrors the BetterUIX handbook window (BetterUIX.Controls <c>UixHandbookLayout</c>): a category nav column inside the window
/// with the Pause game switch under it; the main area holds the search row (search box with the search options button inside its right
/// end, the category dropdown, the result count) and the list well (overview) or the page header row (Bookmark switch on the right)
/// and the page well (detail, same place and size as the list well); the buttons sit in one row at the bottom; the index status line
/// sits in the title bar, right-aligned before the title bar's icons. The list and page keep vanilla's 500 px width so page text wraps
/// exactly as in vanilla. Dialog-relative, unscaled.
/// </summary>
/// <param name="Width">Dialog width.</param>
/// <param name="Height">Dialog height.</param>
/// <param name="Nav">The category tabs.</param>
/// <param name="Pause">The Pause game switch (single player only), under the nav.</param>
/// <param name="Search">Overview: the search box (the text input with the search options button inside; BetterUIX's search field).</param>
/// <param name="TitleStatus">Both pages: the index status line in the title bar (single line, right-aligned, ellipsized), from the main
/// area's left edge to <see cref="HandbookLayout.TitleStatusGap"/> before the title bar's menu and close icons; the full title bar
/// height (centre the text in it). Narrow it with <see cref="HandbookLayout.TitleStatusAfter"/> when the dialog title is wider.</param>
/// <param name="ResultCount">Overview: the result count, right of the item category dropdown.</param>
/// <param name="ListWell">Overview: the inset well around the list.</param>
/// <param name="List">Overview: the flat list (= its clip).</param>
/// <param name="ListScrollbar">Overview: the list scrollbar.</param>
/// <param name="Back">Back (both pages).</param>
/// <param name="CloseHandbook">Overview: Close Handbook (right).</param>
/// <param name="Bookmark">Detail: the Bookmark switch, right end of the header row (where the overview's result count ends).</param>
/// <param name="PageWell">Detail: the inset well around the page (= <paramref name="ListWell"/>).</param>
/// <param name="Page">Detail: the page text bounds handed to the page's <c>ComposePage</c> (= its clip).</param>
/// <param name="PageScrollbar">Detail: the page scrollbar.</param>
/// <param name="Overview">Detail: Overview (centred under the main area).</param>
/// <param name="Close">Detail: Close (right).</param>
/// <param name="SearchInput">Overview: the search text input: the whole search box (= <paramref name="Search"/>); its text stops
/// <see cref="HandbookLayout.SearchTextSpacing"/> before its right edge, left of the search options button.</param>
/// <param name="SearchOptions">Overview: the search options icon button (square, inside the search box at its right edge, inset
/// <see cref="HandbookLayout.SearchOptionsInset"/> on the top, right and bottom).</param>
/// <param name="CategoryFilter">Overview: the item category dropdown between the search box and the result count (BetterUIX's
/// <c>CategoryFilter</c>).</param>
public readonly record struct HandbookGeometry(
    float Width,
    float Height,
    HandbookRect Nav,
    HandbookRect Pause,
    HandbookRect Search,
    HandbookRect TitleStatus,
    HandbookRect ResultCount,
    HandbookRect ListWell,
    HandbookRect List,
    HandbookRect ListScrollbar,
    HandbookRect Back,
    HandbookRect CloseHandbook,
    HandbookRect Bookmark,
    HandbookRect PageWell,
    HandbookRect Page,
    HandbookRect PageScrollbar,
    HandbookRect Overview,
    HandbookRect Close,
    HandbookRect SearchInput,
    HandbookRect SearchOptions,
    HandbookRect CategoryFilter);

/// <summary>Pure geometry of EvenBetterHandbook's handbook window (constants mirror BetterUIX's <c>UixHandbookLayout</c>).</summary>
public static class HandbookLayout
{
    /// <summary>Padding between the window edge and its content.</summary>
    public const float Padding = 10f;

    /// <summary>Vanilla's dialog title bar height (<c>GuiStyle.TitleBarHeight</c>).</summary>
    public const float VanillaTitleBarHeight = 31f;

    /// <summary>Gap between the title bar and the first content row.</summary>
    public const float ContentGap = 6f;

    /// <summary>Padding inside a list / page well.</summary>
    public const float InsetPadding = 4f;

    /// <summary>Width of the category nav column.</summary>
    public const float NavWidth = 180f;

    /// <summary>Gap between the nav column and the main area.</summary>
    public const float NavGap = 12f;

    /// <summary>Width of the flat list and of the page text (vanilla 500).</summary>
    public const float ListWidth = 500f;

    /// <summary>Vanilla's default <c>listHeight</c>.</summary>
    public const float DefaultListHeight = 500f;

    /// <summary>Upper bound of the list height.</summary>
    public const float MaxListHeight = 4096f;

    /// <summary>Width of the search field.</summary>
    public const float SearchWidth = 230f;

    /// <summary>
    /// Width of the icons at the right end of vanilla's title bar (<c>GuiElementDialogTitleBar</c>: the menu icon's left edge is
    /// 15 (close icon) + 17 (menu icon) + 20 from the right edge).
    /// </summary>
    public const float TitleBarIconsWidth = 52f;

    /// <summary>X of vanilla's dialog title text (<c>GuiStyle.ElementToDialogPadding</c>).</summary>
    public const float TitleTextX = 20f;

    /// <summary>Gap between the title bar status line and its neighbours (the title text, the title bar icons).</summary>
    public const float TitleStatusGap = 8f;

    /// <summary>Gap between the search box and the item category dropdown (BetterUIX <c>CategoryGap</c>).</summary>
    public const float CategoryGap = 8f;

    /// <summary>Width of the item category dropdown (BetterUIX <c>CategoryWidth</c>).</summary>
    public const float CategoryWidth = 180f;

    /// <summary>Inset of the search options button inside the search box (top, right and bottom).</summary>
    public const float SearchOptionsInset = 3f;

    /// <summary>Gap between the search row and the list well.</summary>
    public const float SearchGap = 8f;

    /// <summary>Gap between the item category dropdown and the result count.</summary>
    public const float ResultGap = 12f;

    /// <summary>Gap between a well and its scrollbar.</summary>
    public const float ScrollbarGap = 4f;

    /// <summary>Width of a scrollbar.</summary>
    public const float ScrollbarWidth = 14f;

    /// <summary>Gap between the main area and the button row.</summary>
    public const float ButtonRowGap = 10f;

    /// <summary>Back button width.</summary>
    public const float BackWidth = 110f;

    /// <summary>Close Handbook button width.</summary>
    public const float CloseHandbookWidth = 150f;

    /// <summary>Overview button width.</summary>
    public const float OverviewWidth = 130f;

    /// <summary>Close button width (detail page).</summary>
    public const float CloseWidth = 110f;

    /// <summary>Bookmark switch width (detail page header).</summary>
    public const float BookmarkWidth = 150f;

    /// <summary>Default control (button / text input) height.</summary>
    public const float DefaultControlHeight = 30f;

    /// <summary>
    /// Both pages' geometry for a control height, the list height and the title bar height. NaN, infinite or negative sizes count as 0;
    /// the list height is capped at <see cref="MaxListHeight"/>.
    /// </summary>
    public static HandbookGeometry Compute(float controlHeight = DefaultControlHeight, float listHeight = DefaultListHeight,
        float titleBarHeight = VanillaTitleBarHeight)
    {
        float ch = Size(controlHeight);
        float lh = Math.Min(Size(listHeight), MaxListHeight);
        float top = Size(titleBarHeight) + ContentGap;
        float mainX = Padding + NavWidth + NavGap;
        float wellW = ListWidth + 2f * InsetPadding;
        float mainW = wellW + ScrollbarGap + ScrollbarWidth;
        float wellH = lh + 2f * InsetPadding;
        float mainH = ch + SearchGap + wellH;
        float wellY = top + ch + SearchGap;
        float by = top + mainH + ButtonRowGap;
        float scrollX = mainX + wellW + ScrollbarGap;
        float mainRight = mainX + mainW;
        float categoryX = mainX + SearchWidth + CategoryGap;
        float countX = categoryX + CategoryWidth + ResultGap;
        float width = mainRight + Padding;
        float titleBar = Size(titleBarHeight);
        float statusW = Math.Max(0f, width - TitleBarIconsWidth - TitleStatusGap - mainX);
        float inset = Math.Min(SearchOptionsInset, ch / 2f);
        float optionsW = Math.Min(Math.Max(0f, ch - 2f * inset), Math.Max(0f, SearchWidth - inset));
        return new HandbookGeometry(
            Width: width,
            Height: by + ch + Padding,
            Nav: new HandbookRect(Padding, top, NavWidth, mainH),
            Pause: new HandbookRect(Padding, by, NavWidth, ch),
            Search: new HandbookRect(mainX, top, SearchWidth, ch),
            TitleStatus: new HandbookRect(mainX, 0f, statusW, titleBar),
            ResultCount: new HandbookRect(countX, top, Math.Max(0f, mainRight - countX), ch),
            ListWell: new HandbookRect(mainX, wellY, wellW, wellH),
            List: new HandbookRect(mainX + InsetPadding, wellY + InsetPadding, ListWidth, lh),
            ListScrollbar: new HandbookRect(scrollX, wellY, ScrollbarWidth, wellH),
            Back: new HandbookRect(mainX, by, BackWidth, ch),
            CloseHandbook: new HandbookRect(mainRight - CloseHandbookWidth, by, CloseHandbookWidth, ch),
            Bookmark: new HandbookRect(mainRight - BookmarkWidth, top, BookmarkWidth, ch),
            PageWell: new HandbookRect(mainX, wellY, wellW, wellH),
            Page: new HandbookRect(mainX + InsetPadding, wellY + InsetPadding, ListWidth, lh),
            PageScrollbar: new HandbookRect(scrollX, wellY, ScrollbarWidth, wellH),
            Overview: new HandbookRect(mainX + (mainW - OverviewWidth) / 2f, by, OverviewWidth, ch),
            Close: new HandbookRect(mainRight - CloseWidth, by, CloseWidth, ch),
            SearchInput: new HandbookRect(mainX, top, SearchWidth, ch),
            SearchOptions: new HandbookRect(mainX + SearchWidth - inset - optionsW, top + inset, optionsW, optionsW),
            CategoryFilter: new HandbookRect(categoryX, top, CategoryWidth, ch));
    }

    /// <summary>
    /// How far the search text stops before the search input's right edge: the search options button and its inset
    /// (<c>SearchInput.Right - SearchOptions.X</c>, at least 0), so typed text never runs under the button.
    /// </summary>
    public static float SearchTextSpacing(HandbookGeometry g) => Math.Max(0f, g.SearchInput.Right - g.SearchOptions.X);

    /// <summary>
    /// The bounds of the search options list (a vanilla list menu, which draws its open list right BELOW its bounds): the search box's
    /// row, <paramref name="width"/> wide (at least 0), right-aligned to the box. So the open list starts at the search box's bottom edge
    /// and never covers the search input; the bounds themselves take no clicks while the list is closed.
    /// </summary>
    public static HandbookRect SearchOptionsMenu(HandbookGeometry g, float width)
    {
        float w = Math.Max(0f, width);
        return new HandbookRect(g.SearchInput.Right - w, g.SearchInput.Y, w, g.SearchInput.Height);
    }

    /// <summary>
    /// The title bar status rect <paramref name="titleStatus"/> narrowed so it starts <see cref="TitleStatusGap"/> after the dialog
    /// title text (<see cref="TitleTextX"/> + <paramref name="titleTextWidth"/>, unscaled) when that ends further right; unchanged
    /// otherwise. The right edge stays; the width never goes below 0. NaN, infinite or negative widths count as 0.
    /// </summary>
    public static HandbookRect TitleStatusAfter(HandbookRect titleStatus, float titleTextWidth)
    {
        float start = TitleTextX + Size(titleTextWidth) + TitleStatusGap;
        if (start <= titleStatus.X)
        {
            return titleStatus;
        }
        float right = titleStatus.Right;
        return titleStatus with { X = Math.Min(start, right), Width = Math.Max(0f, right - start) };
    }

    /// <summary>
    /// The page scroll position vanilla opens a detail page at when it has no remembered position: none for a page that fits, else the
    /// relative position of the search text times 0.98 of the page height (vanilla quirk). <paramref name="searchTextPosRel"/> is only
    /// called when needed.
    /// </summary>
    public static float InitialPageScroll(float rememberedPosY, float pageHeight, float visibleHeight, Func<float> searchTextPosRel)
    {
        ArgumentNullException.ThrowIfNull(searchTextPosRel);
        if (rememberedPosY != 0f)
        {
            return rememberedPosY;
        }
        if (!(pageHeight > visibleHeight))
        {
            return 0f;
        }
        float rel = searchTextPosRel();
        return float.IsFinite(rel) ? Math.Max(0f, rel * 0.98f * pageHeight) : 0f;
    }

    private static float Size(float v) => float.IsFinite(v) && v > 0f ? v : 0f;
}
