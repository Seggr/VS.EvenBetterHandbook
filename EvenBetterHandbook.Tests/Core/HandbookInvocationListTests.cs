using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookInvocationList"/>: IndexOf, ReplaceFirst (copy, slot kept, input untouched, real invocation lists), PutBack
/// (vanilla's handler back into its slot: in place, at the clamped recorded index, never twice) and IsReplacedAt (the verify step of a
/// slot swap).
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

    // ---------- PutBack ----------

    private static readonly Func<string, bool> IsSlot = s => s == "slot";
    private static readonly Func<string, bool> IsVanilla = s => s == "vanilla";

    [Fact]
    public void PutBackReplacesTheSlotHandlerInTheMiddleInPlace()
    {
        string[] result = HandbookInvocationList.PutBack(new[] { "a", "b", "slot", "c", "d" }, IsSlot, IsVanilla, "vanilla", 0);
        Assert.Equal(new[] { "a", "b", "vanilla", "c", "d" }, result);
    }

    [Theory]
    [InlineData(0, new[] { "vanilla", "a", "b", "c" })]
    [InlineData(1, new[] { "a", "vanilla", "b", "c" })]
    [InlineData(3, new[] { "a", "b", "c", "vanilla" })]
    public void PutBackUsesTheSlotHandlersPositionNotTheRecordedIndex(int at, string[] expected)
    {
        var items = new List<string> { "a", "b", "c" };
        items.Insert(at, "slot");
        foreach (int recorded in new[] { -1, 0, 2, 99 })
        {
            Assert.Equal(expected, HandbookInvocationList.PutBack(items, IsSlot, IsVanilla, "vanilla", recorded));
        }
    }

    [Theory]
    [InlineData(0, new[] { "vanilla", "a", "b", "c" })]
    [InlineData(1, new[] { "a", "vanilla", "b", "c" })]
    [InlineData(2, new[] { "a", "b", "vanilla", "c" })]
    [InlineData(3, new[] { "a", "b", "c", "vanilla" })]
    public void PutBackWithoutTheSlotHandlerInsertsAtTheRecordedIndex(int index, string[] expected)
        => Assert.Equal(expected, HandbookInvocationList.PutBack(new[] { "a", "b", "c" }, IsSlot, IsVanilla, "vanilla", index));

    [Theory]
    [InlineData(-1)]
    [InlineData(-50)]
    [InlineData(int.MinValue)]
    public void PutBackClampsANegativeRecordedIndexToTheFront(int index)
        => Assert.Equal(new[] { "vanilla", "a", "b", "c" },
            HandbookInvocationList.PutBack(new[] { "a", "b", "c" }, IsSlot, IsVanilla, "vanilla", index));

    [Theory]
    [InlineData(4)]
    [InlineData(50)]
    [InlineData(int.MaxValue)]
    public void PutBackClampsARecordedIndexPastTheEndToTheEnd(int index)
        => Assert.Equal(new[] { "a", "b", "c", "vanilla" },
            HandbookInvocationList.PutBack(new[] { "a", "b", "c" }, IsSlot, IsVanilla, "vanilla", index));

    [Fact]
    public void PutBackDoesNotAddAnItemThatIsAlreadyPresentButStillRemovesTheSlotHandler()
    {
        Assert.Equal(new[] { "a", "vanilla", "c" },
            HandbookInvocationList.PutBack(new[] { "a", "slot", "vanilla", "c" }, IsSlot, IsVanilla, "vanilla", 1));
        Assert.Equal(new[] { "vanilla", "a", "c" },
            HandbookInvocationList.PutBack(new[] { "vanilla", "a", "slot", "c" }, IsSlot, IsVanilla, "vanilla", 0));
    }

    [Fact]
    public void PutBackWithTheItemPresentAndNoSlotHandlerReturnsAnUnchangedCopy()
    {
        string[] list = { "a", "vanilla", "c" };
        string[] result = HandbookInvocationList.PutBack(list, IsSlot, IsVanilla, "vanilla", 0);
        Assert.Equal(list, result);
        Assert.NotSame(list, result);
    }

    [Fact]
    public void PutBackChecksPresenceWithThePresentPredicate()
    {
        // An entry the present predicate accepts counts as present even when it is not the item itself.
        Assert.Equal(new[] { "a", "VANILLA" },
            HandbookInvocationList.PutBack(new[] { "a", "slot", "VANILLA" }, IsSlot,
                s => string.Equals(s, "vanilla", StringComparison.OrdinalIgnoreCase), "vanilla", 0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(5)]
    public void PutBackOnANullOrEmptyListReturnsJustTheItem(int index)
    {
        Assert.Equal(new[] { "vanilla" }, HandbookInvocationList.PutBack<string>(null, IsSlot, IsVanilla, "vanilla", index));
        Assert.Equal(new[] { "vanilla" }, HandbookInvocationList.PutBack(Array.Empty<string>(), IsSlot, IsVanilla, "vanilla", index));
    }

    [Fact]
    public void PutBackWithOnlySlotHandlersReturnsJustTheItem()
        => Assert.Equal(new[] { "vanilla" }, HandbookInvocationList.PutBack(new[] { "slot", "slot" }, IsSlot, IsVanilla, "vanilla", 7));

    [Fact]
    public void PutBackRemovesEverySlotHandlerAndInsertsAtTheFirst()
    {
        Assert.Equal(new[] { "a", "vanilla", "b", "c" },
            HandbookInvocationList.PutBack(new[] { "a", "slot", "b", "slot", "c", "slot" }, IsSlot, IsVanilla, "vanilla", 5));
        Assert.Equal(new[] { "vanilla", "a", "b" },
            HandbookInvocationList.PutBack(new[] { "slot", "a", "slot", "b" }, IsSlot, IsVanilla, "vanilla", 2));
    }

    [Fact]
    public void PutBackNeverMutatesTheInput()
    {
        string[] array = { "a", "slot", "c" };
        var list = new List<string>(array);

        string[] fromArray = HandbookInvocationList.PutBack(array, IsSlot, IsVanilla, "vanilla", 0);
        string[] fromList = HandbookInvocationList.PutBack(list, IsSlot, IsVanilla, "vanilla", 0);

        Assert.Equal(new[] { "a", "slot", "c" }, array);
        Assert.Equal(new[] { "a", "slot", "c" }, list);
        Assert.Equal(new[] { "a", "vanilla", "c" }, fromArray);
        Assert.Equal(new[] { "a", "vanilla", "c" }, fromList);
    }

    [Fact]
    public void PutBackNullPredicatesThrow()
    {
        string[] list = { "a", "slot" };
        Assert.Equal("remove",
            Assert.Throws<ArgumentNullException>(() => HandbookInvocationList.PutBack(list, null!, IsVanilla, "vanilla", 0)).ParamName);
        Assert.Equal("present",
            Assert.Throws<ArgumentNullException>(() => HandbookInvocationList.PutBack(list, IsSlot, null!, "vanilla", 0)).ParamName);
        // Also for a null list: the arguments are checked before the list is looked at.
        Assert.Throws<ArgumentNullException>(() => HandbookInvocationList.PutBack<string>(null, null!, IsVanilla, "vanilla", 0));
        Assert.Throws<ArgumentNullException>(() => HandbookInvocationList.PutBack<string>(null, IsSlot, null!, "vanilla", 0));
    }

    [Fact]
    public void PutBackUndoesReplaceFirst()
    {
        string[] original = { "first", "vanilla", "after", "last" };
        string[]? swapped = HandbookInvocationList.ReplaceFirst(original, IsVanilla, "slot", out int index);
        Assert.NotNull(swapped);
        Assert.Equal(original, HandbookInvocationList.PutBack(swapped, IsSlot, IsVanilla, "vanilla", index));
    }

    [Fact]
    public void PutBackOverARealInvocationListRunsVanillaInTheSlotAndKeepsTheOrder()
    {
        var log = new List<string>();
        Action first = () => log.Add("first");
        Action vanilla = () => log.Add("vanilla");
        Action ours = () => log.Add("ours");
        Action after = () => log.Add("after");
        Action last = () => log.Add("last");
        Func<Delegate, bool> isOurs = d => Equals(d, ours);
        Func<Delegate, bool> isVanilla = d => Equals(d, vanilla);

        var evt = (Action)Delegate.Combine(first, ours, after, last)!;
        Delegate[] list = evt.GetInvocationList();

        Delegate[] rebuilt = HandbookInvocationList.PutBack(list, isOurs, isVanilla, vanilla, 1);
        Assert.Equal(4, list.Length); // the original invocation list is untouched
        Assert.Same(ours, list[1]);

        var restored = (Action)Delegate.Combine(rebuilt)!;
        restored();
        Assert.Equal(new[] { "first", "vanilla", "after", "last" }, log);
        Assert.True(HandbookInvocationList.IsReplacedAt(restored.GetInvocationList(), 1, isOurs, isVanilla));

        // Our handler already gone (the list was rebuilt meanwhile): vanilla goes back to its recorded slot.
        log.Clear();
        Delegate[] withoutOurs = ((Action)Delegate.Combine(first, after, last)!).GetInvocationList();
        ((Action)Delegate.Combine(HandbookInvocationList.PutBack(withoutOurs, isOurs, isVanilla, vanilla, 1))!)();
        Assert.Equal(new[] { "first", "vanilla", "after", "last" }, log);

        // Vanilla already subscribed again: not run twice, our handler still removed.
        log.Clear();
        Delegate[] both = ((Action)Delegate.Combine(first, ours, vanilla, last)!).GetInvocationList();
        ((Action)Delegate.Combine(HandbookInvocationList.PutBack(both, isOurs, isVanilla, vanilla, 1))!)();
        Assert.Equal(new[] { "first", "vanilla", "last" }, log);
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

    // ---- Unknown -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void UnknownNullListGivesNone()
        => Assert.Empty(HandbookInvocationList.Unknown<string>(null, _ => false));

    [Fact]
    public void UnknownKeepsTheOrderAndSkipsNullsAndKnownItems()
    {
        var list = new string?[] { "vanilla", null, "modB", "ours", "modA", null, "modB" };
        var known = new HashSet<string> { "vanilla", "ours" };
        Assert.Equal(new[] { "modB", "modA", "modB" }, HandbookInvocationList.Unknown<string>(list, known.Contains));
    }

    [Fact]
    public void UnknownAsksThePredicateOncePerNonNullItem()
    {
        var asked = new List<string>();
        string[] result = HandbookInvocationList.Unknown<string>(new string?[] { "a", null, "b" }, s => { asked.Add(s); return s == "a"; });
        Assert.Equal(new[] { "a", "b" }, asked);
        Assert.Equal(new[] { "b" }, result);
    }

    [Fact]
    public void UnknownOverARealInvocationList()
    {
        int x = 0;
        Action ours = () => x++;
        Action foreign = () => x--;
        var combined = (Action)Delegate.Combine(ours, foreign, ours)!;
        Delegate[] unknown = HandbookInvocationList.Unknown<Delegate>(combined.GetInvocationList(), d => d.Equals(ours));
        Assert.Single(unknown);
        Assert.True(unknown[0].Equals(foreign));
    }

    [Fact]
    public void UnknownNullPredicateThrows()
        => Assert.Throws<ArgumentNullException>(() => HandbookInvocationList.Unknown<string>(new[] { "a" }, null!));
}
