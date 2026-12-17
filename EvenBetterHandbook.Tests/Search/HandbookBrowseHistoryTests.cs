using System;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookBrowseHistory"/> against vanilla VS 1.22.7 <c>GuiDialogHandbook</c>: <c>OpenDetailPageFor</c> (no push when
/// the same page is on top), <c>onLeftClickListElement</c> (always pushes), <c>Search(text)</c> (no push when the same search is on
/// top), <c>OnButtonBack</c> (pop, show the new top or the overview) and the Overview button / tab click (clear).
/// </summary>
public sealed class HandbookBrowseHistoryTests
{
    [Fact]
    public void StartsEmptyShowingTheOverview()
    {
        var history = new HandbookBrowseHistory();
        Assert.Equal(0, history.Count);
        Assert.Null(history.Top);
        Assert.True(history.ShowsOverview);
        Assert.False(history.CanGoBack);
    }

    [Fact]
    public void PushPageSkipsTheSamePageOnTop()
    {
        var history = new HandbookBrowseHistory();
        Assert.True(history.PushPage("item-ingot-iron"));
        Assert.False(history.PushPage("item-ingot-iron"));
        Assert.Equal(1, history.Count);

        Assert.True(history.PushPage("item-ore-iron"));
        // Only the top is compared (vanilla peeks): going back to an earlier page pushes it again.
        Assert.True(history.PushPage("item-ingot-iron"));
        Assert.Equal(3, history.Count);
        Assert.Equal("item-ingot-iron", history.Top!.PageCode);
    }

    [Fact]
    public void PushPageIsOrdinal()
    {
        var history = new HandbookBrowseHistory();
        Assert.True(history.PushPage("craftinginfo-knapping"));
        Assert.True(history.PushPage("CraftingInfo-Knapping"));
        Assert.Equal(2, history.Count);
    }

    [Fact]
    public void PushPageOverASearchStepPushes()
    {
        // Vanilla compares the page object; a search step has none, so a page always pushes over it.
        var history = new HandbookBrowseHistory();
        Assert.True(history.PushSearch("iron"));
        Assert.True(history.PushPage("iron"));
        Assert.Equal(2, history.Count);
        Assert.False(history.Top!.IsSearch);
    }

    [Fact]
    public void PushListClickAlwaysPushesEvenTheSamePage()
    {
        var history = new HandbookBrowseHistory();
        history.PushListClick("item-ingot-iron");
        history.PushListClick("item-ingot-iron");
        Assert.Equal(2, history.Count);
        Assert.False(history.PushPage("item-ingot-iron"));
        Assert.Equal(2, history.Count);
    }

    [Fact]
    public void PushSearchSkipsTheSameSearchOnTopAndReportsWhetherItPushed()
    {
        var history = new HandbookBrowseHistory();
        Assert.True(history.PushSearch("iron"));
        Assert.False(history.PushSearch("iron"));
        Assert.Equal(1, history.Count);
        Assert.True(history.PushSearch("Iron")); // ordinal, like vanilla's string ==
        Assert.True(history.PushSearch("copper"));
        Assert.True(history.PushSearch("iron"));
        Assert.Equal(4, history.Count);
        Assert.Equal("iron", history.Top!.SearchText);
        Assert.Null(history.Top.PageCode);
    }

    [Fact]
    public void PushSearchOverAPageStepPushes()
    {
        var history = new HandbookBrowseHistory();
        history.PushPage("iron");
        Assert.True(history.PushSearch("iron"));
        Assert.Equal(2, history.Count);
    }

    [Fact]
    public void PushSearchOfTheEmptyTextIsAStepToo()
    {
        var history = new HandbookBrowseHistory();
        Assert.True(history.PushSearch(""));
        Assert.False(history.PushSearch(""));
        Assert.Equal(1, history.Count);
        Assert.True(history.Top!.IsSearch);
    }

