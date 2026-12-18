using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookRegistry{T}"/>: registration order, removal of exactly one registration (idempotent), equal values registered twice,
/// the <c>changed</c> callback (add / remove, not Clear), Clear, Revision and the owner fallback.
/// </summary>
public sealed class HandbookRegistryTests
{
    private static string[] Values(HandbookRegistry<string> registry) => registry.Snapshot.Select(r => r.Value).ToArray();

    [Fact]
    public void SnapshotKeepsRegistrationOrder()
    {
        var registry = new HandbookRegistry<string>();
        Assert.Empty(registry.Snapshot);
        registry.Register("a", "first");
        registry.Register("b", "second");
        registry.Register("c", "third");
        Assert.Equal(new[] { "first", "second", "third" }, Values(registry));
        Assert.Equal(new[] { "a", "b", "c" }, registry.Snapshot.Select(r => r.Owner));
        Assert.Equal(3, registry.Count);
    }

    [Fact]
    public void DisposeRemovesExactlyThatRegistrationAndIsIdempotent()
    {
        var registry = new HandbookRegistry<string>();
        registry.Register("a", "x");
        IDisposable middle = registry.Register("b", "y");
        registry.Register("c", "z");
        middle.Dispose();
        Assert.Equal(new[] { "x", "z" }, Values(registry));
        middle.Dispose();
        middle.Dispose();
        Assert.Equal(new[] { "x", "z" }, Values(registry));
        Assert.Equal(2, registry.Count);
    }

    [Fact]
    public void TheSameValueTwiceIsTwoRegistrations()
    {
        var registry = new HandbookRegistry<string>();
        IDisposable first = registry.Register("mod", "same");
        IDisposable second = registry.Register("mod", "same");
        Assert.Equal(2, registry.Count);
        IReadOnlyList<HandbookRegistration<string>> both = registry.Snapshot;
        Assert.Equal(both[0], both[1]); // equal values...
        Assert.NotSame(both[0], both[1]); // ...two registrations
        second.Dispose();
        Assert.Equal(1, registry.Count);
        // The remaining one is the first registration (removal is by registration, not by value).
        Assert.Same(both[0], registry.Snapshot.Single());
        second.Dispose();
        Assert.Equal(1, registry.Count);
        first.Dispose();
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void ChangedFiresOnAddAndRemoveButNotOnClear()
    {
        var log = new List<string>();
        var registry = new HandbookRegistry<string>((r, added) => log.Add((added ? "+" : "-") + r.Owner + ":" + r.Value));
        IDisposable a = registry.Register("m", "a");
        registry.Register("m", "b");
        a.Dispose();
        a.Dispose(); // idempotent: no second removal
        Assert.Equal(new[] { "+m:a", "+m:b", "-m:a" }, log);

        IDisposable c = registry.Register("m", "c");
        log.Clear();
        registry.Clear();
        Assert.Empty(log);
        Assert.Equal(0, registry.Count);
        Assert.Empty(registry.Snapshot);

        // A registration disposed after Clear does nothing (and tells nobody).
        c.Dispose();
        Assert.Empty(log);
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void ChangedGetsTheRegistrationItself()
    {
        HandbookRegistration<string>? added = null;
        HandbookRegistration<string>? removed = null;
        var registry = new HandbookRegistry<string>((r, isAdd) =>
        {
            if (isAdd) added = r;
            else removed = r;
        });
        IDisposable token = registry.Register("mod", "v");
        Assert.Same(registry.Snapshot[0], added);
        token.Dispose();
        Assert.Same(added, removed);
    }

    [Fact]
    public void ChangedRunsOutsideTheLock()
    {
        HandbookRegistry<string>? registry = null;
        int seen = -1;
        registry = new HandbookRegistry<string>((_, _) =>
        {
            // Another thread can read the registry while the callback runs.
            seen = Task.Run(() => registry!.Count).Wait(TimeSpan.FromSeconds(10)) ? registry!.Count : -2;
        });
        registry.Register("m", "a");
        Assert.Equal(1, seen);
    }

    [Fact]
    public void RevisionBumpsOnEveryChange()
    {
        var registry = new HandbookRegistry<string>();
        long r0 = registry.Revision;
        IDisposable a = registry.Register("m", "a");
        long r1 = registry.Revision;
        Assert.True(r1 > r0);
        a.Dispose();
        long r2 = registry.Revision;
        Assert.True(r2 > r1);
        a.Dispose(); // no-op
        Assert.Equal(r2, registry.Revision);
        registry.Clear(); // empty: no change
        Assert.Equal(r2, registry.Revision);
        registry.Register("m", "b");
        long r3 = registry.Revision;
        registry.Clear();
        Assert.True(registry.Revision > r3);
    }

    [Theory]
    [InlineData(null, "?")]
    [InlineData("", "?")]
    [InlineData("   ", "?")]
    [InlineData(" mymod ", "mymod")]
    [InlineData("mymod", "mymod")]
    public void OwnerFallsBackToQuestionMark(string? owner, string expected)
    {
        var registry = new HandbookRegistry<string>();
        registry.Register(owner, "v");
        Assert.Equal(expected, registry.Snapshot.Single().Owner);
    }

    [Fact]
    public void SnapshotIsCachedUntilTheNextChange()
    {
        var registry = new HandbookRegistry<string>();
        registry.Register("m", "a");
        IReadOnlyList<HandbookRegistration<string>> one = registry.Snapshot;
        Assert.Same(one, registry.Snapshot);
        IDisposable b = registry.Register("m", "b");
        IReadOnlyList<HandbookRegistration<string>> two = registry.Snapshot;
        Assert.NotSame(one, two);
        Assert.Single(one); // an old snapshot is not changed
        b.Dispose();
        Assert.Equal(2, two.Count);
        Assert.Single(registry.Snapshot);
    }

    [Fact]
    public void ConcurrentRegistrationsAndRemovalsKeepTheCount()
    {
        var registry = new HandbookRegistry<int>();
        Parallel.For(0, 200, i =>
        {
            IDisposable token = registry.Register("m", i);
            if (i % 2 == 0)
            {
                token.Dispose();
            }
        });
        Assert.Equal(100, registry.Count);
        Assert.All(registry.Snapshot, r => Assert.True(r.Value % 2 == 1));
    }
}
