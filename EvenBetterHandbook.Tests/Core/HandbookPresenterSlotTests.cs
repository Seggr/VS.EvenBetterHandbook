using System;
using System.Linq;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookPresenterSlot{T}"/>: newest presenter wins, disposing restores the previous one, revisions.</summary>
public sealed class HandbookPresenterSlotTests
{
    private sealed class Presenter
    {
        public Presenter(string name) => Name = name;

        public string Name { get; }

        public override string ToString() => Name;
    }

    /// <summary>A presenter type with value equality: the slot must still tell registrations apart by reference.</summary>
    private sealed record ValuePresenter(string Name);

    [Fact]
    public void EmptySlotHasNoPresenter()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Assert.Null(slot.Current);
        Assert.Equal(0, slot.Count);
        Assert.Equal(0, slot.Revision);
    }

    [Fact]
    public void NewestWinsAndDisposeRestoresThePrevious()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Presenter a = new("a"), b = new("b");
        IDisposable ra = slot.Register(a);
        Assert.Same(a, slot.Current);
        IDisposable rb = slot.Register(b);
        Assert.Same(b, slot.Current);
        Assert.Equal(2, slot.Count);

        rb.Dispose();
        Assert.Same(a, slot.Current);
        ra.Dispose();
        Assert.Null(slot.Current);
        Assert.Equal(0, slot.Count);
    }

    [Fact]
    public void DisposingAnOlderRegistrationKeepsTheNewestActive()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Presenter a = new("a"), b = new("b");
        IDisposable ra = slot.Register(a);
        slot.Register(b);
        ra.Dispose();
        Assert.Same(b, slot.Current);
        Assert.Equal(1, slot.Count);
    }

    [Fact]
    public void DoubleDisposeIsSafeAndDoesNotTouchTheRevision()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        IDisposable r = slot.Register(new Presenter("a"));
        r.Dispose();
        long revision = slot.Revision;
        r.Dispose();
        r.Dispose();
        Assert.Equal(revision, slot.Revision);
        Assert.Null(slot.Current);
    }

    [Fact]
    public void ReRegisteringMovesAPresenterToTheTop()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Presenter a = new("a"), b = new("b");
        slot.Register(a);
        slot.Register(b);
        slot.Register(a);
        Assert.Same(a, slot.Current);
        Assert.Equal(3, slot.Count); // every registration is a token of its own: a, b, a
    }

    [Fact]
    public void SamePresenterRegisteredTwiceIsTwoRegistrations()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Presenter a = new("a");
        IDisposable r1 = slot.Register(a);
        IDisposable r2 = slot.Register(a);
        Assert.Equal(2, slot.Count);
        Assert.Same(a, slot.Current);

        r1.Dispose();
        Assert.Equal(1, slot.Count);
        Assert.Same(a, slot.Current); // the other registration keeps it

        r1.Dispose(); // idempotent: must not remove the other registration
        Assert.Equal(1, slot.Count);
        Assert.Same(a, slot.Current);

        r2.Dispose();
        Assert.Equal(0, slot.Count);
        Assert.Null(slot.Current);
    }

    [Fact]
    public void DisposingTheNewerOfTwoRegistrationsOfOnePresenterRestoresTheOneBelow()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Presenter a = new("a"), b = new("b");
        IDisposable ra1 = slot.Register(a);
        slot.Register(b);
        IDisposable ra2 = slot.Register(a);

        ra2.Dispose();
        Assert.Same(b, slot.Current); // a's newer registration is gone, b is on top again
        Assert.Equal(2, slot.Count);

        ra1.Dispose();
        Assert.Same(b, slot.Current);
        Assert.Equal(1, slot.Count);
    }

    [Fact]
    public void EqualButDistinctPresentersAreKeptSeparate()
    {
        var slot = new HandbookPresenterSlot<ValuePresenter>();
        ValuePresenter p1 = new("p"), p2 = new("p");
        Assert.Equal(p1, p2);
        IDisposable r1 = slot.Register(p1);
        IDisposable r2 = slot.Register(p2);
        Assert.Equal(2, slot.Count);
        Assert.Same(p2, slot.Current);

        r2.Dispose();
        Assert.Same(p1, slot.Current); // the equal p2 going away leaves p1, not nothing
        Assert.Equal(1, slot.Count);

        r2 = slot.Register(p2);
        r1.Dispose();
        Assert.Same(p2, slot.Current); // disposing p1's registration removes p1's, not the equal p2's
        Assert.Equal(1, slot.Count);
        r2.Dispose();
        Assert.Null(slot.Current);
    }

    [Fact]
    public void RemoveIsByReferenceNotByEquality()
    {
        var slot = new HandbookPresenterSlot<ValuePresenter>();
        ValuePresenter p1 = new("p"), p2 = new("p");
        slot.Register(p1);
        slot.Register(p2);
        long revision = slot.Revision;

        Assert.False(slot.Remove(new ValuePresenter("p"))); // equal, but never registered
        Assert.Equal(2, slot.Count);
        Assert.Equal(revision, slot.Revision);

        Assert.True(slot.Remove(p1));
        Assert.Same(p2, slot.Current);
        Assert.Equal(1, slot.Count);
    }

    [Fact]
    public void DisposingALowerRegistrationKeepsTheTop()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Presenter a = new("a"), b = new("b"), c = new("c");
        slot.Register(a);
        IDisposable rb = slot.Register(b);
        slot.Register(c);
        long revision = slot.Revision;

        rb.Dispose();
        Assert.Same(c, slot.Current);
        Assert.Equal(2, slot.Count);
        Assert.Equal(revision + 1, slot.Revision);
    }

    [Fact]
    public void RemoveRemovesEveryRegistrationOfThePresenter()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Presenter a = new("a"), b = new("b");
        IDisposable ra1 = slot.Register(a);
        slot.Register(b);
        IDisposable ra2 = slot.Register(a);
        Assert.Equal(3, slot.Count);
        long revision = slot.Revision;

        Assert.True(slot.Remove(a));
        Assert.Equal(1, slot.Count);
        Assert.Same(b, slot.Current);
        Assert.Equal(revision + 1, slot.Revision); // one change, however many registrations

        // The removed registrations' handles have nothing left to do.
        ra1.Dispose();
        ra2.Dispose();
        Assert.Equal(1, slot.Count);
        Assert.Same(b, slot.Current);
        Assert.Equal(revision + 1, slot.Revision);
        Assert.False(slot.Remove(a));
    }

    [Fact]
    public void RevisionIncrementsOnEveryChangeOnly()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Presenter a = new("a"), b = new("b");
        slot.Register(a);
        Assert.Equal(1, slot.Revision);
        IDisposable rb = slot.Register(b);
        Assert.Equal(2, slot.Revision);
        Assert.False(slot.Remove(new Presenter("other")));
        Assert.Equal(2, slot.Revision);
        rb.Dispose();
        Assert.Equal(3, slot.Revision);
        Assert.True(slot.Remove(a));
        Assert.Equal(4, slot.Revision);
        Assert.False(slot.Remove(a));
        Assert.Equal(4, slot.Revision);
    }

    [Fact]
    public void ClearRemovesEveryPresenter()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        IDisposable ra = slot.Register(new Presenter("a"));
        slot.Register(new Presenter("b"));
        long revision = slot.Revision;
        slot.Clear();
        Assert.Null(slot.Current);
        Assert.Equal(0, slot.Count);
        Assert.Equal(revision + 1, slot.Revision);

        slot.Clear(); // empty: no change
        Assert.Equal(revision + 1, slot.Revision);

        ra.Dispose(); // registration of a cleared presenter: nothing to do
        Assert.Equal(revision + 1, slot.Revision);
    }

    [Fact]
    public void RegisterNullThrows()
        => Assert.Throws<ArgumentNullException>(() => new HandbookPresenterSlot<Presenter>().Register(null!));

    [Fact]
    public void ConcurrentRegisterAndDisposeLeaveTheSlotEmpty()
    {
        var slot = new HandbookPresenterSlot<Presenter>();
        Parallel.For(0, 2000, i =>
        {
            IDisposable r = slot.Register(new Presenter("p" + i));
            r.Dispose();
        });
        Assert.Equal(0, slot.Count);
        Assert.Null(slot.Current);
        Assert.Equal(4000, slot.Revision);
    }
}
