using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookPageState"/> (what the index holds of a page: Read, Of, value equality) and <see cref="HandbookPageChanges"/>
/// (which pages changed in place: the list overload and the function overload).
/// </summary>
public sealed class HandbookPageStateTests
{
    private sealed class P
    {
        public P(string name) => Name = name;

        public string Name { get; }

        public override string ToString() => Name;
    }

    private static HandbookPageState S(string title = "t", string text = "x", string? category = "stack", bool duplicate = false,
        float weight = 1f, bool visible = true) => new(title, text, category, duplicate, weight, visible);

    // ---- HandbookPageState ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void ReadTurnsNullTitleAndTextIntoEmpty()
    {
        HandbookPageState state = HandbookPageState.Read(null, null, null, false, 0f, true);
        Assert.Equal("", state.Title);
        Assert.Equal("", state.Text);
        Assert.Null(state.CategoryCode);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(1f, 2f)]
    [InlineData(-0.5f, 0.5f)]
    public void ReadWeightIsOnePlusTheOffset(float offset, float weight)
        => Assert.Equal(weight, HandbookPageState.Read("a", "b", "guide", true, offset, false).SearchWeight);

    [Fact]
    public void ReadKeepsEveryValue()
    {
        HandbookPageState state = HandbookPageState.Read("Title", "Text", "guide", true, 1f, false);
        Assert.Equal(new HandbookPageState("Title", "Text", "guide", true, 2f, false), state);
    }

    [Fact]
    public void OfReadsTheEntry()
    {
        var entry = new HandbookEntry
        {
            Key = "k", Title = "Iron", Body = "body", CategoryCode = "stack", IsDuplicate = true, SearchWeight = 3f, Visible = false,
        };
        Assert.Equal(new HandbookPageState("Iron", "body", "stack", true, 3f, false), HandbookPageState.Of(entry));
        // A page read with the same values (offset 2: weight 3) equals the entry's state.
        Assert.Equal(HandbookPageState.Read("Iron", "body", "stack", true, 2f, false), HandbookPageState.Of(entry));
    }

    [Fact]
    public void OfNullThrows() => Assert.Throws<ArgumentNullException>(() => HandbookPageState.Of(null!));

    [Fact]
    public void NaNWeightEqualsNaN()
    {
        Assert.Equal(S(weight: float.NaN), S(weight: float.NaN));
        Assert.True(S(weight: float.NaN) == S(weight: float.NaN));
        Assert.NotEqual(S(weight: float.NaN), S(weight: 1f));
    }

    [Fact]
    public void StringsCompareOrdinally()
    {
        Assert.NotEqual(S(title: "Iron"), S(title: "iron"));
        Assert.NotEqual(S(text: "é"), S(text: "é")); // canonically equal, ordinally different
        Assert.NotEqual(S(category: "Stack"), S(category: "stack"));
        Assert.NotEqual(S(category: null), S(category: ""));
    }

    // ---- Changed (list overload) ---------------------------------------------------------------------------------------------------

    [Fact]
    public void NullVersusNullIsUnchangedAndNullVersusStateIsChanged()
    {
        P a = new("a"), b = new("b"), c = new("c");
        var items = new[] { a, b, c };
        var before = new HandbookPageState?[] { null, null, S() };
        var after = new HandbookPageState?[] { null, S(), null };
        Assert.Equal(new[] { b, c }, HandbookPageChanges.Changed<P>(items, before, after));
    }

    public static IEnumerable<object[]> SingleFieldChanges()
    {
        yield return new object[] { "title", S(title: "other") };
        yield return new object[] { "text", S(text: "other") };
        yield return new object[] { "category", S(category: "guide") };
        yield return new object[] { "category null", S(category: null) };
        yield return new object[] { "duplicate", S(duplicate: true) };
        yield return new object[] { "weight", S(weight: 2f) };
        yield return new object[] { "visible", S(visible: false) };
    }

    [Theory]
    [MemberData(nameof(SingleFieldChanges))]
    public void EachSingleFieldChangeIsDetected(string field, HandbookPageState changed)
    {
        P a = new("a"), b = new("b");
        List<P> result = HandbookPageChanges.Changed<P>(new[] { a, b }, new HandbookPageState?[] { S(), S() },
            new HandbookPageState?[] { S(), changed });
        Assert.True(result.Count == 1 && ReferenceEquals(result[0], b), field);
    }

