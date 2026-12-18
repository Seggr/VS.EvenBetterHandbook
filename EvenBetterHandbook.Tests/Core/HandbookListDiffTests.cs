using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookListDiff{T}"/>: reference comparison of a page list before and after other mods' patches.</summary>
public sealed class HandbookListDiffTests
{
    private sealed class P
    {
        public P(string name) => Name = name;

        public string Name { get; }

        // Equal by name: the diff must still compare by reference.
        public override bool Equals(object? obj) => obj is P other && other.Name == Name;

        public override int GetHashCode() => Name.GetHashCode();

        public override string ToString() => Name;
    }

    private static readonly P A = new("a"), B = new("b"), C = new("c"), X = new("x"), Y = new("y");

    private static HandbookListDiff<P> Diff(IReadOnlyList<P?>? before, IReadOnlyList<P?>? after) => HandbookListDiff<P>.Compute(before, after);

    [Fact]
    public void UnchangedListIsEmpty()
    {
        HandbookListDiff<P> d = Diff(new[] { A, B, C }, new[] { A, B, C });
        Assert.True(d.IsEmpty);
        Assert.Empty(d.Added);
        Assert.Empty(d.Removed);
        Assert.False(d.Reordered);
        Assert.Equal(3, d.Kept);
    }

    [Fact]
    public void EmptyAndNullListsAreUnchanged()
    {
        Assert.True(Diff(new P[0], new P[0]).IsEmpty);
        Assert.True(Diff(null, null).IsEmpty);
        Assert.Equal(0, Diff(null, null).Kept);
        Assert.True(Diff(new P?[] { null, null }, null).IsEmpty);
    }

    [Fact]
    public void NullListsCountAsEmpty()
    {
        HandbookListDiff<P> added = Diff(null, new[] { A, B });
        Assert.Equal(new[] { A, B }, added.Added);
        Assert.Empty(added.Removed);
        Assert.False(added.Reordered);

        HandbookListDiff<P> removed = Diff(new[] { A, B }, null);
        Assert.Equal(new[] { A, B }, removed.Removed);
        Assert.Empty(removed.Added);
        Assert.Equal(0, removed.Kept);
    }

    [Fact]
    public void InsertedItemsAreAddedInNewOrderWithoutReordering()
    {
        HandbookListDiff<P> d = Diff(new[] { A, B }, new[] { Y, A, X, B });
        Assert.Equal(new[] { Y, X }, d.Added);
        Assert.Empty(d.Removed);
        Assert.False(d.Reordered);
        Assert.Equal(2, d.Kept);
        Assert.False(d.IsEmpty);
    }

    [Fact]
    public void RemovedItemsAreInOldOrderEachOnce()
    {
        HandbookListDiff<P> d = Diff(new[] { C, A, B, A, C }, new[] { B });
        Assert.Equal(new[] { C, A }, d.Removed);
        Assert.Empty(d.Added);
        Assert.False(d.Reordered);
        Assert.Equal(1, d.Kept);
    }

    [Fact]
    public void ReplacingAPageIsAddedPlusRemoved()
    {
        HandbookListDiff<P> d = Diff(new[] { A, B, C }, new[] { A, X, C });
        Assert.Equal(new[] { X }, d.Added);
        Assert.Equal(new[] { B }, d.Removed);
        Assert.False(d.Reordered);
        Assert.Equal(2, d.Kept);
    }

    [Fact]
    public void ReorderedKeptItemsAreReported()
    {
        HandbookListDiff<P> d = Diff(new[] { A, B, C }, new[] { C, A, B });
        Assert.Empty(d.Added);
        Assert.Empty(d.Removed);
        Assert.True(d.Reordered);
        Assert.False(d.IsEmpty);
        Assert.Equal(3, d.Kept);

        Assert.True(Diff(new[] { A, B }, new[] { B, X, A }).Reordered);
    }

    [Fact]
    public void DifferentRepeatCountsAreReordered()
    {
        HandbookListDiff<P> more = Diff(new[] { A, B }, new[] { A, A, B });
        Assert.Empty(more.Added);
        Assert.Empty(more.Removed);
        Assert.True(more.Reordered);
        Assert.Equal(2, more.Kept);

        Assert.True(Diff(new[] { A, A, B }, new[] { A, B }).Reordered);
        Assert.False(Diff(new[] { A, B, A }, new[] { A, B, A }).Reordered);
    }

    [Fact]
    public void RepeatedNewItemsAreAddedOnce()
    {
        HandbookListDiff<P> d = Diff(new[] { A }, new[] { X, A, X });
        Assert.Equal(new[] { X }, d.Added);
        Assert.False(d.Reordered);
    }

    [Fact]
    public void NullItemsAreIgnored()
    {
        HandbookListDiff<P> d = Diff(new P?[] { A, null, B }, new P?[] { null, A, B, null });
        Assert.True(d.IsEmpty);
        Assert.Equal(2, d.Kept);
    }

    [Fact]
    public void ItemsAreComparedByReference()
    {
        var a2 = new P("a");
        Assert.Equal(A, a2); // equal, but another object
        HandbookListDiff<P> d = Diff(new[] { A }, new[] { a2 });
        Assert.Same(a2, Assert.Single(d.Added));
        Assert.Same(A, Assert.Single(d.Removed));
        Assert.Equal(0, d.Kept);
    }

    [Fact]
    public void InPlaceMutationNeedsASnapshot()
    {
        var list = new List<P?> { A, B, C };
        P?[] snapshot = list.ToArray();
        list.RemoveAt(1);
        list.Add(X);

        // The same list on both sides sees no change at all.
        Assert.True(Diff(list, list).IsEmpty);

        HandbookListDiff<P> d = Diff(snapshot, list);
        Assert.Equal(new[] { X }, d.Added);
        Assert.Equal(new[] { B }, d.Removed);
        Assert.False(d.Reordered);

        // The result does not alias the inputs.
        list.Clear();
        Assert.Equal(new[] { X }, d.Added.ToArray());
    }
}
