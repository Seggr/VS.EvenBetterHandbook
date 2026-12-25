using System;
using System.Collections.Generic;
using System.Globalization;
using EvenBetterHandbook.PageIndex;
using Xunit;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary><see cref="PageCompareReport"/>: the counts and the report file.</summary>
public sealed class PageCompareReportTests
{
    private static readonly PageComparison Same = new([], []);

    private static PageComparison Lost(string section = "addCreatedByInfo")
        => new([new PageSectionDifference(section, 3, 2, false, ["missing text \"a\nb\""])], []);

    private static PageComparison Random() => new([], [new PageSectionDifference("addDropsInfo", 1, 1, false, ["changed stacks"])]);

    private static PageCompareResult Result(string code, double full, double candidate, PageComparison comparison, string? error = null, int candidateStacks = 500,
        params string[] groups)
        => new(code, groups, new PageSideCost(full, 20000, new Dictionary<string, double> { ["addCreatedByInfo"] = full / 2, ["(other)"] = 1 }),
            new PageSideCost(candidate, candidateStacks, new Dictionary<string, double> { ["addCreatedByInfo"] = candidate / 2 })
            {
                StackReason = candidateStacks == 20000 ? PageFullListReason.NotListed : PageFullListReason.None, Recipes = error is null ? 12 : null,
            }, 7, comparison, error);

    private static PageCompareReport Filled()
    {
        var report = new PageCompareReport();
        report.Header.Add(("game", "1.22.7"));
        report.Add(Result("item-a", 100, 10, Same, groups: "tool"));
        report.Add(Result("item-b", 300, 30, Lost(), groups: ["tool", "container"]));
        report.Add(Result("item-c", 200, 20, Random()));
        report.Add(Result("item-d", 5, 5, Same, "NullReferenceException: x", 20000));
        report.Skipped.Add(("item-e", "no copy"));
        return report;
    }

    [Fact]
    public void OutcomesAreCountedOnce()
    {
        PageCompareReport report = Filled();
        Assert.Equal((1, 1, 1), (report.Different, report.Random, report.Failed));
        Assert.Contains("\ncompared=4 same=1 different=1 random=1 failed=1 skipped=1\n", report.Format());
    }

    [Fact]
    public void ALossOutweighsRandomContentAndErrors()
    {
        var both = new PageComparison(Lost().Different, Random().Unstable);
        Assert.Equal("different", Result("x", 1, 1, both).Outcome);
        Assert.Equal("different", Result("x", 1, 1, Lost("(error)"), "boom").Outcome);
        Assert.Equal("random", Result("x", 1, 1, Random()).Outcome);
        Assert.Equal("failed", Result("x", 1, 1, Same, "boom").Outcome);
        Assert.Equal("same", Result("x", 1, 1, Same).Outcome);
    }

    [Fact]
    public void MediansAreNearestRank()
    {
        Assert.Equal((100, 10), Filled().MedianMs);
        Assert.Equal((0, 0), new PageCompareReport().MedianMs);
    }

    [Fact]
    public void TheFileListsTimesSectionsListsAndPages()
    {
        string text = Filled().Format();
        Assert.StartsWith("EvenBetterHandbook page comparison\ngame=1.22.7\n", text);
        Assert.Contains("\nside=full pages=4 median=100.0 p95=300.0 max=300.0 total=605.0\n", text);
        Assert.Contains("\nside=candidate pages=4 median=10.0 p95=30.0 max=30.0 total=65.0\n", text);
        Assert.Contains("\nside=full group=container pages=1 median=300.0", text);
        Assert.Contains("\nside=full group=mixed pages=2 median=5.0", text);
        Assert.Contains("\nsection=addCreatedByInfo side=full pages=4 median=50.0", text);
        Assert.Contains("\nsection=(other) side=candidate pages=4 median=0.0", text);
        Assert.Contains("\nside=candidate median=500 p95=20000 max=20000\npagesWithFullList=1\npagesWithFullSections=0\n", text);
        Assert.Contains("looked through ==\nside=full median=0 p95=0 max=0\nside=candidate median=12 p95=12 max=12\n", text);
        Assert.Contains("\nlist=stacks reason=None pages=3\nlist=stacks reason=NotListed pages=1\nlist=recipes reason=None pages=3\n", text);
        Assert.Contains("\npage=item-b outcome=different fullMs=300.0 candidateMs=30.0 fullStacks=20000 candidateStacks=500 fullRecipes=- candidateRecipes=12 stackReason=None recipeReason=None components=7 groups=tool,container\n", text);
        Assert.Contains("\npage=item-d error=NullReferenceException: x\n", text);
        Assert.Contains("\npage=item-e reason=no copy\n", text);
        Assert.True(text.IndexOf("page=item-b outcome", StringComparison.Ordinal) < text.IndexOf("page=item-a outcome", StringComparison.Ordinal));
    }

    [Fact]
    public void DifferencesAndRandomContentAreSeparate()
    {
        string text = Filled().Format();
        int lost = text.IndexOf("== Differences", StringComparison.Ordinal), random = text.IndexOf("== Random content", StringComparison.Ordinal);
        int b = text.IndexOf("page=item-b section=addCreatedByInfo fullComponents=3 candidateComponents=2 orderOnly=false\n    missing text \"a\\nb\"\n", StringComparison.Ordinal);
        int c = text.IndexOf("page=item-c section=addDropsInfo", StringComparison.Ordinal);
        Assert.True(lost < b && b < random && random < c);
    }

    [Fact]
    public void AnEmptyReportStillFormats()
        => Assert.Contains("compared=0 same=0 different=0 random=0 failed=0 skipped=0", new PageCompareReport().Format());

    [Fact]
    public void NumbersIgnoreTheCulture()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Contains(" median=100.0 ", Filled().Format());
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void NullIsRejected() => Assert.Throws<ArgumentNullException>(() => new PageCompareReport().Add(null!));
}
