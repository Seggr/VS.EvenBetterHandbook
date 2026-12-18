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
/// Geometry of EvenBetterHandbook's own handbook window (overview and detail page share one frame, so switching does not jump), laid
/// out on one grid: every gap between columns and rows is <see cref="HandbookLayout.Gutter"/>, the window edge
/// <see cref="HandbookLayout.Padding"/>.
/// <list type="bullet">
/// <item>Left column: the category tabs and, in the button row, the Pause game switch, both at the same x and width (the column is as
/// wide as vanilla's vertical tabs draw themselves, <see cref="HandbookLayout.NavColumnWidth"/>).</item>
/// <item>Right column (the main area, <see cref="HandbookLayout.MainWidth"/> wide): the top bar (the search box with the search options
/// button inside its right end, then the item category dropdown; together exactly as wide as the list well plus its scrollbar), the
/// list well (overview) or the page header row (Bookmark switch on the right) and the page well (detail, same place and size as the
/// list well), and the button row whose outer buttons sit on the main area's edges (overview: Back, the result count centred between,
/// Close Handbook; detail: Back, Overview centred, Close).</item>
/// <item>The index status line sits in the title bar, right-aligned before the title bar's icons.</item>
/// </list>
/// The list and page keep vanilla's 500 px width so page text wraps exactly as in vanilla. Dialog-relative, unscaled.
/// </summary>
/// <param name="Width">Dialog width.</param>
/// <param name="Height">Dialog height.</param>
/// <param name="Nav">The category tabs: left column, from the top bar's top to the well's bottom.</param>
/// <param name="Pause">The Pause game switch (single player only): left column, button row; same x and width as <paramref name="Nav"/>.</param>
/// <param name="Search">Overview: the search box (the text input with the search options button inside), from the main area's left
/// edge to <see cref="HandbookLayout.CategoryGap"/> before the item category dropdown.</param>
/// <param name="TitleStatus">Both pages: the index status line in the title bar (single line, right-aligned, ellipsized), from the main
/// area's left edge to <see cref="HandbookLayout.TitleStatusGap"/> before the title bar's icons (<see cref="HandbookLayout.TitleBarRightReserve"/>: vanilla's menu and close icons, or what a skin mod draws there); the full title bar
/// height (centre the text in it). Narrow it with <see cref="HandbookLayout.TitleStatusAfter"/> when the dialog title is wider.</param>
/// <param name="ResultCount">Overview: the result count, in the button row between Back and Close Handbook (centre the text).</param>
/// <param name="ListWell">Overview: the inset well around the list.</param>
/// <param name="List">Overview: the flat list (= its clip).</param>
/// <param name="ListScrollbar">Overview: the list scrollbar (its right edge is the main area's right edge).</param>
/// <param name="Back">Back (both pages): button row, on the main area's left edge.</param>
/// <param name="CloseHandbook">Overview: Close Handbook, button row, on the main area's right edge.</param>
/// <param name="Bookmark">Detail: the Bookmark switch, right end of the header row (where the overview's category dropdown ends).</param>
/// <param name="PageWell">Detail: the inset well around the page (= <paramref name="ListWell"/>).</param>
/// <param name="Page">Detail: the page text bounds handed to the page's <c>ComposePage</c> (= its clip).</param>
/// <param name="PageScrollbar">Detail: the page scrollbar.</param>
/// <param name="Overview">Detail: Overview (centred under the main area).</param>
/// <param name="Close">Detail: Close, button row, on the main area's right edge.</param>
/// <param name="SearchInput">Overview: the search text input: the whole search box (= <paramref name="Search"/>); its text stops
/// <see cref="HandbookLayout.SearchTextSpacing"/> before its right edge, left of the search options button.</param>
/// <param name="SearchOptions">Overview: the search options icon button (square, inside the search box at its right edge, inset
/// <see cref="HandbookLayout.SearchOptionsInset"/> on the top, right and bottom).</param>
/// <param name="CategoryFilter">Overview: the item category dropdown, right end of the top bar (on the main area's right edge).</param>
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

