using System;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookLayout"/>: the window geometry, which mirrors BetterUIX's <c>UixHandbookLayout</c> (BetterUIX.Controls,
/// <c>Vanilla/UixHandbookLayout.cs</c>, with <c>WithDetailHeader</c> for the detail page). The BetterUIX values below are copied from
/// that source (not referenced): Padding 10, TitleBarHeight 26, ContentGap 6 (ContentTop 32), InsetPadding 4, NavWidth 180, NavGap 12,
/// ListWidth 500, SearchWidth 230, CategoryGap 8, CategoryWidth 180, SearchGap 8, ResultGap 12, ScrollbarGap 4, ScrollbarWidth 14,
/// ButtonRowGap 10, Back 110, CloseHandbook 150, Overview 130 (centred), Close 110, MaxListHeight 4096.
/// </summary>
public sealed class HandbookLayoutTests
{
    private static void Rect(HandbookRect actual, float x, float y, float w, float h)
        => Assert.Equal(new HandbookRect(x, y, w, h), actual);

    [Fact]
    public void ConstantsMatchBetterUix()
    {
        Assert.Equal(10f, HandbookLayout.Padding);
        Assert.Equal(6f, HandbookLayout.ContentGap);
        Assert.Equal(4f, HandbookLayout.InsetPadding);
        Assert.Equal(180f, HandbookLayout.NavWidth);
        Assert.Equal(12f, HandbookLayout.NavGap);
        Assert.Equal(500f, HandbookLayout.ListWidth);
        Assert.Equal(500f, HandbookLayout.DefaultListHeight);
        Assert.Equal(4096f, HandbookLayout.MaxListHeight);
        Assert.Equal(230f, HandbookLayout.SearchWidth);
        Assert.Equal(8f, HandbookLayout.CategoryGap); // BetterUIX CategoryGap
        Assert.Equal(180f, HandbookLayout.CategoryWidth); // BetterUIX CategoryWidth
        Assert.Equal(8f, HandbookLayout.SearchGap);
        Assert.Equal(12f, HandbookLayout.ResultGap);
        Assert.Equal(4f, HandbookLayout.ScrollbarGap);
        Assert.Equal(14f, HandbookLayout.ScrollbarWidth);
        Assert.Equal(10f, HandbookLayout.ButtonRowGap);
        Assert.Equal(110f, HandbookLayout.BackWidth);
        Assert.Equal(150f, HandbookLayout.CloseHandbookWidth);
        Assert.Equal(130f, HandbookLayout.OverviewWidth);
        Assert.Equal(110f, HandbookLayout.CloseWidth);
        Assert.Equal(31f, HandbookLayout.VanillaTitleBarHeight);
    }

    [Fact]
    public void OwnConstants()
    {
        // EvenBetterHandbook's own additions (no BetterUIX counterpart): the search options button inside the search box and the
        // status line in the title bar (vanilla GuiElementDialogTitleBar: close 15 + menu 17 + 20 = 52; title text at x 20).
        Assert.Equal(3f, HandbookLayout.SearchOptionsInset);
        Assert.Equal(52f, HandbookLayout.TitleBarIconsWidth);
        Assert.Equal(20f, HandbookLayout.TitleTextX);
        Assert.Equal(8f, HandbookLayout.TitleStatusGap);
        Assert.Equal(150f, HandbookLayout.BookmarkWidth);
        Assert.Equal(30f, HandbookLayout.DefaultControlHeight);
    }

    [Fact]
    public void WithBetterUixTitleBarTheRectsAreBetterUixRects()
    {
        // UixHandbookLayout.Compute(30, 500) + WithDetailHeader, derived by hand from its constants (top 32).
        HandbookGeometry g = HandbookLayout.Compute(30f, 500f, titleBarHeight: 26f);
        Assert.Equal(738f, g.Width);
        Assert.Equal(628f, g.Height);
        Rect(g.Nav, 10, 32, 180, 546);
        Rect(g.Pause, 10, 588, 180, 30);
        Rect(g.Search, 202, 32, 230, 30);
        Rect(g.CategoryFilter, 440, 32, 180, 30); // BetterUIX CategoryFilter
        Rect(g.ResultCount, 632, 32, 96, 30);
        Rect(g.SearchInput, 202, 32, 230, 30); // the whole search box
        Rect(g.SearchOptions, 405, 35, 24, 24); // inside the box, inset 3 top / right / bottom: 30 - 2 * 3 square
        Rect(g.TitleStatus, 202, 0, 476, 26); // main area left .. 738 - 52 (icons) - 8 (gap) = 678, full title bar height
        Rect(g.ListWell, 202, 70, 508, 508);
        Rect(g.List, 206, 74, 500, 500);
        Rect(g.ListScrollbar, 714, 70, 14, 508);
        Rect(g.Back, 202, 588, 110, 30);
        Rect(g.CloseHandbook, 578, 588, 150, 30);
        Rect(g.PageWell, 202, 70, 508, 508);
        Rect(g.Page, 206, 74, 500, 500);
        Rect(g.PageScrollbar, 714, 70, 14, 508);
        Rect(g.Overview, 400, 588, 130, 30);
        Rect(g.Close, 618, 588, 110, 30);
    }

