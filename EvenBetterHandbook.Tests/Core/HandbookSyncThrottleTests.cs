using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookSyncThrottle"/>: first sync, unchanged state, the busy-time interval, busy / settled flips, settled changes, Reset and
/// a negative interval.
/// </summary>
public sealed class HandbookSyncThrottleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstCallSyncs(bool busy)
        => Assert.True(new HandbookSyncThrottle(2000).ShouldSync(0, busy, 0));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameRevisionAndBusyStateDoesNotSync(bool busy)
    {
        var throttle = new HandbookSyncThrottle(2000);
        Assert.True(throttle.ShouldSync(5, busy, 0));
        Assert.False(throttle.ShouldSync(5, busy, 1));
        Assert.False(throttle.ShouldSync(5, busy, 100_000));
    }

    [Fact]
    public void WhileBusyARevisionChangeWaitsForTheInterval()
    {
        var throttle = new HandbookSyncThrottle(2000);
        Assert.True(throttle.ShouldSync(1, true, 1000));
        Assert.False(throttle.ShouldSync(2, true, 1500));
        Assert.False(throttle.ShouldSync(3, true, 2999));
        Assert.True(throttle.ShouldSync(4, true, 3000));
        // The interval counts from the last sync.
        Assert.False(throttle.ShouldSync(5, true, 4999));
        Assert.True(throttle.ShouldSync(5, true, 5000));
    }

    [Fact]
    public void BusyAndSettledFlipsSyncAtOnce()
    {
        var throttle = new HandbookSyncThrottle(2000);
        Assert.True(throttle.ShouldSync(1, false, 0));
        Assert.True(throttle.ShouldSync(1, true, 1)); // became busy
        Assert.True(throttle.ShouldSync(2, false, 2)); // became settled, inside the interval
        Assert.True(throttle.ShouldSync(2, true, 3)); // busy again, same revision
    }

    [Fact]
    public void SettledRevisionChangesSyncAtOnce()
    {
        var throttle = new HandbookSyncThrottle(2000);
        Assert.True(throttle.ShouldSync(1, false, 0));
        Assert.True(throttle.ShouldSync(2, false, 1));
        Assert.True(throttle.ShouldSync(3, false, 2));
        Assert.False(throttle.ShouldSync(3, false, 3));
    }

    [Fact]
    public void ResetMakesTheNextCallSync()
    {
        var throttle = new HandbookSyncThrottle(2000);
        Assert.True(throttle.ShouldSync(1, true, 0));
        Assert.False(throttle.ShouldSync(1, true, 1));
        throttle.Reset();
        Assert.True(throttle.ShouldSync(1, true, 2));
        // Reset also lifts the busy interval for that one call.
        throttle.Reset();
        Assert.True(throttle.ShouldSync(2, true, 3));
        Assert.False(throttle.ShouldSync(3, true, 4));
    }

    [Fact]
    public void NegativeIntervalCountsAsZero()
    {
        var throttle = new HandbookSyncThrottle(-500);
        Assert.True(throttle.ShouldSync(1, true, 10));
        Assert.True(throttle.ShouldSync(2, true, 10)); // no wait while busy
        Assert.False(throttle.ShouldSync(2, true, 10));
    }
}
