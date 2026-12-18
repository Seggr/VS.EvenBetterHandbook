using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookInvocationList"/>: IndexOf, ReplaceFirst (copy, slot kept, input untouched, real invocation lists) and
/// IsReplacedAt (the verify step of a slot swap).
/// </summary>
public sealed class HandbookInvocationListTests
{
    private static readonly Func<string, bool> IsB = s => s == "b";

    // ---------- IndexOf ----------

    [Fact]
    public void IndexOfIsMinusOneForANullList()
        => Assert.Equal(-1, HandbookInvocationList.IndexOf<string>(null, _ => true));

    [Fact]
    public void IndexOfIsMinusOneForAnEmptyList()
        => Assert.Equal(-1, HandbookInvocationList.IndexOf(Array.Empty<string>(), _ => true));

    [Fact]
    public void IndexOfIsMinusOneWhenNothingMatches()
        => Assert.Equal(-1, HandbookInvocationList.IndexOf(new[] { "a", "c", "d" }, IsB));

    [Fact]
    public void IndexOfReturnsTheFirstOfSeveralMatches()
        => Assert.Equal(1, HandbookInvocationList.IndexOf(new[] { "a", "b", "c", "b", "b" }, IsB));

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void IndexOfFindsTheOnlyMatchAtAnyPosition(int at)
    {
        string[] list = { "a", "c", "d", "e", "f" };
        list[at] = "b";
        Assert.Equal(at, HandbookInvocationList.IndexOf(list, IsB));
    }

    [Fact]
    public void IndexOfStopsAtTheFirstMatch()
    {
        var visited = new List<string>();
        HandbookInvocationList.IndexOf(new[] { "a", "b", "c", "b" }, s => { visited.Add(s); return s == "b"; });
        Assert.Equal(new[] { "a", "b" }, visited);
    }

    // ---------- ReplaceFirst ----------

    [Fact]
    public void ReplaceFirstIsNullAndMinusOneForANullList()
    {
        string[]? result = HandbookInvocationList.ReplaceFirst<string>(null, _ => true, "x", out int index);
        Assert.Null(result);
        Assert.Equal(-1, index);
    }

    [Fact]
    public void ReplaceFirstIsNullAndMinusOneForAnEmptyList()
    {
        string[]? result = HandbookInvocationList.ReplaceFirst(Array.Empty<string>(), _ => true, "x", out int index);
        Assert.Null(result);
        Assert.Equal(-1, index);
    }

    [Fact]
    public void ReplaceFirstIsNullAndMinusOneWhenNothingMatches()
    {
        string[]? result = HandbookInvocationList.ReplaceFirst(new[] { "a", "c" }, IsB, "x", out int index);
        Assert.Null(result);
        Assert.Equal(-1, index);
    }

    [Fact]
    public void ReplaceFirstReplacesOnlyTheFirstMatch()
    {
        string[] list = { "a", "b", "c", "b", "d" };
        string[]? result = HandbookInvocationList.ReplaceFirst(list, IsB, "x", out int index);

        Assert.Equal(1, index);
        Assert.Equal(new[] { "a", "x", "c", "b", "d" }, result);
    }

