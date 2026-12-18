using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookLayout"/>: EvenBetterHandbook's own handbook window grid (no longer a copy of BetterUIX's layout). Left column:
/// the nav tabs over the Pause switch; right column (the main area, <see cref="HandbookLayout.MainWidth"/> wide): top bar, well, button
/// row. Every gap between columns and rows is <see cref="HandbookLayout.Gutter"/>, the window edge <see cref="HandbookLayout.Padding"/>.
/// Most tests assert the grid rules relationally; <see cref="DefaultGeometry"/> pins the default numbers once.
/// </summary>
public sealed class HandbookLayoutTests
{
    private const float Tolerance = 1e-3f;

    private static void Rect(HandbookRect actual, float x, float y, float w, float h)
        => Assert.Equal(new HandbookRect(x, y, w, h), actual);

    private static void Near(float expected, float actual, string what = "")
        => Assert.True(Math.Abs(expected - actual) <= Tolerance, $"{what}: expected {expected}, actual {actual}");

    // ---- Constants -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryGapIsTheGutter()
    {
        Assert.Equal(8f, HandbookLayout.Gutter);
        Assert.Equal(10f, HandbookLayout.Padding);
        Assert.Equal(HandbookLayout.Gutter, HandbookLayout.ContentGap);
        Assert.Equal(HandbookLayout.Gutter, HandbookLayout.NavGap);
        Assert.Equal(HandbookLayout.Gutter, HandbookLayout.CategoryGap);
        Assert.Equal(HandbookLayout.Gutter, HandbookLayout.SearchGap);
        Assert.Equal(HandbookLayout.Gutter, HandbookLayout.ResultGap);
        Assert.Equal(HandbookLayout.Gutter, HandbookLayout.ButtonRowGap);
        Assert.Equal(2f * HandbookLayout.Gutter, HandbookLayout.TitleStatusGap);
    }

    [Fact]
    public void EveryButtonInTheRowHasOneWidth()
    {
        Assert.Equal(150f, HandbookLayout.ButtonWidth);
        Assert.Equal(HandbookLayout.ButtonWidth, HandbookLayout.BackWidth);
        Assert.Equal(HandbookLayout.ButtonWidth, HandbookLayout.CloseHandbookWidth);
        Assert.Equal(HandbookLayout.ButtonWidth, HandbookLayout.OverviewWidth);
        Assert.Equal(HandbookLayout.ButtonWidth, HandbookLayout.CloseWidth);
    }

    [Fact]
    public void MainAreaWidthIsTheWellPlusItsScrollbar()
    {
        // The list keeps vanilla's 500 so page text wraps as in vanilla.
        Assert.Equal(500f, HandbookLayout.ListWidth);
        Assert.Equal(4f, HandbookLayout.InsetPadding);
        Assert.Equal(4f, HandbookLayout.ScrollbarGap);
        Assert.Equal(14f, HandbookLayout.ScrollbarWidth);
        Assert.Equal(
            HandbookLayout.ListWidth + 2f * HandbookLayout.InsetPadding + HandbookLayout.ScrollbarGap + HandbookLayout.ScrollbarWidth,
            HandbookLayout.MainWidth);
        // The top bar (search box, gap, category dropdown) is exactly as wide as the main area.
        Assert.Equal(HandbookLayout.MainWidth,
            HandbookLayout.SearchWidth + HandbookLayout.CategoryGap + HandbookLayout.CategoryWidth);
    }

    [Fact]
    public void OtherConstants()
    {
        Assert.Equal(180f, HandbookLayout.NavWidth);
        Assert.Equal(180f, HandbookLayout.CategoryWidth);
        Assert.Equal(150f, HandbookLayout.BookmarkWidth);
        Assert.Equal(500f, HandbookLayout.DefaultListHeight);
        Assert.Equal(4096f, HandbookLayout.MaxListHeight);
        Assert.Equal(30f, HandbookLayout.DefaultControlHeight);
        Assert.Equal(31f, HandbookLayout.VanillaTitleBarHeight);
        Assert.Equal(3f, HandbookLayout.SearchOptionsInset);
        // Vanilla GuiElementDialogTitleBar: close 15 + menu 17 + 20 = 52; title text at x 20.
        Assert.Equal(52f, HandbookLayout.TitleBarIconsWidth);
        Assert.Equal(20f, HandbookLayout.TitleTextX);
        // Vanilla GuiElementVerticalTabs.unscaledTabPadding.
        Assert.Equal(3f, HandbookLayout.TabTextPadding);
        Assert.Equal(10f, HandbookLayout.SwitchTextPadding);
    }

    // ---- Compute: default snapshot ---------------------------------------------------------------------------------------------

