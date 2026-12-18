using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookBatcher{T}"/>: batches of <c>Size</c>, the remainder on Flush, the reused batch list, Clear.</summary>
public sealed class HandbookBatcherTests
{
    [Fact]
    public void FlushesAtSizeAndTheRemainderOnFlush()
    {
        var batches = new List<int[]>();
        var batcher = new HandbookBatcher<int>(3, b => batches.Add(b.ToArray()));
        Assert.Equal(3, batcher.Size);

        bool[] flushed = Enumerable.Range(1, 7).Select(batcher.Add).ToArray();
        Assert.Equal(new[] { false, false, true, false, false, true, false }, flushed);
        Assert.Equal(1, batcher.Count);
        Assert.Equal(2, batcher.Batches);

        Assert.True(batcher.Flush());
        Assert.Equal(0, batcher.Count);
        Assert.Equal(3, batcher.Batches);
        Assert.False(batcher.Flush()); // nothing waiting
        Assert.Equal(3, batcher.Batches);

        Assert.Equal(3, batches.Count);
        Assert.Equal(new[] { 1, 2, 3 }, batches[0]);
        Assert.Equal(new[] { 4, 5, 6 }, batches[1]);
        Assert.Equal(new[] { 7 }, batches[2]);
    }

    [Fact]
    public void TheBatchListIsReusedAndClearedAfterTheSink()
    {
        var seen = new List<IReadOnlyList<string>>();
        var batcher = new HandbookBatcher<string>(2, b => seen.Add(b));
        batcher.Add("a");
        batcher.Add("b");
        batcher.Add("c");
        batcher.Add("d");

        Assert.Equal(2, seen.Count);
        Assert.Same(seen[0], seen[1]);
        Assert.Empty(seen[0]); // a sink that keeps the list without copying sees it emptied
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(int.MinValue)]
    [InlineData(1)]
    public void SizeIsAtLeastOne(int size)
    {
        int calls = 0;
        var batcher = new HandbookBatcher<int>(size, _ => calls++);
        Assert.Equal(1, batcher.Size);
        Assert.True(batcher.Add(1));
        Assert.True(batcher.Add(2));
        Assert.Equal(2, calls);
        Assert.Equal(0, batcher.Count);
    }

    [Fact]
    public void HugeSizeDoesNotPreallocateTheWholeBatch()
    {
        var batcher = new HandbookBatcher<int>(int.MaxValue, _ => { });
        Assert.Equal(int.MaxValue, batcher.Size);
        Assert.False(batcher.Add(1));
        Assert.Equal(1, batcher.Count);
    }

    [Fact]
    public void ClearDropsTheWaitingItems()
    {
        var batches = new List<int[]>();
        var batcher = new HandbookBatcher<int>(5, b => batches.Add(b.ToArray()));
        batcher.Add(1);
        batcher.Add(2);
        batcher.Clear();
        Assert.Equal(0, batcher.Count);
        Assert.False(batcher.Flush());
        Assert.Empty(batches);

        batcher.Add(3);
        batcher.Flush();
        Assert.Equal(new[] { 3 }, Assert.Single(batches));
    }

    [Fact]
    public void AThrowingSinkStillClearsTheBatchAndDoesNotCountIt()
    {
        var batcher = new HandbookBatcher<int>(2, _ => throw new InvalidOperationException("sink"));
        batcher.Add(1);
        Assert.Throws<InvalidOperationException>(() => batcher.Add(2));
        Assert.Equal(0, batcher.Count);
        Assert.Equal(0, batcher.Batches);
    }

    [Fact]
    public void NullSinkThrows() => Assert.Throws<ArgumentNullException>(() => new HandbookBatcher<int>(3, null!));
}
