using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookTagNames"/> (TODO-0035): tag sets and tag conditions as load-independent text (names, not handles), ordinal order,
/// unknown handles (#n, counted), the condition forms (none / all() / any() / [a!b]) and escaping so that no two different inputs collide.
/// </summary>
public sealed class HandbookTagNamesTests
{
    private static HandbookTagNames Names(params (ushort Handle, string Name)[] entries)
    {
        var map = new Dictionary<ushort, string>();
        foreach ((ushort handle, string name) in entries)
        {
            map[handle] = name;
        }
        return new HandbookTagNames(map);
    }

    private static (ushort[]? Required, ushort[]? Forbidden) Cond(ushort[]? required, ushort[]? forbidden) => (required, forbidden);

    [Fact]
    public void NullTableThrows()
        => Assert.Throws<ArgumentNullException>(() => new HandbookTagNames(null!));

    // ---- Set -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SameNamesUnderDifferentHandlesGiveTheSameText()
    {
        // Two loads: the registry numbered the same tags differently.
        HandbookTagNames first = Names((9, "hide"), (10, "leather"));
        HandbookTagNames second = Names((44, "hide"), (43, "leather"));
        Assert.Equal("hide,leather", first.Set(new ushort[] { 9, 10 }));
        Assert.Equal("hide,leather", second.Set(new ushort[] { 44, 43 }));
        Assert.Equal(0, first.Unknown);
        Assert.Equal(0, second.Unknown);
    }

    [Theory]
    [InlineData(new ushort[] { 1, 2, 3, 4 })]
    [InlineData(new ushort[] { 4, 3, 2, 1 })]
    [InlineData(new ushort[] { 3, 1, 4, 2 })]
    [InlineData(new ushort[] { 2, 4, 1, 3 })]
    public void SetIsInOrdinalOrderWhateverTheInputOrder(ushort[] handles)
    {
        // Ordinal, not culture: uppercase before lowercase, "a" before "a-b" before "ab".
        HandbookTagNames names = Names((1, "ab"), (2, "a-b"), (3, "B"), (4, "a"));
        Assert.Equal("B,a,a-b,ab", names.Set(handles));
    }

    [Fact]
    public void SetKeepsDuplicates()
        => Assert.Equal("hide,hide", Names((9, "hide")).Set(new ushort[] { 9, 9 }));

    [Fact]
    public void EmptySetGivesEmptyText()
    {
        HandbookTagNames names = Names((1, "a"));
        Assert.Equal("", names.Set(ReadOnlySpan<ushort>.Empty));
        Assert.Equal("", names.Set(Array.Empty<ushort>()));
        Assert.Equal(0, names.Unknown);
    }

    [Fact]
    public void UnknownHandleIsWrittenAsHashNumberAndCounted()
    {
        HandbookTagNames names = Names((9, "hide"));
        Assert.Equal("#77,hide", names.Set(new ushort[] { 9, 77 }));
        Assert.Equal(1, names.Unknown);
        // Every occurrence counts, across calls.
        Assert.Equal("#77,#77", names.Set(new ushort[] { 77, 77 }));
        Assert.Equal(3, names.Unknown);
    }

    [Fact]
    public void UnknownHandleStaysInSortedPosition()
    {
        // '"' (0x22) < '#' (0x23) < 'h': the unknown token sorts between the two names, by ordinal text.
        HandbookTagNames names = Names((1, "\"quoted"), (2, "hide"));
        Assert.Equal("\"quoted,#5,hide", names.Set(new ushort[] { 2, 5, 1 }));
        Assert.Equal("\"quoted,#5,hide", names.Set(new ushort[] { 5, 1, 2 }));
        // Unknowns among themselves sort as text, not as numbers.
        Assert.Equal("#10,#9", names.Set(new ushort[] { 9, 10 }));
        Assert.Equal(4, names.Unknown);
    }

    [Fact]
    public void NullNameCountsAsUnknown()
    {
        var map = new Dictionary<ushort, string> { [3] = null! };
        var names = new HandbookTagNames(map);
        Assert.Equal("#3", names.Set(new ushort[] { 3 }));
        Assert.Equal(1, names.Unknown);
    }

    // ---- Condition -----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullConditionsGiveNone(bool disjunctive)
        => Assert.Equal("none", Names().Condition(null, disjunctive));

