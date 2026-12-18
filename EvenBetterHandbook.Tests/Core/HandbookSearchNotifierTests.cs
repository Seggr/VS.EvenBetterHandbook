using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookSearchNotifier"/> (when the public API raises <c>SearchChanged</c>): the first search, typing held until
/// <see cref="HandbookSearchNotifier.Poll"/> after the debounce, filter changes at once, a state equal to the last raised one, immediate
/// searches, Reset and a zero debounce. Also <see cref="HandbookSearchState.SameFilters"/>.
/// </summary>
public sealed class HandbookSearchNotifierTests
{
    private const long Debounce = 400;

    private static HandbookSearchState S(string query, string? tab = null, string? category = null, string? scope = "all")
        => new(query, tab, category, scope);

    [Fact]
    public void FirstObserveRaisesAtOnce()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        Assert.Equal(S("c"), notifier.Observe(S("c"), 0));
        Assert.Equal(S("c"), notifier.LastRaised);
        Assert.Null(notifier.Pending);
    }

    [Fact]
    public void TypingIsHeldUntilPollAfterTheDebounce()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S(""), 0);
        Assert.Null(notifier.Observe(S("c"), 100));
        Assert.Equal(S("c"), notifier.Pending);
        Assert.Null(notifier.Poll(100));
        Assert.Null(notifier.Poll(499));
        Assert.Equal(S("c"), notifier.Poll(500));
        Assert.Equal(S("c"), notifier.LastRaised);
        Assert.Null(notifier.Pending);
        Assert.Null(notifier.Poll(10_000)); // raised once
    }

    [Fact]
    public void TypingCopperRaisesOnce()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S(""), 0);
        int raised = 0;
        long now = 1000;
        foreach (string text in new[] { "c", "co", "cop", "copp", "coppe", "copper" })
        {
            if (notifier.Observe(S(text), now) is not null) raised++;
            if (notifier.Poll(now) is not null) raised++;
            now += 100;
        }
        Assert.Equal(0, raised);
        Assert.Equal(S("copper"), notifier.Poll(now + Debounce));
    }

    [Fact]
    public void ANewerKeystrokePushesTheDeadline()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S(""), 0);
        Assert.Null(notifier.Observe(S("c"), 1000));
        Assert.Null(notifier.Observe(S("co"), 1300));
        Assert.Null(notifier.Poll(1400)); // the first deadline passed, but a newer key came in
        Assert.Null(notifier.Poll(1699));
        Assert.Equal(S("co"), notifier.Poll(1700));
    }

    [Theory]
    [InlineData("guide", null, "all")]
    [InlineData(null, "tools", "all")]
    [InlineData(null, null, "title")]
    [InlineData(null, null, null)]
    public void AFilterChangeRaisesAtOnceAndDropsThePending(string? tab, string? category, string? scope)
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S(""), 0);
        Assert.Null(notifier.Observe(S("cop"), 100));
        HandbookSearchState changed = S("cop", tab, category, scope);
        Assert.Equal(changed, notifier.Observe(changed, 150));
        Assert.Null(notifier.Pending);
        Assert.Null(notifier.Poll(10_000));
        Assert.Equal(changed, notifier.LastRaised);
    }

    [Fact]
    public void AFilterChangeWithNewTextRaisesAtOnce()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S("iron"), 0);
        Assert.Equal(S("tin", "stack"), notifier.Observe(S("tin", "stack"), 10));
    }

    [Fact]
    public void EqualToTheLastRaisedRaisesNothingAndDropsThePending()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S("iron"), 0);
        Assert.Null(notifier.Observe(S("iron"), 10));
        // Typed and deleted again before the debounce elapsed.
        Assert.Null(notifier.Observe(S("iron2"), 20));
        Assert.NotNull(notifier.Pending);
        Assert.Null(notifier.Observe(S("iron"), 30));
        Assert.Null(notifier.Pending);
        Assert.Null(notifier.Poll(10_000));
        // Immediate does not raise an equal state either.
        Assert.Null(notifier.Observe(S("iron"), 40, immediate: true));
    }

    [Fact]
    public void ImmediateSkipsTheHold()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S(""), 0);
        Assert.Null(notifier.Observe(S("c"), 10));
        Assert.Equal(S("copper"), notifier.Observe(S("copper"), 20, immediate: true));
        Assert.Null(notifier.Pending);
        Assert.Null(notifier.Poll(10_000));
    }

    [Fact]
    public void TextOnlyChangeIsComparedWithThePendingFilters()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S("a"), 0);
        Assert.Null(notifier.Observe(S("ab"), 10)); // pending, same filters
        // Same filters as the pending one: still typing.
        Assert.Null(notifier.Observe(S("abc"), 20));
        Assert.Equal(S("abc"), notifier.Pending);
    }

    [Fact]
    public void NullQueryCountsAsEmpty()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        HandbookSearchState? raised = notifier.Observe(new HandbookSearchState(null!, null, null, null), 0);
        Assert.Equal(new HandbookSearchState("", null, null, null), raised);
        Assert.Null(notifier.Observe(new HandbookSearchState("", null, null, null), 1));
    }

    [Fact]
    public void ResetForgetsTheLastRaisedAndThePending()
    {
        var notifier = new HandbookSearchNotifier(Debounce);
        notifier.Observe(S("iron"), 0);
        notifier.Observe(S("iron ingot"), 10);
        notifier.Reset();
        Assert.Null(notifier.LastRaised);
        Assert.Null(notifier.Pending);
        Assert.Null(notifier.Poll(10_000));
        // The same state raises again (first search of the new session).
        Assert.Equal(S("iron"), notifier.Observe(S("iron"), 20));
    }

    [Fact]
    public void ZeroDebounceRaisesEveryChangeAtOnce()
    {
        var notifier = new HandbookSearchNotifier(0);
        Assert.Equal(0, notifier.DebounceMs);
        Assert.Equal(S("c"), notifier.Observe(S("c"), 0));
        Assert.Equal(S("co"), notifier.Observe(S("co"), 0));
        Assert.Null(notifier.Observe(S("co"), 0));
        Assert.Null(notifier.Pending);
    }

    [Fact]
    public void NegativeDebounceCountsAsZero() => Assert.Equal(0, new HandbookSearchNotifier(-5).DebounceMs);

    [Fact]
    public void SameFiltersComparesTabCategoryAndScopeOrdinally()
    {
        Assert.True(S("a", "t", "c", "s").SameFilters(S("b", "t", "c", "s")));
        Assert.False(S("a", "t").SameFilters(S("a", "T")));
        Assert.False(S("a", null, "c").SameFilters(S("a", null, "C")));
        Assert.False(S("a", scope: "all").SameFilters(S("a", scope: null)));
        Assert.True(S("a", null, null, null).SameFilters(S("b", null, null, null)));
    }
}
