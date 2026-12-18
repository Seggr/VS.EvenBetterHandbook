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
        Assert.Equal(2, slot.Count);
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