    [Fact]
    public void DefaultGeometry()
    {
        HandbookGeometry g = HandbookLayout.Compute();
        Assert.Equal(HandbookLayout.Compute(30f, 500f, 31f, 180f), g);
        Assert.Equal(734f, g.Width);
        Assert.Equal(633f, g.Height);
        Rect(g.Nav, 10, 39, 180, 546);
        Rect(g.Pause, 10, 593, 180, 30);
        Rect(g.Search, 198, 39, 338, 30);
        Rect(g.SearchInput, 198, 39, 338, 30);
        Rect(g.SearchOptions, 509, 42, 24, 24);
        Rect(g.CategoryFilter, 544, 39, 180, 30);
        Rect(g.TitleStatus, 198, 0, 468, 31);
        Rect(g.ListWell, 198, 77, 508, 508);
        Rect(g.List, 202, 81, 500, 500);
        Rect(g.ListScrollbar, 710, 77, 14, 508);
        Rect(g.Back, 198, 593, 150, 30);
        Rect(g.ResultCount, 356, 593, 210, 30);
        Rect(g.CloseHandbook, 574, 593, 150, 30);
        Rect(g.Bookmark, 574, 39, 150, 30);
        Rect(g.PageWell, 198, 77, 508, 508);
        Rect(g.Page, 202, 81, 500, 500);
        Rect(g.PageScrollbar, 710, 77, 14, 508);
        Rect(g.Overview, 386, 593, 150, 30);
        Rect(g.Close, 574, 593, 150, 30);
        Rect(HandbookLayout.SearchOptionsMenu(g, 160f), 376, 39, 160, 30);
    }

    // ---- Compute: grid rules ---------------------------------------------------------------------------------------------------

    public static readonly TheoryData<float, float, float, float> Geometries = new()
    {
        { 30f, 500f, 31f, 180f },
        { 26f, 320f, 26f, 180f },
        { 40f, 4096f, 0f, 250f },
        { 30f, 500f, 31f, 0f },
        { 30f, 500f, 31f, 87.333336f }, // a measured, non-integer nav column width
        { 0f, 0f, 0f, 128f },
    };

