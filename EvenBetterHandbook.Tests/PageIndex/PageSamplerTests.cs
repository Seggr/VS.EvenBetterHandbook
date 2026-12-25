using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.PageIndex;
using Xunit;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary><see cref="PageSampler"/>: which pages a comparison takes.</summary>
public sealed class PageSamplerTests
{
    private static List<PageSampleItem> Items(int count, int every, params string[] facets)
        => Enumerable.Range(0, count).Select(i => new PageSampleItem(i, "item-" + i, [facets[i % facets.Length]], i % every == 0)).ToList();

    [Fact]
    public void EveryAlwaysPageComesOnTopOfTheSpread()
    {
        List<PageSampleItem> items = Items(1000, 10, "a", "b", "c");
        List<PageSampleItem> sample = PageSampler.Select(items, 50, withAlways: true);
        Assert.Equal(150, sample.Count);
        Assert.Equal(100, sample.Count(i => i.Always));
        Assert.Equal(sample.Count, sample.Select(i => i.Code).Distinct().Count());
    }

    [Fact]
    public void WithoutAlwaysOnlyTheSpreadIsTaken()
        => Assert.Equal(50, PageSampler.Select(Items(1000, 10, "a", "b"), 50, withAlways: false).Count);

    [Fact]
    public void ASmallSpreadShowsEveryFacet()
    {
        var items = Enumerable.Range(0, 500).Select(i => new PageSampleItem(i, "item-" + i, ["mod " + (i < 495 ? "game" : "rare" + i)], false)).ToList();
        List<PageSampleItem> sample = PageSampler.Select(items, 6, withAlways: false);
        Assert.Equal(6, sample.Select(i => i.Facets[0]).Distinct().Count());
    }

    [Fact]
    public void AFacetShownByAnEarlierPickWaitsForTheNextRound()
    {
        PageSampleItem[] items = [new(0, "both", ["a", "b"], false), new(1, "c", ["c"], false)];
        Assert.Equal(["both", "c"], PageSampler.Select(items, 2, false).Select(i => i.Code).Order());
    }

    [Fact]
    public void TheSampleDoesNotDependOnTheOrderOfThePages()
    {
        List<PageSampleItem> items = Items(300, 7, "a", "b", "c", "d");
        List<string> first = PageSampler.Select(items, 40, true).Select(i => i.Code).ToList();
        items.Reverse();
        Assert.Equal(first, PageSampler.Select(items, 40, true).Select(i => i.Code));
    }

    [Fact]
    public void AStoppedRunHasSeenAMix()
    {
        List<PageSampleItem> sample = PageSampler.Select(Items(1000, 2, "a"), 500, true);
        int early = sample.Take(200).Count(i => i.Always);
        Assert.InRange(early, 60, 140);
    }

    [Fact]
    public void AskingForMoreThanThereIsGivesAll()
    {
        Assert.Equal(30, PageSampler.Select(Items(30, 5, "a", "b"), 1000, true).Count);
        Assert.Equal(30, PageSampler.Select(Items(30, 5, "a", "b"), 1000, false).Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void NoSpreadLeavesTheAlwaysPages(int spread)
    {
        Assert.Equal(6, PageSampler.Select(Items(30, 5, "a"), spread, true).Count);
        Assert.Empty(PageSampler.Select(Items(30, 5, "a"), spread, false));
    }

    [Fact]
    public void OfPagesWithOneCodeTheLastCounts()
    {
        PageSampleItem[] items = [new(0, "same", ["a"], false), new(1, "same", ["a"], false)];
        Assert.Equal(1, Assert.Single(PageSampler.Select(items, 5, false)).Index);
    }

    [Fact]
    public void PagesWithoutFacetsAreSampledToo()
        => Assert.Equal(2, PageSampler.Select([new(0, "x", [], false), new(1, "y", [], false)], 2, false).Count);

    [Fact]
    public void NullIsRejected() => Assert.Throws<ArgumentNullException>(() => PageSampler.Select(null!, 1, true));
}