    [Fact]
    public void DefaultsUseVanillaTitleBar()
    {
        HandbookGeometry g = HandbookLayout.Compute();
        Assert.Equal(HandbookLayout.Compute(30f, 500f, 31f), g);
        Assert.Equal(738f, g.Width);
        Assert.Equal(633f, g.Height);
        Rect(g.Nav, 10, 37, 180, 546);
        Rect(g.Search, 202, 37, 230, 30);
        Rect(g.ListWell, 202, 75, 508, 508);
        Rect(g.List, 206, 79, 500, 500);
        Rect(g.Bookmark, 578, 37, 150, 30);
        Rect(g.Back, 202, 593, 110, 30);
        Rect(g.CategoryFilter, 440, 37, 180, 30);
        Rect(g.SearchInput, 202, 37, 230, 30);
        Rect(g.SearchOptions, 405, 40, 24, 24);
        Rect(g.TitleStatus, 202, 0, 476, 31);
        Rect(g.CloseHandbook, 578, 593, 150, 30);
    }

    [Fact]
    public void CategoryFilterIsBetterUixsCategoryFilter()
    {
        // BetterUIX UixHandbookLayout: CategoryFilter = (mainX + SearchWidth + CategoryGap, ContentTop, CategoryWidth, ch)
        // = (202 + 230 + 8, top, 180, ch): 8 right of the search box, 180 wide, then ResultGap 12 to the result count.
        foreach (float ch in new[] { 0f, 26f, 30f, 44f })
        {
            HandbookGeometry g = HandbookLayout.Compute(ch, 500f, 26f);
            Rect(g.CategoryFilter, 440, 32, 180, ch);
            Assert.Equal(g.Search.Right + 8f, g.CategoryFilter.X);
            Assert.Equal(g.CategoryFilter.Right + 12f, g.ResultCount.X);
        }
    }

    [Fact]
    public void TitleStatusSitsInTheTitleBarBeforeItsIcons()
    {
        HandbookGeometry g = HandbookLayout.Compute();
        // From the main area's left edge (202) to 738 - 52 (title bar icons) - 8 (gap) = 678: 476 wide, the full title bar height.
        Assert.Equal(g.Search.X, g.TitleStatus.X);
        Assert.Equal(0f, g.TitleStatus.Y);
        Assert.Equal(HandbookLayout.VanillaTitleBarHeight, g.TitleStatus.Height);
        Assert.Equal(g.Width - HandbookLayout.TitleBarIconsWidth - HandbookLayout.TitleStatusGap, g.TitleStatus.Right);
        Assert.Equal(476f, g.TitleStatus.Width);
        // Neither in the button row nor in the search row any more.
        Assert.True(g.TitleStatus.Bottom <= g.Search.Y);
        Assert.True(g.TitleStatus.Bottom <= g.Back.Y);
        // Follows the title bar height only.
        Assert.Equal(g.TitleStatus with { Height = 26f }, HandbookLayout.Compute(30f, 500f, 26f).TitleStatus);
        Assert.Equal(g.TitleStatus with { Height = 0f }, HandbookLayout.Compute(30f, 500f, 0f).TitleStatus);
    }

    // ---- TitleStatusAfter ----------------------------------------------------------------------------------------------------------

    private static readonly HandbookRect DefaultTitleStatus = new(202f, 0f, 476f, 26f);

    [Theory]
    [InlineData(0f)]
    [InlineData(100f)]
    [InlineData(174f)] // 20 + 174 + 8 = 202: ends exactly at the status start
    public void TitleStatusAfterAShortTitleIsUnchanged(float titleWidth)
        => Assert.Equal(DefaultTitleStatus, HandbookLayout.TitleStatusAfter(DefaultTitleStatus, titleWidth));

    [Theory]
    [InlineData(175f, 203f, 475f)]
    [InlineData(300f, 328f, 350f)] // 20 + 300 + 8 = 328 .. 678
    [InlineData(650f, 678f, 0f)] // exactly at the right edge
    public void TitleStatusAfterALongTitleIsNarrowed(float titleWidth, float x, float width)
    {
        HandbookRect r = HandbookLayout.TitleStatusAfter(DefaultTitleStatus, titleWidth);
        Rect(r, x, 0f, width, 26f);
        Assert.Equal(DefaultTitleStatus.Right, r.Right);
    }

