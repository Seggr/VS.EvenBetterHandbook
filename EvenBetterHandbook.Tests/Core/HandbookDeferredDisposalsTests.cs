using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookDeferredDisposals{T}"/>: retire once, revive, hand out only unused items (reference identity).</summary>
public sealed class HandbookDeferredDisposalsTests
{
    private sealed class Page
    {
        public Page(string name) => Name = name;

        public string Name { get; }

        public override string ToString() => Name;
    }

    /// <summary>A page type with value equality: the queue must still work by reference.</summary>
    private sealed record ValuePage(string Name);

    [Fact]
    public void RetireIsIdempotentAndIgnoresNull()
    {
        var d = new HandbookDeferredDisposals<Page>();
        var a = new Page("a");
        Assert.True(d.Retire(a));
        Assert.False(d.Retire(a));
        Assert.False(d.Retire(null));
        Assert.Equal(1, d.Count);
        Assert.True(d.Contains(a));
        Assert.Equal(new[] { a }, d.TakeAll());
    }

    [Fact]
    public void ReviveTakesAnItemBack()
    {
        var d = new HandbookDeferredDisposals<Page>();
        Page a = new("a"), b = new("b");
        d.Retire(a);
        d.Retire(b);
        Assert.True(d.Revive(a));
        Assert.False(d.Revive(a));
        Assert.False(d.Revive(new Page("never")));
        Assert.False(d.Contains(a));
        Assert.Equal(1, d.Count);
        Assert.Equal(new[] { b }, d.TakeAll());

        // Revived items can be retired again.
        Assert.True(d.Retire(a));
        Assert.Equal(new[] { a }, d.TakeAll());
    }

    [Fact]
    public void TakeUnusedKeepsItemsInUseOldestFirst()
    {
        var d = new HandbookDeferredDisposals<Page>();
        Page a = new("a"), b = new("b"), c = new("c"), e = new("e");
        foreach (Page p in new[] { a, b, c, e })
        {
            d.Retire(p);
        }
        var inUse = new HashSet<Page> { b, e };

        List<Page> taken = d.TakeUnused(inUse.Contains);
        Assert.Equal(new[] { a, c }, taken);
        Assert.Equal(2, d.Count);
        Assert.False(d.Contains(a));
        Assert.True(d.Contains(b));
        Assert.False(d.Retire(b)); // still queued

        inUse.Remove(b);
        Assert.Equal(new[] { b }, d.TakeUnused(inUse.Contains));
        inUse.Clear();
        Assert.Equal(new[] { e }, d.TakeUnused(inUse.Contains));
        Assert.Equal(0, d.Count);
        Assert.Empty(d.TakeUnused(inUse.Contains));
    }

    [Fact]
    public void TakeUnusedNullAndTakeAllTakeEverything()
    {
        var d = new HandbookDeferredDisposals<Page>();
        Page a = new("a"), b = new("b");
        d.Retire(a);
        d.Retire(b);
        Assert.Equal(new[] { a, b }, d.TakeUnused(null));
        Assert.Equal(0, d.Count);

        d.Retire(b);
        d.Retire(a);
        Assert.Equal(new[] { b, a }, d.TakeAll());
        Assert.Equal(0, d.Count);
        Assert.False(d.Contains(a));
        Assert.Empty(d.TakeAll());
    }

    [Fact]
    public void EqualButDistinctItemsAreQueuedSeparately()
    {
        var d = new HandbookDeferredDisposals<ValuePage>();
        ValuePage a1 = new("a"), a2 = new("a");
        Assert.True(d.Retire(a1));
        Assert.True(d.Retire(a2));
        Assert.Equal(2, d.Count);

        List<ValuePage> taken = d.TakeAll();
        Assert.Equal(2, taken.Count);
        Assert.Same(a1, taken[0]);
        Assert.Same(a2, taken[1]);
    }

    // Regression: Revive used List.Remove (Equals) and dropped the wrong one of two equal items; it now removes by reference.
    [Fact]
    public void ReviveOfOneOfTwoEqualItemsKeepsTheOtherQueued()
    {
        var d = new HandbookDeferredDisposals<ValuePage>();
        ValuePage a1 = new("a"), a2 = new("a");
        d.Retire(a1);
        d.Retire(a2);

        Assert.True(d.Revive(a2)); // a2 is in use again; a1 is still waiting
        Assert.True(d.Contains(a1));
        Assert.False(d.Contains(a2));
        Assert.Equal(1, d.Count);

        // a2 is in use again and must never be handed out for disposal; a1 must be.
        List<ValuePage> taken = d.TakeAll();
        Assert.Same(a1, Assert.Single(taken));
        Assert.False(d.Contains(a1));
    }

    [Fact]
    public void SnapshotIsACopyOldestFirstAndItemsStayQueued()
    {
        var d = new HandbookDeferredDisposals<Page>();
        Page a = new("a"), b = new("b"), c = new("c");
        d.Retire(a);
        d.Retire(b);
        d.Retire(c);

        List<Page> snap = d.Snapshot();
        Assert.Equal(new[] { a, b, c }, snap);
        Assert.Equal(3, d.Count);
        Assert.True(d.Contains(a) && d.Contains(b) && d.Contains(c));

        // Changing the copy does not touch the queue.
        snap.Clear();
        snap.Add(new Page("x"));
        Assert.Equal(3, d.Count);
        Assert.Equal(new[] { a, b, c }, d.Snapshot());

        // Changing the queue does not touch an earlier copy.
        List<Page> before = d.Snapshot();
        d.Revive(b);
        Assert.Equal(new[] { a, b, c }, before);
        Assert.Equal(new[] { a, c }, d.Snapshot());
        Assert.NotSame(d.Snapshot(), d.Snapshot());

        // Items stay queued after a snapshot: taking still hands them out.
        Assert.Equal(new[] { a, c }, d.TakeAll());
        Assert.Empty(d.Snapshot());
    }

    [Fact]
    public void SnapshotOfAnEmptyQueueIsEmpty()
    {
        var d = new HandbookDeferredDisposals<Page>();
        Assert.Empty(d.Snapshot());
        d.Snapshot().Add(new Page("x"));
        Assert.Equal(0, d.Count);
    }

    [Fact]
    public void SnapshotKeepsEqualButDistinctItemsByReference()
    {
        var d = new HandbookDeferredDisposals<ValuePage>();
        ValuePage a1 = new("a"), a2 = new("a");
        d.Retire(a1);
        d.Retire(a2);
        List<ValuePage> snap = d.Snapshot();
        Assert.Equal(2, snap.Count);
        Assert.Same(a1, snap[0]);
        Assert.Same(a2, snap[1]);

        d.Revive(a1);
        Assert.Same(a2, Assert.Single(d.Snapshot()));
    }
}