    [Theory]
    [InlineData(0, new[] { "x", "a", "c", "d" })]
    [InlineData(2, new[] { "a", "c", "x", "d" })]
    [InlineData(3, new[] { "a", "c", "d", "x" })]
    public void ReplaceFirstKeepsEveryOtherItemsPositionAtFirstMiddleAndLast(int at, string[] expected)
    {
        var items = new List<string> { "a", "c", "d" };
        items.Insert(at, "b");
        string[]? result = HandbookInvocationList.ReplaceFirst(items, IsB, "x", out int index);

        Assert.Equal(at, index);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void ReplaceFirstNeverMutatesTheInput()
    {
        string[] array = { "a", "b", "c", "b" };
        var list = new List<string>(array);

        string[]? fromArray = HandbookInvocationList.ReplaceFirst(array, IsB, "x", out _);
        string[]? fromList = HandbookInvocationList.ReplaceFirst(list, IsB, "x", out _);

        Assert.Equal(new[] { "a", "b", "c", "b" }, array);
        Assert.Equal(new[] { "a", "b", "c", "b" }, list);
        Assert.NotSame(array, fromArray);
        Assert.Equal(new[] { "a", "x", "c", "b" }, fromArray);
        Assert.Equal(new[] { "a", "x", "c", "b" }, fromList);
    }

    [Fact]
    public void ReplaceFirstReturnsACopyOfTheSameLength()
    {
        string[] list = { "b" };
        string[]? result = HandbookInvocationList.ReplaceFirst(list, IsB, "x", out int index);

        Assert.Equal(0, index);
        Assert.NotNull(result);
        Assert.NotSame(list, result);
        Assert.Equal(new[] { "x" }, result);
        Assert.Equal(new[] { "b" }, list);
    }

    [Fact]
    public void ReplaceFirstOverARealInvocationListKeepsTheOrderAndRunsTheReplacementInTheOldSlot()
    {
        var log = new List<string>();
        Action first = () => log.Add("first");
        Action vanilla = () => log.Add("vanilla");
        Action after = () => log.Add("after");
        Action last = () => log.Add("last");
        Action ours = () => log.Add("ours");

        var evt = (Action)Delegate.Combine(first, vanilla, after, last)!;
        Delegate[] list = evt.GetInvocationList();

        Delegate[]? replaced = HandbookInvocationList.ReplaceFirst(list, d => Equals(d, vanilla), ours, out int index);

        Assert.Equal(1, index);
        Assert.NotNull(replaced);
        Assert.Equal(4, list.Length); // the original invocation list is untouched
        Assert.Same(vanilla, list[1]);

        var combined = (Action)Delegate.Combine(replaced)!;
        combined();
        Assert.Equal(new[] { "first", "ours", "after", "last" }, log);

        // The original event still runs vanilla's handler in its own slot.
        log.Clear();
        evt();
        Assert.Equal(new[] { "first", "vanilla", "after", "last" }, log);
    }

    [Fact]
    public void ReplaceFirstOverARealInvocationListAtTheFirstAndLastSlot()
    {
        var log = new List<string>();
        Action a = () => log.Add("a");
        Action b = () => log.Add("b");
        Action c = () => log.Add("c");
        Action x = () => log.Add("x");
        Delegate[] list = ((Action)Delegate.Combine(a, b, c)!).GetInvocationList();

        var head = (Action)Delegate.Combine(HandbookInvocationList.ReplaceFirst(list, d => Equals(d, a), x, out int headIndex))!;
        head();
        Assert.Equal(0, headIndex);
        Assert.Equal(new[] { "x", "b", "c" }, log);

        log.Clear();
        var tail = (Action)Delegate.Combine(HandbookInvocationList.ReplaceFirst(list, d => Equals(d, c), x, out int tailIndex))!;
        tail();
        Assert.Equal(2, tailIndex);
        Assert.Equal(new[] { "a", "b", "x" }, log);
    }

    // ---------- IsReplacedAt ----------

    private static readonly Func<string, bool> IsOld = s => s == "old";
    private static readonly Func<string, bool> IsNew = s => s == "new";

    [Fact]
    public void IsReplacedAtIsTrueWhenNoOldRemainsAndTheNewSitsAtTheIndex()
        => Assert.True(HandbookInvocationList.IsReplacedAt(new[] { "a", "new", "c" }, 1, IsOld, IsNew));

    [Fact]
    public void IsReplacedAtIsFalseWhenAnOldCopyRemainsAnywhere()
    {
        Assert.False(HandbookInvocationList.IsReplacedAt(new[] { "old", "new", "c" }, 1, IsOld, IsNew));
        Assert.False(HandbookInvocationList.IsReplacedAt(new[] { "a", "new", "old" }, 1, IsOld, IsNew));
    }

    [Fact]
    public void IsReplacedAtIsFalseForTheWrongIndex()
    {
        Assert.False(HandbookInvocationList.IsReplacedAt(new[] { "a", "new", "c" }, 0, IsOld, IsNew));
        Assert.False(HandbookInvocationList.IsReplacedAt(new[] { "a", "new", "c" }, 2, IsOld, IsNew));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void IsReplacedAtIsFalseForAnIndexOutOfRange(int index)
        => Assert.False(HandbookInvocationList.IsReplacedAt(new[] { "new", "new", "new" }, index, IsOld, IsNew));

    [Fact]
    public void IsReplacedAtIsFalseForANullOrEmptyList()
    {
        Assert.False(HandbookInvocationList.IsReplacedAt<string>(null, 0, IsOld, IsNew));
        Assert.False(HandbookInvocationList.IsReplacedAt(Array.Empty<string>(), 0, IsOld, IsNew));
    }

    [Fact]
    public void IsReplacedAtDoesNotCallIsNewForAnOutOfRangeIndex()
    {
        bool called = false;
        Assert.False(HandbookInvocationList.IsReplacedAt(new[] { "a" }, 5, IsOld, s => called = true));
        Assert.False(called);
    }

    [Fact]
    public void ARoundTripAToBToARestoresTheOriginalList()
    {
        string[] original = { "first", "vanilla", "after", "last" };
        Func<string, bool> isVanilla = s => s == "vanilla";
        Func<string, bool> isOurs = s => s == "ours";

        string[]? swapped = HandbookInvocationList.ReplaceFirst(original, isVanilla, "ours", out int index);
        Assert.NotNull(swapped);
        Assert.True(HandbookInvocationList.IsReplacedAt(swapped, index, isVanilla, isOurs));

        string[]? restored = HandbookInvocationList.ReplaceFirst(swapped, isOurs, "vanilla", out int back);
        Assert.Equal(index, back);
        Assert.NotNull(restored);
        Assert.True(HandbookInvocationList.IsReplacedAt(restored, back, isOurs, isVanilla));
        Assert.Equal(original, restored);
    }

    [Fact]
    public void ARoundTripOverARealInvocationListRestoresTheSameDelegatesInOrder()
    {
        Action first = () => { };
        Action vanilla = () => { };
        Action last = () => { };
        Action ours = () => { };
        Delegate[] original = ((Action)Delegate.Combine(first, vanilla, last)!).GetInvocationList();

        Delegate[]? swapped = HandbookInvocationList.ReplaceFirst(original, d => Equals(d, vanilla), ours, out int index);
        Delegate[] swappedList = Delegate.Combine(swapped)!.GetInvocationList();
        Assert.True(HandbookInvocationList.IsReplacedAt(swappedList, index, d => Equals(d, vanilla), d => Equals(d, ours)));

        Delegate[]? restored = HandbookInvocationList.ReplaceFirst(swappedList, d => Equals(d, ours), vanilla, out int back);
        Delegate[] restoredList = Delegate.Combine(restored)!.GetInvocationList();
        Assert.Equal(index, back);
        Assert.True(HandbookInvocationList.IsReplacedAt(restoredList, back, d => Equals(d, ours), d => Equals(d, vanilla)));
        Assert.Equal(original, restoredList);
    }
}

/// <summary><see cref="HandbookOncePerRound{T}"/>: one claim per round, Complete / Take / Reset, and a single winner under contention.</summary>
public sealed class HandbookOncePerRoundTests
{
    [Fact]
    public void ANewRoundIsUnclaimedWithoutAResult()
    {
        var round = new HandbookOncePerRound<string>();
        Assert.False(round.Claimed);
        Assert.False(round.HasResult);
    }

    [Fact]
    public void OnlyTheFirstTryClaimWins()
    {
        var round = new HandbookOncePerRound<string>();
        Assert.True(round.TryClaim());
        Assert.True(round.Claimed);
        Assert.False(round.TryClaim());
        Assert.False(round.TryClaim());
        Assert.True(round.Claimed);
        Assert.False(round.HasResult);
    }

    [Fact]
    public void CompleteStoresTheResultAndTakeReturnsItAndOpensTheNextRound()
    {
        var round = new HandbookOncePerRound<string>();
        Assert.True(round.TryClaim());
        round.Complete("result");

        Assert.True(round.HasResult);
        Assert.True(round.Claimed);
        Assert.False(round.TryClaim()); // still this round until Take

        Assert.Equal("result", round.Take());
        Assert.False(round.Claimed);
        Assert.False(round.HasResult);
        Assert.Null(round.Take()); // taken once only

        Assert.True(round.TryClaim()); // the next round
        Assert.True(round.Claimed);
    }

    [Fact]
    public void TakeWithoutAResultIsNullAndOpensTheNextRound()
    {
        var round = new HandbookOncePerRound<string>();
        Assert.Null(round.Take());
        Assert.False(round.Claimed);

        Assert.True(round.TryClaim());
        Assert.Null(round.Take()); // claimed but never completed
        Assert.False(round.Claimed);
        Assert.True(round.TryClaim());
    }

    [Fact]
    public void ResetAfterAClaimReopensTheRound()
    {
        var round = new HandbookOncePerRound<string>();
        Assert.True(round.TryClaim());
        round.Reset();

        Assert.False(round.Claimed);
        Assert.False(round.HasResult);
        Assert.True(round.TryClaim());
    }

    [Fact]
    public void ResetDropsACompletedResult()
    {
        var round = new HandbookOncePerRound<string>();
        Assert.True(round.TryClaim());
        round.Complete("result");
        round.Reset();

        Assert.False(round.HasResult);
        Assert.False(round.Claimed);
        Assert.Null(round.Take());
        Assert.True(round.TryClaim());
    }

    [Fact]
    public void CompleteWithoutAClaimClaimsTheRound()
    {
        var round = new HandbookOncePerRound<string>();
        round.Complete("result");
        Assert.True(round.Claimed);
        Assert.False(round.TryClaim());
        Assert.Equal("result", round.Take());
    }

    [Fact]
    public void ConcurrentTryClaimHasExactlyOneWinner()
    {
        const int threads = 32;
        for (int attempt = 0; attempt < 50; attempt++)
        {
            var round = new HandbookOncePerRound<object>();
            int winners = 0;
            using var start = new ManualResetEventSlim(false);
            using var ready = new CountdownEvent(threads);

            Thread[] workers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
            {
                ready.Signal();
                start.Wait();
                if (round.TryClaim())
                {
                    Interlocked.Increment(ref winners);
                }
            }) { IsBackground = true }).ToArray();
            foreach (Thread worker in workers)
            {
                worker.Start();
            }

            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            start.Set();
            foreach (Thread worker in workers)
            {
                Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
            }

            Assert.Equal(1, winners);
            Assert.True(round.Claimed);
        }
    }
}