/// <summary>Pure geometry of EvenBetterHandbook's handbook window (the grid is described on <see cref="HandbookGeometry"/>).</summary>
public static class HandbookLayout
{
    /// <summary>Padding between the window edge and its content.</summary>
    public const float Padding = 10f;

    /// <summary>The one gap between neighbouring columns, rows and controls in a row.</summary>
    public const float Gutter = 8f;

    /// <summary>Vanilla's dialog title bar height (<c>GuiStyle.TitleBarHeight</c>).</summary>
    public const float VanillaTitleBarHeight = 31f;

    /// <summary>Gap between the title bar and the first content row (<see cref="Gutter"/>).</summary>
    public const float ContentGap = Gutter;

    /// <summary>Padding inside a list / page well.</summary>
    public const float InsetPadding = 4f;

    /// <summary>Width of the category nav column when it is not measured (see <see cref="NavColumnWidth"/>).</summary>
    public const float NavWidth = 180f;

    /// <summary>Gap between the nav column and the main area (<see cref="Gutter"/>).</summary>
    public const float NavGap = Gutter;

    /// <summary>Width of the flat list and of the page text (vanilla 500).</summary>
    public const float ListWidth = 500f;

    /// <summary>Vanilla's default <c>listHeight</c>.</summary>
    public const float DefaultListHeight = 500f;

    /// <summary>Upper bound of the list height.</summary>
    public const float MaxListHeight = 4096f;

    /// <summary>Gap between a well and its scrollbar.</summary>
    public const float ScrollbarGap = 4f;

    /// <summary>Width of a scrollbar.</summary>
    public const float ScrollbarWidth = 14f;

    /// <summary>Width of the main area: the list well (the list and its inset padding), the scrollbar gap and the scrollbar.</summary>
    public const float MainWidth = ListWidth + 2f * InsetPadding + ScrollbarGap + ScrollbarWidth;

    /// <summary>Gap between the search box and the item category dropdown (<see cref="Gutter"/>).</summary>
    public const float CategoryGap = Gutter;

    /// <summary>Width of the item category dropdown (BetterUIX <c>CategoryWidth</c>).</summary>
    public const float CategoryWidth = 180f;

    /// <summary>Width of the search box: the rest of the top bar left of the item category dropdown.</summary>
    public const float SearchWidth = MainWidth - CategoryGap - CategoryWidth;

    /// <summary>
    /// Width of the icons at the right end of vanilla's title bar (<c>GuiElementDialogTitleBar</c>: the menu icon's left edge is
    /// 15 (close icon) + 17 (menu icon) + 20 from the right edge).
    /// </summary>
    public const float TitleBarIconsWidth = 52f;

    /// <summary>
    /// The width the title bar keeps free at its right end (unscaled): <paramref name="reported"/> (what a skin mod draws there, e.g.
    /// BetterUIX's inline Movable label and switch, from its <c>betteruix:title-bar-reserve</c> query), never less than vanilla's icons
    /// (<see cref="TitleBarIconsWidth"/>, also for NaN, infinite, negative or 0 = nothing reported).
    /// </summary>
    public static float TitleBarRightReserve(float reported) => Math.Max(TitleBarIconsWidth, Size(reported));

    /// <summary>X of vanilla's dialog title text (<c>GuiStyle.ElementToDialogPadding</c>).</summary>
    public const float TitleTextX = 20f;

    /// <summary>Gap between the title bar status line and its neighbours (the title text, the title bar icons): two gutters.</summary>
    public const float TitleStatusGap = 2f * Gutter;

    /// <summary>Inset of the search options button inside the search box (top, right and bottom).</summary>
    public const float SearchOptionsInset = 3f;

    /// <summary>Gap between the top bar and the list well (<see cref="Gutter"/>).</summary>
    public const float SearchGap = Gutter;

