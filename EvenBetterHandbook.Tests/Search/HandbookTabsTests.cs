using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookTabs"/> against vanilla VS 1.22.7: <c>GuiDialogHandbook.loadEntries</c> (custom page categories in a
/// HashSet, first-seen order, then <c>hashSet.Add("stack")</c>) and <c>GuiDialogSurvivalHandbook.genTabs</c> (Tutorials, Everything
/// with PaddingTop 20, <c>categoryCodes.Remove("tutorial")</c>, one tab per remaining code; current tab Tutorials for "tutorial",
/// else Everything unless a category tab matches).
/// </summary>
public sealed class HandbookTabsTests
{
    private static string?[] Codes(IReadOnlyList<HandbookTab> tabs) => tabs.Select(t => t.CategoryCode).ToArray();

    [Fact]
    public void Constants()
    {
        Assert.Equal("tutorial", HandbookTabs.Tutorial);
        Assert.Equal("stack", HandbookTabs.Stack);
        Assert.Equal(20f, HandbookTabs.EverythingGap);
    }

    [Fact]
    public void NoCustomPagesGivesTutorialsEverythingStack()
    {
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(Array.Empty<string?>());
        Assert.Equal(
            new[]
            {
                new HandbookTab("tutorial", "handbook-category-tutorials"),
                new HandbookTab(null, "handbook-category-everything", 20f),
                new HandbookTab("stack", "handbook-category-stack"),
            },
            tabs);
    }

    [Fact]
    public void OnlyTheEverythingTabHasAGap()
    {
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(new[] { "guide", "mod-extra" });
        Assert.Equal(new[] { 0f, 20f, 0f, 0f, 0f }, tabs.Select(t => t.GapBefore).ToArray());
    }

    [Fact]
    public void CustomCategoriesInFirstSeenOrderThenStackOnceLast()
    {
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(new[] { "guide", "mod-extra", "guide", "alpha", "mod-extra" });
        Assert.Equal(new[] { "tutorial", null, "guide", "mod-extra", "alpha", "stack" }, Codes(tabs));
        Assert.Equal(
            new[]
            {
                "handbook-category-tutorials", "handbook-category-everything", "handbook-category-guide", "handbook-category-mod-extra",
                "handbook-category-alpha", "handbook-category-stack",
            },
            tabs.Select(t => t.LangKey).ToArray());
    }

    [Fact]
    public void NotSortedAlphabetically()
    {
        Assert.Equal(new[] { "tutorial", null, "zeta", "alpha", "stack" }, Codes(HandbookTabs.For(new[] { "zeta", "alpha" })));
    }

    [Fact]
    public void NullCodesAreSkipped()
    {
        Assert.Equal(new[] { "tutorial", null, "guide", "stack" }, Codes(HandbookTabs.For(new[] { null, "guide", null })));
        Assert.Single(HandbookTabs.For(new string?[] { null, null }), t => t.CategoryCode is null);
    }

    [Fact]
    public void TutorialIsRemovedFromTheTail()
    {
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(new[] { "tutorial", "guide", "tutorial" });
        Assert.Equal(new[] { "tutorial", null, "guide", "stack" }, Codes(tabs));
        Assert.Single(tabs, t => t.CategoryCode == "tutorial");
        Assert.Equal("handbook-category-tutorials", tabs[0].LangKey); // never handbook-category-tutorial
    }

    [Fact]
    public void StackUsedByACustomPageAppearsOnceAtItsFirstSeenPlace()
    {
        // Vanilla's hashSet.Add("stack") is a no-op when a custom page already used it: the tab keeps its first-seen position.
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(new[] { "guide", "stack", "mod-extra", "stack" });
        Assert.Equal(new[] { "tutorial", null, "guide", "stack", "mod-extra" }, Codes(tabs));
        Assert.Single(tabs, t => t.CategoryCode == "stack");
    }

    [Fact]
    public void CodesAreOrdinal()
    {
        Assert.Equal(new[] { "tutorial", null, "Guide", "guide", "Stack", "stack" },
            Codes(HandbookTabs.For(new[] { "Guide", "guide", "Stack" })));
    }