    [Theory]
    [MemberData(nameof(Geometries))]
    public void LeftColumnIsNavOverPause(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        Assert.Equal(HandbookLayout.Padding, g.Nav.X);
        Assert.Equal(nav, g.Nav.Width);
        Assert.Equal(g.Nav.X, g.Pause.X);
        Assert.Equal(g.Nav.Width, g.Pause.Width);
        // Nav spans the top bar's top to the well's bottom; Pause sits in the button row.
        Assert.Equal(g.Search.Y, g.Nav.Y);
        Near(g.ListWell.Bottom, g.Nav.Bottom, "nav bottom");
        Assert.Equal(g.Back.Y, g.Pause.Y);
        Assert.Equal(ch, g.Pause.Height);
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void MainAreaLeftEdgeIsOneGutterRightOfTheNav(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        float mainX = g.Nav.Right + HandbookLayout.Gutter;
        foreach ((string name, HandbookRect r) in new[]
                 {
                     ("Search", g.Search), ("SearchInput", g.SearchInput), ("Back", g.Back), ("ListWell", g.ListWell),
                     ("PageWell", g.PageWell), ("TitleStatus", g.TitleStatus),
                 })
        {
            Near(mainX, r.X, name);
        }
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void MainAreaRightEdgeIsThePaddingBeforeTheWindowEdge(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        float mainRight = g.Width - HandbookLayout.Padding;
        foreach ((string name, HandbookRect r) in new[]
                 {
                     ("CategoryFilter", g.CategoryFilter), ("ListScrollbar", g.ListScrollbar), ("PageScrollbar", g.PageScrollbar),
                     ("CloseHandbook", g.CloseHandbook), ("Close", g.Close), ("Bookmark", g.Bookmark),
                 })
        {
            Near(mainRight, r.Right, name);
        }
        Near(HandbookLayout.MainWidth, mainRight - g.Search.X, "main width");
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void TopBarIsSearchThenCategoryOneGutterApart(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        Near(g.Search.Right + HandbookLayout.Gutter, g.CategoryFilter.X, "category x");
        Assert.Equal(HandbookLayout.CategoryWidth, g.CategoryFilter.Width);
        Near(HandbookLayout.SearchWidth, g.Search.Width, "search width");
        foreach (HandbookRect r in new[] { g.Search, g.CategoryFilter, g.Bookmark })
        {
            Assert.Equal(g.Search.Y, r.Y);
            Assert.Equal(ch, r.Height);
        }
        Assert.Equal(HandbookLayout.BookmarkWidth, g.Bookmark.Width);
        // Search input is the whole box; the square options button sits inside it at its right end.
        Assert.Equal(g.Search, g.SearchInput);
        Assert.Equal(g.SearchOptions.Height, g.SearchOptions.Width);
        Assert.True(g.SearchOptions.X >= g.SearchInput.X);
        Assert.True(g.SearchOptions.Right <= g.SearchInput.Right);
        Assert.True(g.SearchOptions.Y >= g.SearchInput.Y);
        Assert.True(g.SearchOptions.Bottom <= g.SearchInput.Bottom);
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void RowGapsAreTheGutter(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        // Title bar -> top bar -> well -> button row -> window edge.
        Assert.Equal(title + HandbookLayout.Gutter, g.Search.Y);
        Near(g.Search.Bottom + HandbookLayout.Gutter, g.ListWell.Y, "well y");
        Near(g.ListWell.Bottom + HandbookLayout.Gutter, g.Back.Y, "button row y");
        Near(g.Back.Bottom + HandbookLayout.Padding, g.Height, "height");
        foreach (HandbookRect button in new[] { g.Pause, g.Back, g.ResultCount, g.CloseHandbook, g.Overview, g.Close })
        {
            Assert.Equal(g.Back.Y, button.Y);
            Assert.Equal(ch, button.Height);
        }
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void WellHoldsTheListAndItsScrollbar(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        Near(g.ListWell.X + HandbookLayout.InsetPadding, g.List.X, "list x");
        Near(g.ListWell.Y + HandbookLayout.InsetPadding, g.List.Y, "list y");
        Near(g.ListWell.Right - HandbookLayout.InsetPadding, g.List.Right, "list right");
        Near(g.ListWell.Bottom - HandbookLayout.InsetPadding, g.List.Bottom, "list bottom");
        Assert.Equal(HandbookLayout.ListWidth, g.List.Width);
        Assert.Equal(lh, g.List.Height);
        Near(g.ListWell.Right + HandbookLayout.ScrollbarGap, g.ListScrollbar.X, "scrollbar x");
        Assert.Equal(g.ListWell.Y, g.ListScrollbar.Y);
        Assert.Equal(g.ListWell.Height, g.ListScrollbar.Height);
        Assert.Equal(HandbookLayout.ScrollbarWidth, g.ListScrollbar.Width);
        // Detail page: the same frame, so switching does not jump.
        Assert.Equal(g.ListWell, g.PageWell);
        Assert.Equal(g.List, g.Page);
        Assert.Equal(g.ListScrollbar, g.PageScrollbar);
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void ResultCountFillsTheRoomBetweenBackAndCloseHandbook(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        Near(g.Back.Right + HandbookLayout.Gutter, g.ResultCount.X, "count x");
        Near(g.CloseHandbook.X - HandbookLayout.Gutter, g.ResultCount.Right, "count right");
        Assert.True(g.ResultCount.Width >= 0f);
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void OverviewIsCentredUnderTheMainArea(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        float mainCentre = (g.Search.X + (g.Width - HandbookLayout.Padding)) / 2f;
        Near(mainCentre, g.Overview.X + g.Overview.Width / 2f, "overview centre");
        // Detail button row: Back, Overview, Close, a gap of the same size on both sides of Overview.
        Near(g.Overview.X - g.Back.Right, g.Close.X - g.Overview.Right, "overview gaps");
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void TitleStatusSitsInTheTitleBarBeforeItsIcons(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        Assert.Equal(0f, g.TitleStatus.Y);
        Assert.Equal(title, g.TitleStatus.Height);
        Near(g.Search.X, g.TitleStatus.X, "status x");
        Near(g.Width - HandbookLayout.TitleBarIconsWidth - HandbookLayout.TitleStatusGap, g.TitleStatus.Right, "status right");
        Assert.True(g.TitleStatus.Bottom <= g.Search.Y);
    }

    // ---- TitleBarRightReserve --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(-118f)]
    [InlineData(float.MinValue)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(float.Epsilon)]
    [InlineData(1f)]
    [InlineData(30f)]
    [InlineData(51.999f)]
    [InlineData(52f)]
    public void TitleBarRightReserveIsNeverLessThanVanillasIcons(float reported)
        => Assert.Equal(HandbookLayout.TitleBarIconsWidth, HandbookLayout.TitleBarRightReserve(reported));

    [Theory]
    [InlineData(52.001f)]
    [InlineData(60f)]
    [InlineData(118f)]
    [InlineData(118.75f)]
    [InlineData(1000f)]
    [InlineData(float.MaxValue)]
    public void TitleBarRightReserveKeepsALargerReportedWidth(float reported)
        => Assert.Equal(reported, HandbookLayout.TitleBarRightReserve(reported));

    // ---- Compute: titleBarReserve ----------------------------------------------------------------------------------------------

    /// <summary>The default geometry with <paramref name="g"/>'s status line: every rect but the status line must stay unchanged.</summary>
    private static void OnlyTitleStatusDiffers(HandbookGeometry expectedDefault, HandbookGeometry g)
        => Assert.Equal(expectedDefault with { TitleStatus = g.TitleStatus }, g);

    [Fact]
    public void TitleBarReserveDefaultIsVanillasIcons()
    {
        HandbookGeometry d = HandbookLayout.Compute();
        Assert.Equal(d, HandbookLayout.Compute(titleBarReserve: HandbookLayout.TitleBarIconsWidth));
        Assert.Equal(d, HandbookLayout.Compute(30f, 500f, 31f, 180f, 52f));
    }

    [Fact]
    public void TitleBarReserveNarrowsOnlyTheTitleStatusFromTheRight()
    {
        HandbookGeometry d = HandbookLayout.Compute();
        HandbookGeometry g = HandbookLayout.Compute(titleBarReserve: 118f);

        OnlyTitleStatusDiffers(d, g);
        Assert.Equal(g.Width - 118f - HandbookLayout.TitleStatusGap, g.TitleStatus.Right);
        Assert.Equal(d.TitleStatus.X, g.TitleStatus.X);
        Assert.Equal(d.TitleStatus.Y, g.TitleStatus.Y);
        Assert.Equal(d.TitleStatus.Height, g.TitleStatus.Height);
        Assert.Equal(d.TitleStatus.Width - (118f - HandbookLayout.TitleBarIconsWidth), g.TitleStatus.Width);
        Rect(g.TitleStatus, 198, 0, 402, 31); // 734 - 118 - 16 = 600
    }

    [Theory]
    [MemberData(nameof(Geometries))]
    public void TitleBarReserveKeepsTheRestOfTheGrid(float ch, float lh, float title, float nav)
    {
        HandbookGeometry d = HandbookLayout.Compute(ch, lh, title, nav);
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav, 118f);

        OnlyTitleStatusDiffers(d, g);
        Assert.Equal(0f, g.TitleStatus.Y);
        Assert.Equal(title, g.TitleStatus.Height);
        Near(g.Search.X, g.TitleStatus.X, "status x");
        Near(g.Width - 118f - HandbookLayout.TitleStatusGap, g.TitleStatus.Right, "status right");
    }

    [Theory]
    [InlineData(10f)]
    [InlineData(0f)]
    [InlineData(51f)]
    [InlineData(52f)]
    [InlineData(-118f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void TitleBarReserveBelowVanillasIconsOrBadIsTheDefault(float reserve)
        => Assert.Equal(HandbookLayout.Compute(), HandbookLayout.Compute(titleBarReserve: reserve));

    [Theory]
    [InlineData(520f)] // 734 - 520 - 16 = 198 = the status line's x: exactly zero width
    [InlineData(521f)]
    [InlineData(734f)]
    [InlineData(10000f)]
    [InlineData(float.MaxValue)]
    public void AHugeTitleBarReserveLeavesZeroStatusWidth(float reserve)
    {
        HandbookGeometry d = HandbookLayout.Compute();
        HandbookGeometry g = HandbookLayout.Compute(titleBarReserve: reserve);

        OnlyTitleStatusDiffers(d, g);
        Rect(g.TitleStatus, d.TitleStatus.X, 0f, 0f, d.TitleStatus.Height);
        Assert.Equal(0f, HandbookLayout.TitleStatusAfter(g.TitleStatus, 0f).Width);
        Assert.Equal(0f, HandbookLayout.TitleStatusAfter(g.TitleStatus, 1000f).Width);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(100f)]
    [InlineData(239f)]
    public void TitleStatusAfterKeepsTheRightEdgeOfAReservedStatus(float overshoot)
    {
        HandbookRect s = HandbookLayout.Compute(titleBarReserve: 118f).TitleStatus;
        Assert.Equal(DefaultTitleStatus.X, s.X); // the reserve only moves the right edge
        HandbookRect r = HandbookLayout.TitleStatusAfter(s, LongestShortTitle + overshoot);

        Assert.Equal(s.Right, r.Right);
        Assert.Equal(s.X + overshoot, r.X);
        Assert.Equal(s.Width - overshoot, r.Width);
        Assert.Equal(s.Y, r.Y);
        Assert.Equal(s.Height, r.Height);
        // A short title leaves it unchanged; a title reaching past it leaves zero width at its right edge.
        Assert.Equal(s, HandbookLayout.TitleStatusAfter(s, LongestShortTitle));
        Rect(HandbookLayout.TitleStatusAfter(s, s.Right), s.Right, s.Y, 0f, s.Height);
    }

    // ---- Compute: navWidth -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(250f)]
    [InlineData(128f)]
    [InlineData(0f)]
    public void NavWidthShiftsTheMainColumn(float nav)
    {
        HandbookGeometry d = HandbookLayout.Compute();
        HandbookGeometry g = HandbookLayout.Compute(navWidth: nav);
        float dx = nav - HandbookLayout.NavWidth;

        Assert.Equal(d.Width + dx, g.Width);
        Assert.Equal(d.Height, g.Height);
        Assert.Equal(d.Nav with { Width = nav }, g.Nav);
        Assert.Equal(d.Pause with { Width = nav }, g.Pause);
        // The title bar status keeps its right edge relative to the window edge, so its width does not change.
        Assert.Equal(d.TitleStatus with { X = d.TitleStatus.X + dx }, g.TitleStatus);

        static IEnumerable<(string, HandbookRect)> MainRects(HandbookGeometry x) => new[]
        {
            ("Search", x.Search), ("SearchInput", x.SearchInput), ("SearchOptions", x.SearchOptions),
            ("CategoryFilter", x.CategoryFilter), ("ResultCount", x.ResultCount), ("ListWell", x.ListWell), ("List", x.List),
            ("ListScrollbar", x.ListScrollbar), ("Back", x.Back), ("CloseHandbook", x.CloseHandbook), ("Bookmark", x.Bookmark),
            ("PageWell", x.PageWell), ("Page", x.Page), ("PageScrollbar", x.PageScrollbar), ("Overview", x.Overview),
            ("Close", x.Close),
        };
        using IEnumerator<(string, HandbookRect)> expected = MainRects(d).GetEnumerator();
        foreach ((string name, HandbookRect actual) in MainRects(g))
        {
            Assert.True(expected.MoveNext());
            HandbookRect e = expected.Current.Item2;
            Assert.True(e with { X = e.X + dx } == actual, $"{name}: expected {e with { X = e.X + dx }}, actual {actual}");
        }
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(-10f)]
    public void BadNavWidthCountsAsZero(float bad)
    {
        HandbookGeometry g = HandbookLayout.Compute(navWidth: bad);
        Assert.Equal(HandbookLayout.Compute(navWidth: 0f), g);
        Assert.Equal(0f, g.Nav.Width);
        Assert.Equal(0f, g.Pause.Width);
        Assert.Equal(HandbookLayout.Padding + HandbookLayout.Gutter, g.Search.X);
        Assert.Equal(HandbookLayout.Padding + HandbookLayout.Gutter + HandbookLayout.MainWidth + HandbookLayout.Padding, g.Width);
    }

    // ---- Compute: bad sizes / caps ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(-10f)]
    public void NonFiniteOrNegativeSizesCountAsZero(float bad)
    {
        Assert.Equal(HandbookLayout.Compute(0f, 500f, 31f), HandbookLayout.Compute(bad, 500f, 31f));
        Assert.Equal(HandbookLayout.Compute(30f, 0f, 31f), HandbookLayout.Compute(30f, bad, 31f));
        Assert.Equal(HandbookLayout.Compute(30f, 500f, 0f), HandbookLayout.Compute(30f, 500f, bad));

        HandbookGeometry g = HandbookLayout.Compute(bad, bad, bad, bad);
        Assert.Equal(HandbookLayout.Compute(0f, 0f, 0f, 0f), g);
        foreach (float v in new[] { g.Width, g.Height, g.List.Height, g.ListWell.Height, g.Search.Height, g.Nav.Y, g.Nav.Width })
        {
            Assert.True(float.IsFinite(v) && v >= 0f, v.ToString());
        }
        Assert.Equal(HandbookLayout.ContentGap, g.Search.Y);
        Assert.Equal(0f, g.List.Height);
    }

    [Theory]
    [InlineData(4096f)]
    [InlineData(4097f)]
    [InlineData(1e9f)]
    [InlineData(float.MaxValue)]
    public void ListHeightIsCapped(float lh)
    {
        HandbookGeometry g = HandbookLayout.Compute(30f, lh);
        Assert.Equal(HandbookLayout.MaxListHeight, g.List.Height);
        Assert.Equal(HandbookLayout.MaxListHeight, g.Page.Height);
        Assert.Equal(HandbookLayout.Compute(30f, HandbookLayout.MaxListHeight), g);
    }

    // ---- NavTabsWidth ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(120.0, 1.0, 128f)] // (int)(120 + 1 + 2 * 3) + 1
    [InlineData(120.6, 1.0, 128f)] // truncated like vanilla
    [InlineData(0.0, 1.0, 8f)]
    [InlineData(120.0, 2.0, 67f)] // (int)(120 + 1 + 12) + 1 = 134 px / 2
    public void NavTabsWidthIsVanillasTabWidth(double text, double scale, float expected)
        => Assert.Equal(expected, HandbookLayout.NavTabsWidth(text, scale));

    [Fact]
    public void NavTabsWidthDividesTheScreenPixelsByTheScale()
    {
        // (int)(120 + 1 + 2 * 3 * 1.5) + 1 = 131 screen px, 87.33 unscaled.
        float w = HandbookLayout.NavTabsWidth(120.0, 1.5);
        Assert.Equal((float)(131 / 1.5), w);
        Assert.Equal(87.333f, w, 0.001f);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NavTabsWidthWithABadScaleIsZero(double scale)
    {
        Assert.Equal(0f, HandbookLayout.NavTabsWidth(120.0, scale));
        Assert.Equal(0f, HandbookLayout.NavTabsWidth(0.0, scale));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-50.0)]
    public void NavTabsWidthWithABadTextWidthCountsTheTextAsZero(double text)
    {
        // The text counts as 0 px; the tab padding still applies (vanilla draws an empty tab that wide).
        Assert.Equal(HandbookLayout.NavTabsWidth(0.0, 1.0), HandbookLayout.NavTabsWidth(text, 1.0));
        Assert.Equal(HandbookLayout.NavTabsWidth(0.0, 1.5), HandbookLayout.NavTabsWidth(text, 1.5));
    }

    // ---- NavColumnWidth --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(120.0, 0.0, 1.0)] // no switch
    [InlineData(120.0, 100.0, 1.0)] // 100 + 20 = 120 < 128
    [InlineData(120.0, 108.0, 1.0)] // 108 + 20 = 128: a tie
    [InlineData(120.0, 0.0, 1.5)]
    [InlineData(120.0, 90.0, 1.5)] // 90 / 1.5 + 20 = 80 < 87.33
    public void NavColumnWidthIsTheTabWidthWhenTheSwitchFits(double tabs, double sw, double scale)
        => Assert.Equal(HandbookLayout.NavTabsWidth(tabs, scale), HandbookLayout.NavColumnWidth(tabs, sw, scale));

    [Theory]
    [InlineData(120.0, 150.0, 1.0, 170f)] // 150 + 2 * 10
    [InlineData(120.0, 150.0, 1.5, 120f)] // 150 / 1.5 + 2 * 10
    [InlineData(0.0, 50.0, 1.0, 70f)]
    public void NavColumnWidthWidensForTheSwitchText(double tabs, double sw, double scale, float expected)
    {
        float w = HandbookLayout.NavColumnWidth(tabs, sw, scale);
        Assert.Equal(expected, w, 0.001f);
        Assert.True(w > HandbookLayout.NavTabsWidth(tabs, scale));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-30.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void NavColumnWidthIgnoresAMissingOrBadSwitchWidth(double sw)
    {
        Assert.Equal(HandbookLayout.NavTabsWidth(120.0, 1.0), HandbookLayout.NavColumnWidth(120.0, sw, 1.0));
        Assert.Equal(HandbookLayout.NavTabsWidth(0.0, 1.0), HandbookLayout.NavColumnWidth(0.0, sw, 1.0));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NavColumnWidthWithABadScaleIsTheDefaultNavWidth(double scale)
    {
        Assert.Equal(HandbookLayout.NavWidth, HandbookLayout.NavColumnWidth(120.0, 0.0, scale));
        Assert.Equal(HandbookLayout.NavWidth, HandbookLayout.NavColumnWidth(120.0, 500.0, scale));
    }

    [Fact]
    public void NavColumnWidthFeedsCompute()
    {
        // The measured column drives the grid: Pause and Nav take its width, the main area starts one gutter after it.
        float nav = HandbookLayout.NavColumnWidth(120.0, 150.0, 1.5);
        HandbookGeometry g = HandbookLayout.Compute(navWidth: nav);
        Assert.Equal(nav, g.Nav.Width);
        Assert.Equal(nav, g.Pause.Width);
        Near(HandbookLayout.Padding + nav + HandbookLayout.Gutter, g.Search.X, "main x");
    }

    // ---- TitleStatusAfter ------------------------------------------------------------------------------------------------------

    private static HandbookRect DefaultTitleStatus => HandbookLayout.Compute().TitleStatus;

    /// <summary>The longest title that still ends <see cref="HandbookLayout.TitleStatusGap"/> before the default status line.</summary>
    private static float LongestShortTitle
        => DefaultTitleStatus.X - HandbookLayout.TitleTextX - HandbookLayout.TitleStatusGap;

    [Fact]
    public void TitleStatusAfterAShortTitleIsUnchanged()
    {
        Assert.Equal(162f, LongestShortTitle); // 198 - 20 - 16
        foreach (float w in new[] { 0f, 100f, LongestShortTitle })
        {
            Assert.Equal(DefaultTitleStatus, HandbookLayout.TitleStatusAfter(DefaultTitleStatus, w));
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(138f)]
    [InlineData(300f)]
    public void TitleStatusAfterALongTitleIsNarrowed(float overshoot)
    {
        HandbookRect s = DefaultTitleStatus;
        HandbookRect r = HandbookLayout.TitleStatusAfter(s, LongestShortTitle + overshoot);
        Assert.Equal(s.Right, r.Right);
        Assert.Equal(s.X + overshoot, r.X);
        Assert.Equal(s.Y, r.Y);
        Assert.Equal(s.Height, r.Height);
    }

    [Fact]
    public void TitleStatusAfterATitleReachingTheRightEdgeLeavesZeroWidth()
    {
        HandbookRect s = DefaultTitleStatus;
        float reaching = s.Right - HandbookLayout.TitleTextX - HandbookLayout.TitleStatusGap;
        Rect(HandbookLayout.TitleStatusAfter(s, reaching), s.Right, s.Y, 0f, s.Height);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1000f)]
    [InlineData(float.MaxValue)]
    public void TitleStatusAfterAVeryLongTitleClampsTheWidthAtZero(float beyond)
    {
        HandbookRect s = DefaultTitleStatus;
        float title = Math.Min(float.MaxValue, s.Right - HandbookLayout.TitleTextX - HandbookLayout.TitleStatusGap + beyond);
        Rect(HandbookLayout.TitleStatusAfter(s, title), s.Right, s.Y, 0f, s.Height);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(-500f)]
    public void TitleStatusAfterABadTitleWidthCountsAsZero(float titleWidth)
    {
        Assert.Equal(DefaultTitleStatus, HandbookLayout.TitleStatusAfter(DefaultTitleStatus, titleWidth));
        // A status starting at 0: the bad width counts as 0, so it starts at TitleTextX + TitleStatusGap.
        var wide = new HandbookRect(0f, 0f, 100f, 26f);
        float start = HandbookLayout.TitleTextX + HandbookLayout.TitleStatusGap;
        Rect(HandbookLayout.TitleStatusAfter(wide, titleWidth), start, 0f, 100f - start, 26f);
        Assert.Equal(HandbookLayout.TitleStatusAfter(wide, 0f), HandbookLayout.TitleStatusAfter(wide, titleWidth));
    }

    // ---- SearchTextSpacing / SearchOptions -------------------------------------------------------------------------------------

    [Fact]
    public void SearchTextSpacingDefaultIsTheButtonPlusItsInset()
    {
        float expected = (HandbookLayout.DefaultControlHeight - 2f * HandbookLayout.SearchOptionsInset) + HandbookLayout.SearchOptionsInset;
        Assert.Equal(27f, expected);
        Assert.Equal(expected, HandbookLayout.SearchTextSpacing(HandbookLayout.Compute()));
        Assert.Equal(expected, HandbookLayout.SearchTextSpacing(HandbookLayout.Compute(30f, 500f, 26f, 250f)));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(4f)]
    [InlineData(26f)]
    [InlineData(500f)]
    public void SearchTextSpacingIsTheButtonPlusItsInset(float ch)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, 500f, 26f);
        float spacing = HandbookLayout.SearchTextSpacing(g);
        Assert.Equal(g.SearchInput.Right - g.SearchOptions.X, spacing);
        Assert.True(spacing >= 0f && spacing <= g.SearchInput.Width);
    }

    [Fact]
    public void SearchTextSpacingIsNeverNegative()
    {
        HandbookGeometry g = HandbookLayout.Compute();
        HandbookGeometry odd = g with { SearchOptions = g.SearchOptions with { X = g.SearchInput.Right + 10f } };
        Assert.Equal(0f, HandbookLayout.SearchTextSpacing(odd));
    }

    public static IEnumerable<object[]> OptionsControlHeights()
    {
        float sw = HandbookLayout.SearchWidth;
        foreach (float ch in new[] { 0f, 1f, 4f, 6f, 30f, sw - 1f, sw, sw + 3f, 500f })
        {
            yield return new object[] { ch };
        }
    }

    [Theory]
    [MemberData(nameof(OptionsControlHeights))]
    public void SearchOptionsNeverExceedTheSearchBox(float ch)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, 500f, 26f);
        float inset = Math.Min(HandbookLayout.SearchOptionsInset, ch / 2f);
        float width = Math.Min(Math.Max(0f, ch - 2f * inset), HandbookLayout.SearchWidth - inset);
        Assert.Equal(width, g.SearchOptions.Width);
        Assert.Equal(width, g.SearchOptions.Height);
        Assert.Equal(g.Search.Right - inset, g.SearchOptions.Right);
        Assert.Equal(g.Search.Y + inset, g.SearchOptions.Y);
        Assert.True(g.SearchOptions.X >= g.Search.X);
        Assert.True(g.SearchOptions.Bottom <= g.Search.Bottom);
        Assert.Equal(g.Search, g.SearchInput);
    }

    // ---- SearchOptionsMenu -----------------------------------------------------------------------------------------------------

    public static readonly TheoryData<float, float, float, float> MenuGeometries = new()
    {
        { HandbookLayout.DefaultControlHeight, HandbookLayout.DefaultListHeight, 31f, HandbookLayout.NavWidth },
        { 30f, 500f, 26f, 128f },
        { 26f, 320f, 0f, 0f },
        { 40f, 4096f, 31f, 250f },
    };

    [Theory]
    [MemberData(nameof(MenuGeometries))]
    public void SearchOptionsMenuIsTheSearchBoxRowRightAligned(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        HandbookRect menu = HandbookLayout.SearchOptionsMenu(g, 160f);
        Assert.Equal(160f, menu.Width);
        Assert.Equal(g.SearchInput.Right, menu.Right);
        Assert.Equal(g.SearchInput.Y, menu.Y);
        Assert.Equal(g.SearchInput.Height, menu.Height);
        Assert.Equal(g.SearchInput.Bottom, menu.Bottom); // the open list starts at the search box's bottom edge
        Assert.Equal(g.SearchInput.Right - 160f, menu.X);
    }

    [Theory]
    [MemberData(nameof(MenuGeometries))]
    public void SearchOptionsMenuContainsTheOptionsButton(float ch, float lh, float title, float nav)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title, nav);
        HandbookRect menu = HandbookLayout.SearchOptionsMenu(g, 160f);
        Assert.True(menu.X <= g.SearchOptions.X, $"{menu} / {g.SearchOptions}");
        Assert.True(menu.Right >= g.SearchOptions.Right, $"{menu} / {g.SearchOptions}");
        Assert.True(menu.Y <= g.SearchOptions.Y, $"{menu} / {g.SearchOptions}");
        Assert.True(menu.Bottom >= g.SearchOptions.Bottom, $"{menu} / {g.SearchOptions}");
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(-160f)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(0f)]
    public void SearchOptionsMenuNegativeWidthIsZero(float width)
    {
        HandbookGeometry g = HandbookLayout.Compute();
        HandbookRect menu = HandbookLayout.SearchOptionsMenu(g, width);
        Assert.Equal(0f, menu.Width);
        Assert.Equal(g.SearchInput.Right, menu.X);
        Assert.Equal(g.SearchInput.Right, menu.Right);
        Assert.Equal(g.SearchInput.Y, menu.Y);
        Assert.Equal(g.SearchInput.Height, menu.Height);
    }

    // ---- InitialPageScroll -----------------------------------------------------------------------------------------------------

    [Fact]
    public void InitialPageScrollKeepsARememberedPosition()
    {
        bool called = false;
        Assert.Equal(123f, HandbookLayout.InitialPageScroll(123f, 1000f, 500f, () => { called = true; return 0.5f; }));
        Assert.Equal(-4f, HandbookLayout.InitialPageScroll(-4f, 1000f, 500f, () => { called = true; return 0.5f; }));
        Assert.False(called);
    }

    [Theory]
    [InlineData(500f, 500f)]
    [InlineData(300f, 500f)]
    [InlineData(float.NaN, 500f)]
    [InlineData(1000f, float.NaN)]
    public void InitialPageScrollIsZeroWhenThePageFits(float pageHeight, float visible)
    {
        bool called = false;
        Assert.Equal(0f, HandbookLayout.InitialPageScroll(0f, pageHeight, visible, () => { called = true; return 0.5f; }));
        Assert.False(called);
    }

    [Theory]
    [InlineData(0.5f, 490f)]
    [InlineData(0f, 0f)]
    [InlineData(1f, 980f)]
    [InlineData(-0.3f, 0f)]
    [InlineData(float.NaN, 0f)]
    [InlineData(float.PositiveInfinity, 0f)]
    public void InitialPageScrollUsesTheSearchTextPosition(float rel, float expected)
    {
        int calls = 0;
        Assert.Equal(expected, HandbookLayout.InitialPageScroll(0f, 1000f, 500f, () => { calls++; return rel; }), 3);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void InitialPageScrollNullDelegateThrows()
        => Assert.Throws<ArgumentNullException>(() => HandbookLayout.InitialPageScroll(0f, 1000f, 500f, null!));

    [Fact]
    public void RectRightAndBottom()
    {
        var r = new HandbookRect(1f, 2f, 3f, 4f);
        Assert.Equal(4f, r.Right);
        Assert.Equal(6f, r.Bottom);
    }
}