    [Fact]
    public void EqualStatesAreUnchanged()
    {
        P a = new("a");
        Assert.Empty(HandbookPageChanges.Changed<P>(new[] { a }, new HandbookPageState?[] { S(weight: float.NaN) },
            new HandbookPageState?[] { S(weight: float.NaN) }));
    }

    [Fact]
    public void AnItemListedTwiceIsReportedOnceInItemOrder()
    {
        P a = new("a"), b = new("b");
        var items = new[] { b, a, b, a };
        var before = new HandbookPageState?[] { S(), S(), S(), S() };
        var after = new HandbookPageState?[] { S(title: "1"), S(title: "2"), S(title: "3"), S() };
        Assert.Equal(new[] { b, a }, HandbookPageChanges.Changed<P>(items, before, after));
    }

    [Fact]
    public void NullItemsAreSkipped()
    {
        P a = new("a");
        var items = new P?[] { null, a };
        var before = new HandbookPageState?[] { S(), S() };
        var after = new HandbookPageState?[] { S(title: "changed"), S(title: "changed") };
        Assert.Equal(new[] { a }, HandbookPageChanges.Changed<P>(items, before, after));
    }

    [Fact]
    public void AShorterOrNullStateListCountsAsNull()
    {
        P a = new("a"), b = new("b"), c = new("c");
        var items = new[] { a, b, c };
        // Position 2 is missing from "before" (null) but has a state after: changed. Position 1 missing after: changed.
        Assert.Equal(new[] { b, c }, HandbookPageChanges.Changed<P>(items, new HandbookPageState?[] { S(), S() },
            new HandbookPageState?[] { S(), null, S() }));
        // A null "after" list: every position with a state before is changed, null-before ones are not.
        Assert.Equal(new[] { a, c }, HandbookPageChanges.Changed<P>(items, new HandbookPageState?[] { S(), null, S() }, null));
        // Both null: nothing changed.
        Assert.Empty(HandbookPageChanges.Changed<P>(items, (IReadOnlyList<HandbookPageState?>?)null, null));
    }

    [Fact]
    public void NullItemListGivesEmpty()
    {
        Assert.Empty(HandbookPageChanges.Changed<P>(null, new HandbookPageState?[] { S() }, new HandbookPageState?[] { S(title: "x") }));
        Assert.Empty(HandbookPageChanges.Changed<P>(null, (Func<P, HandbookPageState?>)(_ => S()), _ => S(title: "x")));
    }

    // ---- Changed (function overload) -----------------------------------------------------------------------------------------------

    [Fact]
    public void ThrowingCurrentCountsAsUnreadable()
    {
        P a = new("a"), b = new("b");
        var known = new Dictionary<P, HandbookPageState> { [a] = S() };
        List<P> result = HandbookPageChanges.Changed<P>(new[] { a, b },
            p => known.TryGetValue(p, out HandbookPageState s) ? s : null,
            _ => throw new InvalidOperationException("broken page"));
        // a: known state vs unreadable -> changed; b: nothing known vs unreadable -> null vs null, unchanged.
        Assert.Equal(new[] { a }, result);
    }

    [Fact]
    public void MissingKnownStateVersusReadablePageIsChanged()
    {
        P a = new("a"), b = new("b");
        var known = new Dictionary<P, HandbookPageState> { [a] = S() };
        List<P> result = HandbookPageChanges.Changed<P>(new[] { a, b },
            p => known.TryGetValue(p, out HandbookPageState s) ? s : null,
            _ => S());
        Assert.Equal(new[] { b }, result);
    }

    [Fact]
    public void CurrentIsCalledOncePerNonNullItem()
    {
        P a = new("a"), b = new("b");
        var calls = new List<P>();
        HandbookPageChanges.Changed<P>(new P?[] { a, null, b }, _ => S(), p => { calls.Add(p); return S(); });
        Assert.Equal(new[] { a, b }, calls);
    }

    [Fact]
    public void FunctionOverloadNullDelegatesThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookPageChanges.Changed<P>(new[] { new P("a") }, null!, _ => S()));
        Assert.Throws<ArgumentNullException>(() => HandbookPageChanges.Changed<P>(new[] { new P("a") }, _ => S(), null!));
    }
}
