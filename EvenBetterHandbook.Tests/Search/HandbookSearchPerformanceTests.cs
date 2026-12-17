using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>Timing tests run alone (no parallel CPU contention).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SearchPerformanceCollection
{
    public const string Name = "Handbook search performance";
}

/// <summary>
/// Handbook search performance with generous bounds (run alone, warm): 20k pages index in under 5 s and a selective query answers in
/// under 50 ms. Filter out with <c>-Target "Category!=Performance"</c>, run alone with <c>-Target "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
[Collection(SearchPerformanceCollection.Name)]
public sealed class HandbookSearchPerformanceTests
{
    private static readonly List<HandbookEntry> Pages = HandbookCorpus.Generate(20_000, seed: 2026);

    private static void WarmUp()
    {
        // JIT + Lucene static initialisation on a small index.
        using HandbookIndex warm = HandbookCorpus.BuildIndex(HandbookCorpus.Generate(500, seed: 3));
        warm.Search(new HandbookQuery { Text = "iron ingot" });
        warm.Search(new HandbookQuery { Text = "pickaxw" });
        warm.Suggest(new HandbookQuery { Text = "pickaxw" });
    }

    [Fact]
    public void TwentyThousandPagesIndexUnderFiveSecondsWarm()
    {
        WarmUp();
        var watch = Stopwatch.StartNew();
        using HandbookIndex index = HandbookCorpus.BuildIndex(Pages);
        watch.Stop();
        Assert.Equal(Pages.Count, index.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"indexing {Pages.Count} pages took {watch.Elapsed.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void SelectiveQueryAnswersUnderFiftyMilliseconds()
    {
        WarmUp();
        using HandbookIndex index = HandbookCorpus.BuildIndex(Pages);
        // "longer" only occurs in one special page title (the ~100 long-run pages are always candidates and get re-ranked too).
        var query = new HandbookQuery { Text = "longer" };
        HandbookResults first = index.Search(query);
        Assert.Equal(HandbookSearchPath.Lucene, first.Path);
        Assert.InRange(first.TotalHits, 1, 100);

        var times = new List<double>();
        for (int i = 0; i < 7; i++)
        {
            var watch = Stopwatch.StartNew();
            index.Search(query);
            watch.Stop();
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        double median = times.OrderBy(t => t).ElementAt(times.Count / 2);
        Assert.True(median < 50, $"selective query median {median:F1} ms (runs: {string.Join(", ", times.Select(t => t.ToString("F1")))})");
    }
}
