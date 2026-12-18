using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookRefilter.Due"/>: phase and bookmark changes re-filter at once, session changes are throttled to 2000 ms while
/// building and 500 ms otherwise, no change never re-filters.
/// </summary>
public sealed class HandbookRefilterTests
{
    [Fact]
    public void Intervals()
    {
        Assert.Equal(2000, HandbookRefilter.BuildingIntervalMs);
        Assert.Equal(500, HandbookRefilter.IdleIntervalMs);
    }

    /// <summary>Every elapsed time the threshold tests use, including negative ones (clock going back).</summary>
    public static TheoryData<long> AnyElapsed() => new()
    {
        long.MinValue, -1, 0, 1, 499, 500, 501, 1999, 2000, 2001, long.MaxValue,
    };

    [Theory]
    [MemberData(nameof(AnyElapsed))]
    public void PhaseChangeIsAlwaysDue(long sinceLastMs)
    {
        foreach (bool changed in new[] { false, true })
        {
            foreach (bool bookmarks in new[] { false, true })
            {
                foreach (bool building in new[] { false, true })
                {
                    Assert.True(HandbookRefilter.Due(changed, phaseChanged: true, bookmarks, building, sinceLastMs));
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(AnyElapsed))]
    public void BookmarkChangeIsAlwaysDue(long sinceLastMs)
    {
        foreach (bool changed in new[] { false, true })
        {
            foreach (bool building in new[] { false, true })
            {
                Assert.True(HandbookRefilter.Due(changed, phaseChanged: false, bookmarksChanged: true, building, sinceLastMs));
            }
        }
    }

    [Theory]
    [MemberData(nameof(AnyElapsed))]
    public void NoChangeIsNeverDue(long sinceLastMs)
    {
        Assert.False(HandbookRefilter.Due(false, false, false, building: false, sinceLastMs));
        Assert.False(HandbookRefilter.Due(false, false, false, building: true, sinceLastMs));
    }

    [Theory]
    [InlineData(long.MinValue, false)]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(499, false)]
    [InlineData(500, false)]
    [InlineData(1999, false)]
    [InlineData(2000, true)]
    [InlineData(2001, true)]
    [InlineData(long.MaxValue, true)]
    public void SessionChangeWhileBuildingWaits2000Ms(long sinceLastMs, bool expected)
        => Assert.Equal(expected, HandbookRefilter.Due(changed: true, phaseChanged: false, bookmarksChanged: false, building: true, sinceLastMs));

    [Theory]
    [InlineData(long.MinValue, false)]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(499, false)]
    [InlineData(500, true)]
    [InlineData(501, true)]
    [InlineData(1999, true)]
    [InlineData(2000, true)]
    [InlineData(long.MaxValue, true)]
    public void SessionChangeWhenIdleWaits500Ms(long sinceLastMs, bool expected)
        => Assert.Equal(expected, HandbookRefilter.Due(changed: true, phaseChanged: false, bookmarksChanged: false, building: false, sinceLastMs));

    [Fact]
    public void FullMatrixMatchesThePolicy()
    {
        bool[] flags = { false, true };
        foreach (bool changed in flags)
        {
            foreach (bool phase in flags)
            {
                foreach (bool bookmarks in flags)
                {
                    foreach (bool building in flags)
                    {
                        foreach (long since in new long[] { -500, 0, 499, 500, 1999, 2000 })
                        {
                            bool expected = phase || bookmarks || (changed && since >= (building ? 2000 : 500));
                            Assert.True(expected == HandbookRefilter.Due(changed, phase, bookmarks, building, since),
                                $"changed={changed} phase={phase} bookmarks={bookmarks} building={building} since={since}");
                        }
                    }
                }
            }
        }
    }
}
