using System;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookFrameStats.Percentile"/> (nearest rank, clamped percentile, NaN as 0) and <see cref="HandbookFrameStats.Summarize"/>
/// (sorts in place, strict slow-frame thresholds).
/// </summary>
public sealed class HandbookFrameStatsTests
{
    private static float[] Range(int from, int to)
    {
        var values = new float[to - from + 1];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = from + i;
        }
        return values;
    }

    [Fact]
    public void ThresholdsAreThirtyThreeAndFifty()
    {
        Assert.Equal(33.0, HandbookFrameStats.SlowFrameMs);
        Assert.Equal(50.0, HandbookFrameStats.VerySlowFrameMs);
    }

    [Fact]
    public void PercentileOfNothingIsZero()
    {
        Assert.Equal(0.0, HandbookFrameStats.Percentile(ReadOnlySpan<float>.Empty, 50));
        Assert.Equal(0.0, HandbookFrameStats.Percentile(ReadOnlySpan<float>.Empty, 0));
        Assert.Equal(0.0, HandbookFrameStats.Percentile(ReadOnlySpan<float>.Empty, 100));
        Assert.Equal(0.0, HandbookFrameStats.Percentile(ReadOnlySpan<float>.Empty, double.NaN));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(50.0)]
    [InlineData(95.0)]
    [InlineData(99.0)]
    [InlineData(100.0)]
    [InlineData(-10.0)]
    [InlineData(250.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void PercentileOfOneSampleIsThatSample(double percentile)
        => Assert.Equal(7.5, HandbookFrameStats.Percentile(new float[] { 7.5f }, percentile));

    [Theory]
    [InlineData(0.0, 1.0)] // rank ceil(0) = 0, clamped to 1
    [InlineData(10.0, 1.0)] // rank 1
    [InlineData(11.0, 2.0)] // rank ceil(1.1) = 2
    [InlineData(50.0, 5.0)] // rank 5
    [InlineData(51.0, 6.0)] // rank ceil(5.1) = 6
    [InlineData(90.0, 9.0)] // rank 9
    [InlineData(95.0, 10.0)] // rank ceil(9.5) = 10
    [InlineData(99.0, 10.0)] // rank ceil(9.9) = 10
    [InlineData(100.0, 10.0)] // rank 10
    public void PercentileIsTheNearestRankOfTen(double percentile, double expected)
        => Assert.Equal(expected, HandbookFrameStats.Percentile(Range(1, 10), percentile));

    [Theory]
    [InlineData(0.0, 1.0)]
    [InlineData(1.0, 1.0)]
    [InlineData(50.0, 50.0)]
    [InlineData(95.0, 95.0)]
    [InlineData(99.0, 99.0)]
    [InlineData(99.5, 100.0)]
    [InlineData(100.0, 100.0)]
    public void PercentileIsTheNearestRankOfAHundred(double percentile, double expected)
        => Assert.Equal(expected, HandbookFrameStats.Percentile(Range(1, 100), percentile));

    [Theory]
    [InlineData(-0.001, 1.0)]
    [InlineData(-50.0, 1.0)]
    [InlineData(double.NegativeInfinity, 1.0)]
    [InlineData(double.NaN, 1.0)] // NaN counts as 0
    [InlineData(100.001, 10.0)]
    [InlineData(1000.0, 10.0)]
    [InlineData(double.PositiveInfinity, 10.0)]
    public void OutOfRangePercentileIsClamped(double percentile, double expected)
        => Assert.Equal(expected, HandbookFrameStats.Percentile(Range(1, 10), percentile));

    [Fact]
    public void PercentileOfThreeUsesCeilingRanks()
    {
        float[] sorted = { 2f, 4f, 8f };
        Assert.Equal(2.0, HandbookFrameStats.Percentile(sorted, 33)); // ceil(0.99) = 1
        Assert.Equal(4.0, HandbookFrameStats.Percentile(sorted, 34)); // ceil(1.02) = 2
        Assert.Equal(4.0, HandbookFrameStats.Percentile(sorted, 50)); // ceil(1.5) = 2
        Assert.Equal(8.0, HandbookFrameStats.Percentile(sorted, 67)); // ceil(2.01) = 3
    }

    [Fact]
    public void SummarizeOfNothingIsDefault()
    {
        HandbookFrameSummary s = HandbookFrameStats.Summarize(Span<float>.Empty);
        Assert.Equal(default, s);
        Assert.Equal(new HandbookFrameSummary(0, 0, 0, 0, 0, 0, 0), s);
    }

    [Fact]
    public void SummarizeSortsInPlace()
    {
        float[] samples = { 50f, 10f, 33f, 50.5f, 33.25f, 20f, 100f };
        HandbookFrameStats.Summarize(samples);
        Assert.Equal(new[] { 10f, 20f, 33f, 33.25f, 50f, 50.5f, 100f }, samples);
    }

    [Fact]
    public void SummarizeOfAKnownSet()
    {
        float[] samples = { 50f, 10f, 33f, 50.5f, 33.25f, 20f, 100f };
        HandbookFrameSummary s = HandbookFrameStats.Summarize(samples);
        Assert.Equal(7, s.Count);
        Assert.Equal(33.25, s.P50); // rank ceil(3.5) = 4
        Assert.Equal(100.0, s.P95); // rank ceil(6.65) = 7
        Assert.Equal(100.0, s.P99); // rank 7
        Assert.Equal(100.0, s.Max);
        Assert.Equal(4, s.Over33); // 33.25, 50, 50.5, 100 (33 itself is not over)
        Assert.Equal(2, s.Over50); // 50.5, 100 (50 itself is not over)
    }

    [Fact]
    public void ExactThresholdsAreNotCounted()
    {
        HandbookFrameSummary s = HandbookFrameStats.Summarize(new float[] { 33f, 33f, 50f, 50f });
        Assert.Equal(2, s.Over33); // only the two 50s are over 33
        Assert.Equal(0, s.Over50);

        HandbookFrameSummary atThirtyThree = HandbookFrameStats.Summarize(new float[] { 33f });
        Assert.Equal(0, atThirtyThree.Over33);
        Assert.Equal(0, atThirtyThree.Over50);
    }

    [Fact]
    public void SummarizeOfOneSample()
    {
        HandbookFrameSummary s = HandbookFrameStats.Summarize(new float[] { 60f });
        Assert.Equal(new HandbookFrameSummary(1, 60, 60, 60, 60, 1, 1), s);
    }

    [Fact]
    public void SummarizeOfAllFastFramesCountsNoSlowOnes()
    {
        HandbookFrameSummary s = HandbookFrameStats.Summarize(Range(1, 30));
        Assert.Equal(30, s.Count);
        Assert.Equal(15.0, s.P50);
        Assert.Equal(29.0, s.P95); // rank ceil(28.5) = 29
        Assert.Equal(30.0, s.P99); // rank ceil(29.7) = 30
        Assert.Equal(30.0, s.Max);
        Assert.Equal(0, s.Over33);
        Assert.Equal(0, s.Over50);
    }

    [Fact]
    public void SummaryIsAValueRecord()
    {
        var a = new HandbookFrameSummary(3, 1.5, 2.5, 3.5, 4.5, 2, 1);
        var b = new HandbookFrameSummary(3, 1.5, 2.5, 3.5, 4.5, 2, 1);
        Assert.Equal(a, b);
        Assert.NotEqual(a, a with { Over50 = 0 });
        Assert.Equal(3, a.Count);
        Assert.Equal(1.5, a.P50);
        Assert.Equal(2.5, a.P95);
        Assert.Equal(3.5, a.P99);
        Assert.Equal(4.5, a.Max);
        Assert.Equal(2, a.Over33);
        Assert.Equal(1, a.Over50);
    }
}