    [Theory]
    [InlineData(false, "all()")]
    [InlineData(true, "any()")]
    public void EmptyConditionListGivesAllOrAny(bool disjunctive, string expected)
        => Assert.Equal(expected, Names().Condition(Array.Empty<(ushort[]?, ushort[]?)>(), disjunctive));

    [Fact]
    public void BracketForms()
    {
        HandbookTagNames names = Names((1, "a"), (2, "b"));
        Assert.Equal("all([a!b])", names.Condition(new[] { Cond(new ushort[] { 1 }, new ushort[] { 2 }) }, false));
        Assert.Equal("all([a])", names.Condition(new[] { Cond(new ushort[] { 1 }, Array.Empty<ushort>()) }, false));
        Assert.Equal("all([!b])", names.Condition(new[] { Cond(Array.Empty<ushort>(), new ushort[] { 2 }) }, false));
        Assert.Equal("all([])", names.Condition(new[] { Cond(Array.Empty<ushort>(), Array.Empty<ushort>()) }, false));
    }

    [Fact]
    public void DocumentedExample()
    {
        HandbookTagNames names = Names((7, "leather"), (3, "hide"), (12, "fur"), (5, "metal"));
        var conditions = new[]
        {
            Cond(new ushort[] { 5 }, null),
            Cond(new ushort[] { 7, 3 }, new ushort[] { 12 }),
        };
        Assert.Equal("all([hide,leather!fur];[metal])", names.Condition(conditions, false));
    }

    [Fact]
    public void PermutedConditionsGiveTheSameText()
    {
        HandbookTagNames names = Names((1, "a"), (2, "b"), (3, "c"), (4, "d"));
        var one = new[]
        {
            Cond(new ushort[] { 3 }, new ushort[] { 4 }),
            Cond(new ushort[] { 2, 1 }, null),
            Cond(null, new ushort[] { 4, 2 }),
        };
        var two = new[]
        {
            Cond(null, new ushort[] { 2, 4 }),
            Cond(new ushort[] { 1, 2 }, null),
            Cond(new ushort[] { 3 }, new ushort[] { 4 }),
        };
        string expected = "all([!b,d];[a,b];[c!d])";
        Assert.Equal(expected, names.Condition(one, false));
        Assert.Equal(expected, names.Condition(two, false));
    }

    [Fact]
    public void SameConditionsUnderDifferentHandlesGiveTheSameText()
    {
        HandbookTagNames first = Names((1, "hide"), (2, "fur"));
        HandbookTagNames second = Names((20, "hide"), (10, "fur"));
        Assert.Equal(
            first.Condition(new[] { Cond(new ushort[] { 1 }, new ushort[] { 2 }) }, true),
            second.Condition(new[] { Cond(new ushort[] { 20 }, new ushort[] { 10 }) }, true));
    }