    /// <summary>Gap between the result count and the buttons left and right of it (<see cref="Gutter"/>).</summary>
    public const float ResultGap = Gutter;

    /// <summary>Gap between the main area and the button row (<see cref="Gutter"/>).</summary>
    public const float ButtonRowGap = Gutter;

    /// <summary>Width of every button in the button row (one size, so the row reads as one).</summary>
    public const float ButtonWidth = 150f;

    /// <summary>Back button width (<see cref="ButtonWidth"/>).</summary>
    public const float BackWidth = ButtonWidth;

    /// <summary>Close Handbook button width (<see cref="ButtonWidth"/>).</summary>
    public const float CloseHandbookWidth = ButtonWidth;

    /// <summary>Overview button width (<see cref="ButtonWidth"/>).</summary>
    public const float OverviewWidth = ButtonWidth;

    /// <summary>Close button width, detail page (<see cref="ButtonWidth"/>).</summary>
    public const float CloseWidth = ButtonWidth;

    /// <summary>Bookmark switch width (detail page header).</summary>
    public const float BookmarkWidth = 150f;

    /// <summary>Default control (button / text input) height.</summary>
    public const float DefaultControlHeight = 30f;

    /// <summary>Vanilla's vertical tab text padding (<c>GuiElementVerticalTabs.unscaledTabPadding</c>), left and right of a name.</summary>
    public const float TabTextPadding = 3f;

    /// <summary>Room left and right of a switch's text in the nav column (the Pause game switch).</summary>
    public const float SwitchTextPadding = 10f;

    /// <summary>
    /// Both pages' geometry for a control height, the list height, the title bar height, the nav column width
    /// (<see cref="NavColumnWidth"/>; <see cref="NavWidth"/> when not measured) and the width the title bar's right end keeps free
    /// (<see cref="TitleBarRightReserve"/>). NaN, infinite or negative sizes count as 0; the list height is capped at
    /// <see cref="MaxListHeight"/>.
    /// </summary>
    public static HandbookGeometry Compute(float controlHeight = DefaultControlHeight, float listHeight = DefaultListHeight,
        float titleBarHeight = VanillaTitleBarHeight, float navWidth = NavWidth, float titleBarReserve = TitleBarIconsWidth)
    {
        float ch = Size(controlHeight);
        float lh = Math.Min(Size(listHeight), MaxListHeight);
        float nw = Size(navWidth);
        float titleBar = Size(titleBarHeight);
        float top = titleBar + ContentGap;

        // Columns: nav, gutter, main area.
        float mainX = Padding + nw + NavGap;
        float mainRight = mainX + MainWidth;
        float width = mainRight + Padding;

        // Rows: top bar, well, button row.
        float wellW = ListWidth + 2f * InsetPadding;
        float wellH = lh + 2f * InsetPadding;
        float wellY = top + ch + SearchGap;
        float by = wellY + wellH + ButtonRowGap;
        float scrollX = mainX + wellW + ScrollbarGap;

        // Top bar: the search box, then the item category dropdown on the main area's right edge.
        float categoryX = mainRight - CategoryWidth;
        var search = new HandbookRect(mainX, top, Math.Max(0f, categoryX - CategoryGap - mainX), ch);
        float inset = Math.Min(SearchOptionsInset, ch / 2f);
        float optionsW = Math.Min(Math.Max(0f, ch - 2f * inset), Math.Max(0f, search.Width - inset));

        // Button row: the outer buttons on the main area's edges; the result count fills the room between them.
        var back = new HandbookRect(mainX, by, BackWidth, ch);
        var closeHandbook = new HandbookRect(mainRight - CloseHandbookWidth, by, CloseHandbookWidth, ch);
        float countX = back.Right + ResultGap;

        float statusW = Math.Max(0f, width - TitleBarRightReserve(titleBarReserve) - TitleStatusGap - mainX);
        return new HandbookGeometry(
            Width: width,
            Height: by + ch + Padding,
            Nav: new HandbookRect(Padding, top, nw, wellY + wellH - top),
            Pause: new HandbookRect(Padding, by, nw, ch),
            Search: search,
            TitleStatus: new HandbookRect(mainX, 0f, statusW, titleBar),
            ResultCount: new HandbookRect(countX, by, Math.Max(0f, closeHandbook.X - ResultGap - countX), ch),
            ListWell: new HandbookRect(mainX, wellY, wellW, wellH),
            List: new HandbookRect(mainX + InsetPadding, wellY + InsetPadding, ListWidth, lh),
            ListScrollbar: new HandbookRect(scrollX, wellY, ScrollbarWidth, wellH),
            Back: back,
            CloseHandbook: closeHandbook,
            Bookmark: new HandbookRect(mainRight - BookmarkWidth, top, BookmarkWidth, ch),
            PageWell: new HandbookRect(mainX, wellY, wellW, wellH),
            Page: new HandbookRect(mainX + InsetPadding, wellY + InsetPadding, ListWidth, lh),
            PageScrollbar: new HandbookRect(scrollX, wellY, ScrollbarWidth, wellH),
            Overview: new HandbookRect(mainX + (MainWidth - OverviewWidth) / 2f, by, OverviewWidth, ch),
            Close: new HandbookRect(mainRight - CloseWidth, by, CloseWidth, ch),
            SearchInput: search,
            SearchOptions: new HandbookRect(search.Right - inset - optionsW, top + inset, optionsW, optionsW),
            CategoryFilter: new HandbookRect(categoryX, top, CategoryWidth, ch));
    }