    [Theory]
    [InlineData(651f)]
    [InlineData(1000f)]
    [InlineData(float.MaxValue)]
    public void TitleStatusAfterAVeryLongTitleClampsTheWidthAtZero(float titleWidth)
        => Rect(HandbookLayout.TitleStatusAfter(DefaultTitleStatus, titleWidth), DefaultTitleStatus.Right, 0f, 0f, 26f);

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(-500f)]
    public void TitleStatusAfterABadTitleWidthCountsAsZero(float titleWidth)
    {
        Assert.Equal(DefaultTitleStatus, HandbookLayout.TitleStatusAfter(DefaultTitleStatus, titleWidth));
        // A status starting at 0: the bad width still counts as 0, so it starts at 20 + 0 + 8 = 28.
        var wide = new HandbookRect(0f, 0f, 100f, 26f);
        Rect(HandbookLayout.TitleStatusAfter(wide, titleWidth), 28f, 0f, 72f, 26f);
        Assert.Equal(HandbookLayout.TitleStatusAfter(wide, 0f), HandbookLayout.TitleStatusAfter(wide, titleWidth));
    }

    // ---- SearchTextSpacing -------------------------------------------------------------------------------------------------------

    [Fact]
    public void SearchTextSpacingDefault()
    {
        // 432 (search box right) - 405 (options button X): the button (24) and its right inset (3).
        Assert.Equal(27f, HandbookLayout.SearchTextSpacing(HandbookLayout.Compute()));
        Assert.Equal(27f, HandbookLayout.SearchTextSpacing(HandbookLayout.Compute(30f, 500f, 26f)));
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

    [Theory]
    [InlineData(0f)]
    [InlineData(1f)]
    [InlineData(4f)]
    [InlineData(6f)]
    [InlineData(30f)]
    [InlineData(229f)]
    [InlineData(230f)]
    [InlineData(233f)]
    [InlineData(500f)]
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

    [Theory]
    [InlineData(30f, 500f, 31f)]
    [InlineData(26f, 320f, 26f)]
    [InlineData(40f, 4096f, 0f)]
    [InlineData(0f, 0f, 0f)]
    public void RectsAreConsistent(float ch, float lh, float title)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title);
        float top = title + HandbookLayout.ContentGap;
        float mainRight = g.Width - HandbookLayout.Padding;

        // Search row: search box (input + options button), item category dropdown, result count.
        Assert.Equal(top, g.Search.Y);
        Assert.Equal(top, g.CategoryFilter.Y);
        Assert.Equal(top, g.ResultCount.Y);
        Assert.Equal(g.Search.Right + HandbookLayout.CategoryGap, g.CategoryFilter.X);
        Assert.Equal(HandbookLayout.CategoryWidth, g.CategoryFilter.Width);
        Assert.Equal(ch, g.CategoryFilter.Height);
        Assert.Equal(g.CategoryFilter.Right + HandbookLayout.ResultGap, g.ResultCount.X);
        Assert.Equal(mainRight, g.ResultCount.Right);

        // Search box: the input is the whole box; the square options button sits inside it at its right end.
        Assert.Equal(g.Search, g.SearchInput);
        Assert.Equal(g.SearchOptions.Height, g.SearchOptions.Width);
        Assert.True(g.SearchOptions.X >= g.SearchInput.X);
        Assert.True(g.SearchOptions.Right <= g.SearchInput.Right);
        Assert.True(g.SearchOptions.Y >= g.SearchInput.Y);
        Assert.True(g.SearchOptions.Bottom <= g.SearchInput.Bottom);
        Assert.Equal(g.SearchInput.Right - g.SearchOptions.X, HandbookLayout.SearchTextSpacing(g));

        // Status line: in the title bar, from the main area's left edge to TitleStatusGap before the title bar icons.
        Assert.Equal(0f, g.TitleStatus.Y);
        Assert.Equal(title, g.TitleStatus.Height);
        Assert.Equal(g.Search.X, g.TitleStatus.X);
        Assert.Equal(g.Width - HandbookLayout.TitleBarIconsWidth - HandbookLayout.TitleStatusGap, g.TitleStatus.Right);
        Assert.Equal(g.Width - 60f, g.TitleStatus.Right);

        // Well, list and scrollbar.
        Assert.Equal(g.Search.Bottom + HandbookLayout.SearchGap, g.ListWell.Y);
        Assert.Equal(g.ListWell.X + HandbookLayout.InsetPadding, g.List.X);
        Assert.Equal(g.ListWell.Y + HandbookLayout.InsetPadding, g.List.Y);
        Assert.Equal(g.ListWell.Right - HandbookLayout.InsetPadding, g.List.Right);
        Assert.Equal(g.ListWell.Bottom - HandbookLayout.InsetPadding, g.List.Bottom);
        Assert.Equal(lh, g.List.Height);
        Assert.Equal(HandbookLayout.ListWidth, g.List.Width);
        Assert.Equal(g.ListWell.Right + HandbookLayout.ScrollbarGap, g.ListScrollbar.X);
        Assert.Equal(g.ListWell.Y, g.ListScrollbar.Y);
        Assert.Equal(g.ListWell.Height, g.ListScrollbar.Height);
        Assert.Equal(mainRight, g.ListScrollbar.Right);

        // Nav column spans the main area; buttons in one row under it.
        Assert.Equal(g.Search.Y, g.Nav.Y);
        Assert.Equal(g.ListWell.Bottom, g.Nav.Bottom);
        Assert.Equal(g.Nav.Right + HandbookLayout.NavGap, g.Search.X);
        float by = g.Nav.Bottom + HandbookLayout.ButtonRowGap;
        foreach (HandbookRect button in new[] { g.Pause, g.Back, g.CloseHandbook, g.Overview, g.Close })
        {
            Assert.Equal(by, button.Y);
            Assert.Equal(ch, button.Height);
        }
        Assert.Equal(g.Nav.X, g.Pause.X);
        Assert.Equal(g.Nav.Width, g.Pause.Width);
        Assert.Equal(g.Search.X, g.Back.X);
        Assert.Equal(mainRight, g.CloseHandbook.Right);
        Assert.Equal(mainRight, g.Close.Right);
        Assert.Equal((g.Search.X + mainRight) / 2f, g.Overview.X + g.Overview.Width / 2f);
        Assert.Equal(by + ch + HandbookLayout.Padding, g.Height);

        // Detail page: same well as the list.
        Assert.Equal(g.ListWell, g.PageWell);
        Assert.Equal(g.List, g.Page);
        Assert.Equal(g.ListScrollbar, g.PageScrollbar);

        // Bookmark: right end of the search row.
        Assert.Equal(top, g.Bookmark.Y);
        Assert.Equal(ch, g.Bookmark.Height);
        Assert.Equal(HandbookLayout.BookmarkWidth, g.Bookmark.Width);
        Assert.Equal(mainRight, g.Bookmark.Right);
        Assert.Equal(g.ResultCount.Right, g.Bookmark.Right);
        Assert.True(g.Bookmark.X >= g.Search.Right);
    }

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

        HandbookGeometry g = HandbookLayout.Compute(bad, bad, bad);
        foreach (float v in new[] { g.Width, g.Height, g.List.Height, g.ListWell.Height, g.Search.Height, g.Nav.Y })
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

    // ---- SearchOptionsMenu -------------------------------------------------------------------------------------------------------

    public static readonly TheoryData<float, float, float> MenuGeometries = new()
    {
        { HandbookLayout.DefaultControlHeight, HandbookLayout.DefaultListHeight, 31f },
        { 30f, 500f, 26f },
        { 26f, 320f, 0f },
        { 40f, 4096f, 31f },
    };

    [Theory]
    [MemberData(nameof(MenuGeometries))]
    public void SearchOptionsMenuIsTheSearchBoxRowRightAligned(float ch, float lh, float title)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title);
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
    public void SearchOptionsMenuContainsTheOptionsButton(float ch, float lh, float title)
    {
        HandbookGeometry g = HandbookLayout.Compute(ch, lh, title);
        HandbookRect menu = HandbookLayout.SearchOptionsMenu(g, 160f);
        Assert.True(menu.X <= g.SearchOptions.X, $"{menu} / {g.SearchOptions}");
        Assert.True(menu.Right >= g.SearchOptions.Right, $"{menu} / {g.SearchOptions}");
        Assert.True(menu.Y <= g.SearchOptions.Y, $"{menu} / {g.SearchOptions}");
        Assert.True(menu.Bottom >= g.SearchOptions.Bottom, $"{menu} / {g.SearchOptions}");
    }

    [Fact]
    public void SearchOptionsMenuDefaultValues()
        => Rect(HandbookLayout.SearchOptionsMenu(HandbookLayout.Compute(), 160f), 272, 37, 160, 30); // 202 + 230 - 160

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

    [Fact]
    public void RectRightAndBottom()
    {
        var r = new HandbookRect(1f, 2f, 3f, 4f);
        Assert.Equal(4f, r.Right);
        Assert.Equal(6f, r.Bottom);
    }
}