    [Fact]
    public void DisjunctiveFlagChangesTheText()
    {
        HandbookTagNames names = Names((1, "a"));
        var conditions = new[] { Cond(new ushort[] { 1 }, null) };
        string all = names.Condition(conditions, false);
        string any = names.Condition(conditions, true);
        Assert.Equal("all([a])", all);
        Assert.Equal("any([a])", any);
        Assert.NotEqual(all, any);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyConditionInsideAListDiffersFromAnEmptyList(bool disjunctive)
    {
        HandbookTagNames names = Names();
        string emptyList = names.Condition(Array.Empty<(ushort[]?, ushort[]?)>(), disjunctive);
        string oneEmpty = names.Condition(new[] { Cond(null, null) }, disjunctive);
        string twoEmpty = names.Condition(new[] { Cond(null, null), Cond(null, null) }, disjunctive);
        Assert.NotEqual(emptyList, oneEmpty);
        Assert.NotEqual(oneEmpty, twoEmpty);
        Assert.NotEqual("none", emptyList);
        Assert.Equal(disjunctive ? "any([])" : "all([])", oneEmpty);
        Assert.Equal(disjunctive ? "any([];[])" : "all([];[])", twoEmpty);
    }

    [Fact]
    public void NullArraysAreTreatedAsEmpty()
    {
        HandbookTagNames names = Names((1, "a"), (2, "b"));
        Assert.Equal(
            names.Condition(new[] { Cond(Array.Empty<ushort>(), Array.Empty<ushort>()) }, false),
            names.Condition(new[] { Cond(null, null) }, false));
        Assert.Equal("all([a])", names.Condition(new[] { Cond(new ushort[] { 1 }, null) }, false));
        Assert.Equal("all([!b])", names.Condition(new[] { Cond(null, new ushort[] { 2 }) }, false));
        Assert.Equal(0, names.Unknown);
    }

    [Fact]
    public void UnknownHandlesInConditionsAreCounted()
    {
        HandbookTagNames names = Names((1, "a"));
        Assert.Equal("all([#2!#3])", names.Condition(new[] { Cond(new ushort[] { 2 }, new ushort[] { 3 }) }, false));
        Assert.Equal(2, names.Unknown);
    }

    // ---- Escape --------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("hide")]
    [InlineData("metal-ingot")]
    [InlineData("game:tag_1.x")]
    public void PlainNamesAreReturnedUnchanged(string name)
        => Assert.Same(name, HandbookTagNames.Escape(name));

    [Theory]
    [InlineData('\\')]
    [InlineData(',')]
    [InlineData(';')]
    [InlineData('!')]
    [InlineData('#')]
    [InlineData('[')]
    [InlineData(']')]
    [InlineData('(')]
    [InlineData(')')]
    public void EachSpecialCharacterGetsABackslash(char c)
    {
        Assert.Equal("\\" + c, HandbookTagNames.Escape(c.ToString()));
        Assert.Equal("a\\" + c + "b", HandbookTagNames.Escape("a" + c + "b"));
        Assert.Equal("\\" + c + "\\" + c, HandbookTagNames.Escape(new string(c, 2)));
    }

    [Fact]
    public void AllSpecialCharactersTogether()
        => Assert.Equal(@"\\\,\;\!\#\[\]\(\)", HandbookTagNames.Escape(@"\,;!#[]()"));

    [Fact]
    public void EscapeNullThrows()
        => Assert.Throws<ArgumentNullException>(() => HandbookTagNames.Escape(null!));

    [Fact]
    public void SetEscapesNames()
        => Assert.Equal(@"a\,b", Names((1, "a,b")).Set(new ushort[] { 1 }));

    [Fact]
    public void NameHashNumberDoesNotCollideWithUnknownHandle()
    {
        HandbookTagNames names = Names((1, "#5"));
        string named = names.Set(new ushort[] { 1 });
        string unknown = names.Set(new ushort[] { 5 });
        Assert.Equal(@"\#5", named);
        Assert.Equal("#5", unknown);
        Assert.NotEqual(named, unknown);
        Assert.Equal(1, names.Unknown);
    }

    [Fact]
    public void NameWithCommaDoesNotCollideWithTwoNames()
    {
        HandbookTagNames names = Names((1, "a,b"), (2, "a"), (3, "b"));
        Assert.NotEqual(names.Set(new ushort[] { 1 }), names.Set(new ushort[] { 2, 3 }));
    }

    [Fact]
    public void NameWithBackslashCommaDoesNotCollideWithEscapedComma()
    {
        // "a\" + "b" (two names) vs "a\,b" (one name): without escaping '\' both would read a\,b.
        HandbookTagNames names = Names((1, "a\\"), (2, "b"), (3, "a,b"));
        Assert.NotEqual(names.Set(new ushort[] { 1, 2 }), names.Set(new ushort[] { 3 }));
    }

    [Fact]
    public void NamesWithConditionPunctuationDoNotCollideWithConditionStructure()
    {
        // One required name "a!b" vs required "a" forbidding "b".
        HandbookTagNames bang = Names((1, "a!b"), (2, "a"), (3, "b"));
        Assert.NotEqual(
            bang.Condition(new[] { Cond(new ushort[] { 1 }, null) }, false),
            bang.Condition(new[] { Cond(new ushort[] { 2 }, new ushort[] { 3 }) }, false));

        // One condition with the name "a];[b" vs two conditions [a] and [b].
        HandbookTagNames brackets = Names((1, "a];[b"), (2, "a"), (3, "b"));
        Assert.NotEqual(
            brackets.Condition(new[] { Cond(new ushort[] { 1 }, null) }, false),
            brackets.Condition(new[] { Cond(new ushort[] { 2 }, null), Cond(new ushort[] { 3 }, null) }, false));

        // A name that spells a whole condition.
        HandbookTagNames paren = Names((1, "all()"));
        Assert.Equal(@"all([all\(\)])", paren.Condition(new[] { Cond(new ushort[] { 1 }, null) }, false));
    }
}