    [Fact]
    public void BackReturnsTheNewTopThenNullAndNeverThrowsWhenEmpty()
    {
        var history = new HandbookBrowseHistory();
        Assert.Null(history.Back());

        history.PushPage("a");
        history.PushPage("b");
        history.PushSearch("x");

        HandbookHistoryEntry? top = history.Back();
        Assert.NotNull(top);
        Assert.Equal("b", top!.PageCode);
        Assert.Same(history.Top, top);
        Assert.False(history.ShowsOverview);

        Assert.Equal("a", history.Back()!.PageCode);
        Assert.Null(history.Back()); // popped the last step: the overview shows with the current search text
        Assert.Equal(0, history.Count);
        Assert.True(history.ShowsOverview);
        Assert.Null(history.Back());
        Assert.Equal(0, history.Count);
    }

    [Fact]
    public void BackToASearchStepShowsTheOverview()
    {
        var history = new HandbookBrowseHistory();
        history.PushSearch("ore");
        history.PushPage("item-ore-iron");
        Assert.False(history.ShowsOverview);

        HandbookHistoryEntry? top = history.Back();
        Assert.True(top!.IsSearch);
        Assert.Equal("ore", top.SearchText);
        Assert.True(history.ShowsOverview);
        Assert.True(history.CanGoBack);
    }

    [Fact]
    public void ShowsOverviewWhenEmptyOrASearchIsOnTop()
    {
        var history = new HandbookBrowseHistory();
        Assert.True(history.ShowsOverview);
        history.PushPage("a");
        Assert.False(history.ShowsOverview);
        history.PushSearch("a");
        Assert.True(history.ShowsOverview);
        history.PushListClick("b");
        Assert.False(history.ShowsOverview);
    }

    [Fact]
    public void CanGoBackWheneverThereIsAStep()
    {
        var history = new HandbookBrowseHistory();
        Assert.False(history.CanGoBack);
        history.PushSearch("x");
        Assert.True(history.CanGoBack);
        history.Back();
        Assert.False(history.CanGoBack);
        history.PushListClick("a");
        Assert.True(history.CanGoBack);
    }

    [Fact]
    public void ClearEmptiesTheHistory()
    {
        var history = new HandbookBrowseHistory();
        history.PushPage("a");
        history.PushSearch("b");
        history.PushListClick("c");
        history.Clear();
        Assert.Equal(0, history.Count);
        Assert.Null(history.Top);
        Assert.True(history.ShowsOverview);
        Assert.False(history.CanGoBack);
        Assert.True(history.PushPage("c")); // nothing on top any more
    }

    [Fact]
    public void NullArgumentsThrow()
    {
        var history = new HandbookBrowseHistory();
        Assert.Throws<ArgumentNullException>(() => history.PushPage(null!));
        Assert.Throws<ArgumentNullException>(() => history.PushListClick(null!));
        Assert.Throws<ArgumentNullException>(() => history.PushSearch(null!));
        Assert.Equal(0, history.Count);
        Assert.Throws<ArgumentNullException>(() => new HandbookHistoryEntry(null!));
        Assert.Throws<ArgumentNullException>(() => HandbookHistoryEntry.ForSearch(null!));
    }

    [Fact]
    public void EntriesArePageOrSearchStepsStartingUnscrolled()
    {
        var page = new HandbookHistoryEntry("item-ingot-iron");
        Assert.Equal("item-ingot-iron", page.PageCode);
        Assert.Null(page.SearchText);
        Assert.False(page.IsSearch);
        Assert.Equal(0f, page.PosY);

        HandbookHistoryEntry search = HandbookHistoryEntry.ForSearch("iron");
        Assert.Null(search.PageCode);
        Assert.Equal("iron", search.SearchText);
        Assert.True(search.IsSearch);
        Assert.Equal(0f, search.PosY);
    }

    [Fact]
    public void PosYIsRememberedPerStep()
    {
        var history = new HandbookBrowseHistory();
        history.PushPage("a");
        history.Top!.PosY = 120f;
        history.PushPage("b");
        Assert.Equal(0f, history.Top!.PosY);
        Assert.Equal(120f, history.Back()!.PosY);
    }
}
