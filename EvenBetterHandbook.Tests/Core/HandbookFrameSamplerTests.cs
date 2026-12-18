using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookFrameSampler"/>: ignored values, buffer growth, the <see cref="HandbookFrameSampler.MaxStored"/> cap (running
/// count / max / slow-frame counters keep going, percentiles use the kept samples), repeatable summaries, adding after a summary, clearing.
/// </summary>
public sealed class HandbookFrameSamplerTests
{
    [Fact]
    public void DefaultsAreTheDocumentedOnes()
    {
        Assert.Equal(8192, HandbookFrameSampler.DefaultCapacity);
        Assert.Equal(1 << 20, HandbookFrameSampler.DefaultMaxStored);
        var sampler = new HandbookFrameSampler();
        Assert.Equal(1 << 20, sampler.MaxStored);
        Assert.Equal(0, sampler.Count);
        Assert.Equal(0, sampler.Stored);
    }

    [Fact]
    public void EmptySummaryIsAllZero()
    {
        var sampler = new HandbookFrameSampler(16);
        Assert.Equal(new HandbookFrameSummary(0, 0, 0, 0, 0, 0, 0), sampler.Summarize());
    }

    [Theory]
    [InlineData(-0.001)]
    [InlineData(-16.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NegativeAndNonFiniteValuesAreIgnored(double ms)
    {
        var sampler = new HandbookFrameSampler(16);
        sampler.Add(ms);
        Assert.Equal(0, sampler.Count);
        Assert.Equal(0, sampler.Stored);
        Assert.Equal(default, sampler.Summarize());

        sampler.Add(10);
        sampler.Add(ms);
        Assert.Equal(1, sampler.Count);
        Assert.Equal(1, sampler.Stored);
        Assert.Equal(new HandbookFrameSummary(1, 10, 10, 10, 10, 0, 0), sampler.Summarize());
    }

    [Fact]
    public void ZeroIsAFrame()
    {
        var sampler = new HandbookFrameSampler(16);
        sampler.Add(0);
        Assert.Equal(1, sampler.Count);
        Assert.Equal(new HandbookFrameSummary(1, 0, 0, 0, 0, 0, 0), sampler.Summarize());
    }

    [Fact]
    public void GrowsPastTheInitialCapacity()
    {
        var sampler = new HandbookFrameSampler(16);
        // 100 frames 1..100 added in a scrambled order.
        for (int i = 0; i < 100; i++)
        {
            sampler.Add((i * 37) % 100 + 1);
        }
        Assert.Equal(100, sampler.Count);
        Assert.Equal(100, sampler.Stored);
        HandbookFrameSummary s = sampler.Summarize();
        Assert.Equal(new HandbookFrameSummary(100, 50, 95, 99, 100, 67, 50), s);
    }

    [Fact]
    public void SlowFrameThresholdsAreStrict()
    {
        var sampler = new HandbookFrameSampler(16);
        sampler.Add(33.0);
        sampler.Add(50.0);
        sampler.Add(33.0001);
        sampler.Add(50.0001);
        HandbookFrameSummary s = sampler.Summarize();
        Assert.Equal(3, s.Over33); // 50, 33.0001, 50.0001
        Assert.Equal(1, s.Over50); // 50.0001
    }

    [Fact]
    public void BeyondMaxStoredCountersKeepCountingButPercentilesUseKeptSamples()
    {
        var sampler = new HandbookFrameSampler(16, 20);
        Assert.Equal(20, sampler.MaxStored);
        for (int i = 1; i <= 20; i++)
        {
            sampler.Add(i);
        }
        Assert.Equal(20, sampler.Count);
        Assert.Equal(20, sampler.Stored);

        sampler.Add(1000);
        sampler.Add(40);
        sampler.Add(0.5);
        Assert.Equal(23, sampler.Count);
        Assert.Equal(20, sampler.Stored);

        HandbookFrameSummary s = sampler.Summarize();
        Assert.Equal(23, s.Count);
        Assert.Equal(10.0, s.P50); // over the kept 1..20: rank 10
        Assert.Equal(19.0, s.P95); // rank 19
        Assert.Equal(20.0, s.P99); // rank ceil(19.8) = 20
        Assert.Equal(1000.0, s.Max); // the max counts every frame
        Assert.Equal(2, s.Over33); // 1000, 40
        Assert.Equal(1, s.Over50); // 1000
    }

    [Fact]
    public void MaxStoredBelowTheMinimumCapacityStillCaps()
    {
        var sampler = new HandbookFrameSampler(16, 4);
        Assert.Equal(4, sampler.MaxStored);
        for (int i = 1; i <= 10; i++)
        {
            sampler.Add(i);
        }
        Assert.Equal(10, sampler.Count);
        Assert.Equal(4, sampler.Stored);
        HandbookFrameSummary s = sampler.Summarize();
        Assert.Equal(new HandbookFrameSummary(10, 2, 4, 4, 10, 0, 0), s);
    }

    [Fact]
    public void SummarizeIsRepeatable()
    {
        var sampler = new HandbookFrameSampler(16);
        foreach (double ms in new[] { 16.0, 70.0, 8.0, 40.0, 12.0 })
        {
            sampler.Add(ms);
        }
        HandbookFrameSummary first = sampler.Summarize();
        HandbookFrameSummary second = sampler.Summarize();
        Assert.Equal(first, second);
        Assert.Equal(new HandbookFrameSummary(5, 16, 70, 70, 70, 2, 1), first);
        Assert.Equal(5, sampler.Count);
        Assert.Equal(5, sampler.Stored);
    }

    [Fact]
    public void AddAfterSummarizeStillWorks()
    {
        var sampler = new HandbookFrameSampler(16);
        sampler.Add(5);
        sampler.Add(1);
        sampler.Add(3);
        Assert.Equal(new HandbookFrameSummary(3, 3, 5, 5, 5, 0, 0), sampler.Summarize());

        sampler.Add(2);
        sampler.Add(4);
        sampler.Add(60);
        HandbookFrameSummary s = sampler.Summarize();
        Assert.Equal(6, s.Count);
        Assert.Equal(3.0, s.P50); // 1 2 3 4 5 60: rank 3
        Assert.Equal(60.0, s.P95);
        Assert.Equal(60.0, s.Max);
        Assert.Equal(1, s.Over33);
        Assert.Equal(1, s.Over50);
    }

    [Fact]
    public void AddAfterSummarizeGrowsTheBuffer()
    {
        var sampler = new HandbookFrameSampler(16);
        for (int i = 16; i >= 1; i--)
        {
            sampler.Add(i);
        }
        Assert.Equal(8.0, sampler.Summarize().P50);
        for (int i = 32; i >= 17; i--)
        {
            sampler.Add(i);
        }
        HandbookFrameSummary s = sampler.Summarize();
        Assert.Equal(32, s.Count);
        Assert.Equal(32, sampler.Stored);
        Assert.Equal(16.0, s.P50);
        Assert.Equal(31.0, s.P95); // rank ceil(30.4) = 31
        Assert.Equal(32.0, s.Max);
    }

    [Fact]
    public void ClearResetsEverything()
    {
        var sampler = new HandbookFrameSampler(16, 20);
        for (int i = 0; i < 30; i++)
        {
            sampler.Add(100);
        }
        sampler.Clear();
        Assert.Equal(0, sampler.Count);
        Assert.Equal(0, sampler.Stored);
        Assert.Equal(20, sampler.MaxStored);
        Assert.Equal(default, sampler.Summarize());

        sampler.Add(5);
        sampler.Add(7);
        Assert.Equal(2, sampler.Count);
        Assert.Equal(2, sampler.Stored);
        // The max, the slow-frame counters and the kept samples start over.
        Assert.Equal(new HandbookFrameSummary(2, 5, 7, 7, 7, 0, 0), sampler.Summarize());
    }
}