    /// <summary>
    /// The width (unscaled) vanilla's vertical tabs draw at (VS 1.22.7 <c>GuiElementVerticalTabs.ComposeTextElements</c>): every tab is
    /// as wide as the widest name needs, <c>(int)(textWidth + 1 + 2 * scaled(TabTextPadding)) + 1</c> screen pixels, right-aligned in
    /// its bounds. <paramref name="maxTabTextWidthPx"/> is the widest tab name in screen pixels (the tab font's <c>TextExtents.Width</c>).
    /// 0 when the scale is not a positive finite number; a NaN, infinite or negative text width counts as 0.
    /// </summary>
    public static float NavTabsWidth(double maxTabTextWidthPx, double guiScale)
    {
        if (!(guiScale > 0) || double.IsInfinity(guiScale))
        {
            return 0f;
        }
        double text = double.IsFinite(maxTabTextWidthPx) && maxTabTextWidthPx > 0 ? maxTabTextWidthPx : 0;
        int px = (int)(text + 1.0 + 2.0 * TabTextPadding * guiScale) + 1;
        return (float)(px / guiScale);
    }

    /// <summary>
    /// The nav column width (unscaled): the width vanilla's tabs draw at (<see cref="NavTabsWidth"/>), so the tabs fill the column and
    /// start on its left edge like the Pause game switch under them; wider only when the switch's text
    /// (<paramref name="switchTextWidthPx"/>, screen pixels; 0 = no switch) with <see cref="SwitchTextPadding"/> on both sides needs it.
    /// <see cref="NavWidth"/> when the scale is not a positive finite number; a NaN, infinite or negative text width counts as 0.
    /// </summary>
    public static float NavColumnWidth(double maxTabTextWidthPx, double switchTextWidthPx, double guiScale)
    {
        if (!(guiScale > 0) || double.IsInfinity(guiScale))
        {
            return NavWidth;
        }
        float switchWidth = double.IsFinite(switchTextWidthPx) && switchTextWidthPx > 0
            ? (float)(switchTextWidthPx / guiScale) + 2f * SwitchTextPadding
            : 0f;
        return Math.Max(NavTabsWidth(maxTabTextWidthPx, guiScale), switchWidth);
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