    [Fact]
    public void EnumeratesTheSourceOnce()
    {
        int pulls = 0;
        IEnumerable<string?> Source()
        {
            pulls++;
            yield return "guide";
        }
        HandbookTabs.For(Source());
        Assert.Equal(1, pulls);
    }

    [Fact]
    public void ForNullThrows() => Assert.Throws<ArgumentNullException>(() => HandbookTabs.For(null!));

    [Fact]
    public void IndexOfFindsTheTabWithThatCode()
    {
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(new[] { "guide", "mod-extra" });
        Assert.Equal(0, HandbookTabs.IndexOf(tabs, "tutorial"));
        Assert.Equal(2, HandbookTabs.IndexOf(tabs, "guide"));
        Assert.Equal(3, HandbookTabs.IndexOf(tabs, "mod-extra"));
        Assert.Equal(4, HandbookTabs.IndexOf(tabs, "stack"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    [InlineData("")]
    [InlineData("Guide")]
    [InlineData("tutorials")]
    public void IndexOfFallsBackToEverything(string? code)
    {
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(new[] { "guide" });
        Assert.Equal(1, HandbookTabs.IndexOf(tabs, code));
        Assert.Null(tabs[1].CategoryCode);
    }

    [Fact]
    public void IndexOfOnAnEmptyOrSingleTabListIsZero()
    {
        Assert.Equal(0, HandbookTabs.IndexOf(Array.Empty<HandbookTab>(), null));
        Assert.Equal(0, HandbookTabs.IndexOf(Array.Empty<HandbookTab>(), "stack"));
        Assert.Equal(0, HandbookTabs.IndexOf(new[] { new HandbookTab("tutorial", "handbook-category-tutorials") }, "stack"));
    }

    [Fact]
    public void IndexOfNullListThrows() => Assert.Throws<ArgumentNullException>(() => HandbookTabs.IndexOf(null!, "stack"));

    [Fact]
    public void BookmarksTabFollowsEverything()
    {
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(new[] { "guide", "mod-extra" }, bookmarks: true);
        Assert.Equal(new string?[] { "tutorial", null, "bookmarks", "guide", "mod-extra", "stack" }, Codes(tabs));
        Assert.Equal(new HandbookTab("bookmarks", "evenbetterhandbook:tab-bookmarks"), tabs[2]);
        Assert.Equal(0f, tabs[2].GapBefore);
        Assert.Equal("bookmarks", HandbookTabs.Bookmarks);
        Assert.Equal("evenbetterhandbook:tab-bookmarks", HandbookTabs.BookmarksLangKey);
        Assert.Equal(2, HandbookTabs.IndexOf(tabs, HandbookTabs.Bookmarks));
    }

    [Fact]
    public void BookmarksTabWithNoCustomPages()
    {
        Assert.Equal(new string?[] { "tutorial", null, "bookmarks", "stack" }, Codes(HandbookTabs.For(Array.Empty<string?>(), bookmarks: true)));
    }

    [Fact]
    public void CustomBookmarksCategoryIsDroppedWhenTheBookmarksTabIsShown()
    {
        IReadOnlyList<HandbookTab> tabs = HandbookTabs.For(new[] { "bookmarks", "guide", "bookmarks" }, bookmarks: true);
        Assert.Equal(new string?[] { "tutorial", null, "bookmarks", "guide", "stack" }, Codes(tabs));
        Assert.Single(tabs, t => t.CategoryCode == "bookmarks");
        Assert.DoesNotContain(tabs, t => t.LangKey == "handbook-category-bookmarks");
    }

    [Fact]
    public void WithoutBookmarksTheTabsAreUnchanged()
    {
        string?[] categories = { "guide", "bookmarks", "tutorial", "mod-extra" };
        IReadOnlyList<HandbookTab> plain = HandbookTabs.For(categories);
        Assert.Equal(plain, HandbookTabs.For(categories, bookmarks: false));
        Assert.Equal(new string?[] { "tutorial", null, "guide", "bookmarks", "mod-extra", "stack" }, Codes(plain));
        Assert.Contains(new HandbookTab("bookmarks", "handbook-category-bookmarks"), plain);
        Assert.DoesNotContain(plain, t => t.LangKey == HandbookTabs.BookmarksLangKey);
    }
}
