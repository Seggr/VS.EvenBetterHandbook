using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookShardHeal.Apply"/>: only active entries (hidden included) whose page code and fingerprint match a heal get its title
/// and body; every other field and the order are kept; the last heal of a code wins; null when nothing changed; the applied count.
/// </summary>
public sealed class HandbookShardHealTests
{
    private static readonly DateTime Seen = new(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc);

    private static HandbookEntry Full(string key) => new()
    {
        Key = key,
        Title = "old title",
        Body = "old body",
        Kind = HandbookKind.Stack,
        CategoryCode = "stack",
        Domain = "mymod",
        CreativeTabs = new[] { "general" },
        IsDuplicate = true,
        Order = 12,
        SearchWeight = 1.5f,
        Visible = false,
        IsItemPage = true,
        Components = "ore",
        Keywords = "metal",
        ExcludedFromSearch = true,
        CustomCategories = "custom:m:metals",
        ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:lore", "dragons") }),
        Boost = 0.5f,
    };

    private static HandbookShardEntry E(string code, ulong? fingerprint = 1UL, bool inactive = false, bool hidden = false)
        => new(Full(code), fingerprint, inactive, Seen, hidden);

    private static HandbookPageHeal H(string code, ulong fingerprint = 1UL, string title = "new title", string body = "new body",
        string owner = "mymod")
        => new(owner, code, fingerprint, title, body);

    private static List<HandbookShardEntry>? Apply(IReadOnlyList<HandbookShardEntry> entries, params HandbookPageHeal[] heals)
        => HandbookShardHeal.Apply(entries, heals, out _);

    [Fact]
    public void MatchingActiveEntryGetsTheLiveTexts()
    {
        HandbookShardEntry entry = E("p");
        List<HandbookShardEntry>? healed = HandbookShardHeal.Apply(new[] { entry }, new[] { H("p") }, out int applied);
        Assert.Equal(1, applied);
        HandbookShardEntry result = Assert.Single(healed!);
        Assert.Equal("new title", result.Entry.Title);
        Assert.Equal("new body", result.Entry.Body);
    }

    [Fact]
    public void EveryOtherFieldIsKept()
    {
        HandbookShardEntry entry = E("p", 0xABCDUL);
        HandbookShardEntry result = Assert.Single(Apply(new[] { entry }, H("p", 0xABCDUL))!);
        Assert.Equal(entry.Entry with { Title = "new title", Body = "new body" }, result.Entry);
        Assert.Equal(entry.Fingerprint, result.Fingerprint);
        Assert.Equal(entry.Inactive, result.Inactive);
        Assert.Equal(entry.Hidden, result.Hidden);
        Assert.Equal(entry.LastSeenUtc, result.LastSeenUtc);
        Assert.Equal(entry.PageCode, result.PageCode);
        // The original entry is not changed.
        Assert.Equal("old title", entry.Entry.Title);
        Assert.Equal("old body", entry.Entry.Body);
    }

    [Fact]
    public void HiddenEntriesAreHealedAndStayHidden()
    {
        HandbookShardEntry result = Assert.Single(Apply(new[] { E("p", hidden: true) }, H("p"))!);
        Assert.Equal("new title", result.Entry.Title);
        Assert.True(result.Hidden);
        Assert.False(result.Inactive);
    }

    [Theory]
    [InlineData("new title", "old body")]
    [InlineData("old title", "new body")]
    public void EitherTextChangingHeals(string title, string body)
    {
        HandbookShardEntry result = Assert.Single(Apply(new[] { E("p") }, H("p", title: title, body: body))!);
        Assert.Equal(title, result.Entry.Title);
        Assert.Equal(body, result.Entry.Body);
    }

    [Fact]
    public void OrderAndUntouchedEntriesAreKept()
    {
        HandbookShardEntry a = E("a");
        HandbookShardEntry b = E("b");
        HandbookShardEntry c = E("c");
        List<HandbookShardEntry> healed = Apply(new[] { a, b, c }, H("b"))!;
        Assert.Equal(new[] { "a", "b", "c" }, healed.Select(e => e.PageCode));
        Assert.Same(a, healed[0]);
        Assert.NotSame(b, healed[1]);
        Assert.Equal("new title", healed[1].Entry.Title);
        Assert.Same(c, healed[2]);
    }

    [Fact]
    public void LastHealOfACodeWins()
    {
        List<HandbookShardEntry>? healed = HandbookShardHeal.Apply(new[] { E("p") },
            new[] { H("p", title: "first"), H("p", title: "second", body: "b2") }, out int applied);
        Assert.Equal(1, applied);
        Assert.Equal("second", healed![0].Entry.Title);
        Assert.Equal("b2", healed[0].Entry.Body);
    }

    [Fact]
    public void LastHealWinsEvenWhenItsFingerprintDoesNotMatch()
    {
        // The last heal replaces the earlier one of the code before the fingerprint check: a stale later heal heals nothing.
        Assert.Null(Apply(new[] { E("p", 1) }, H("p", 1), H("p", 2)));
    }

    [Fact]
    public void AppliedCountsTheHealedEntries()
    {
        List<HandbookShardEntry>? healed = HandbookShardHeal.Apply(new[] { E("a"), E("b"), E("c"), E("d", 2) },
            new[] { H("a"), H("c"), H("d", 1), H("missing") }, out int applied);
        Assert.Equal(2, applied);
        Assert.Equal(new[] { "new title", "old title", "new title", "old title" }, healed!.Select(e => e.Entry.Title));
    }

    [Fact]
    public void SameTextsChangeNothing()
    {
        List<HandbookShardEntry>? healed = HandbookShardHeal.Apply(new[] { E("p") }, new[] { H("p", title: "old title", body: "old body") },
            out int applied);
        Assert.Null(healed);
        Assert.Equal(0, applied);
    }

    [Fact]
    public void NullTextsCountAsEmpty()
    {
        HandbookShardEntry entry = new(new HandbookEntry { Key = "p", Title = null!, Body = null! }, 1UL, false, Seen);
        Assert.Null(Apply(new[] { entry }, H("p", title: "", body: "")));
        HandbookShardEntry healed = Assert.Single(Apply(new[] { E("p") }, H("p", title: null!, body: null!))!);
        Assert.Equal("", healed.Entry.Title);
        Assert.Equal("", healed.Entry.Body);
    }

    [Fact]
    public void WrongFingerprintChangesNothing()
    {
        List<HandbookShardEntry>? healed = HandbookShardHeal.Apply(new[] { E("p", 1) }, new[] { H("p", 2) }, out int applied);
        Assert.Null(healed);
        Assert.Equal(0, applied);
    }

    [Fact]
    public void EntryWithoutFingerprintIsNotHealed() => Assert.Null(Apply(new[] { E("p", null) }, H("p", 0)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InactiveEntriesAreNotHealed(bool hidden)
    {
        List<HandbookShardEntry>? healed = HandbookShardHeal.Apply(new[] { E("p", inactive: true, hidden: hidden) }, new[] { H("p") },
            out int applied);
        Assert.Null(healed);
        Assert.Equal(0, applied);
    }

    [Fact]
    public void PageCodesCompareOrdinal() => Assert.Null(Apply(new[] { E("p") }, H("P")));

    [Fact]
    public void HealsOfOtherCodesChangeNothing() => Assert.Null(Apply(new[] { E("a"), E("b") }, H("c")));

    [Fact]
    public void NoHealsChangeNothing()
    {
        Assert.Null(HandbookShardHeal.Apply(new[] { E("p") }, Array.Empty<HandbookPageHeal>(), out int applied));
        Assert.Equal(0, applied);
    }

    [Fact]
    public void NullHealsAndEmptyCodesAreSkipped()
    {
        Assert.Null(Apply(new[] { E("p") }, null!, H(""), H(null!)));
        HandbookShardEntry healed = Assert.Single(Apply(new[] { E("p") }, null!, H("p"), H(""))!);
        Assert.Equal("new title", healed.Entry.Title);
    }

    [Fact]
    public void NullEntriesAreDroppedFromAReturnedList()
    {
        List<HandbookShardEntry> healed = Apply(new[] { null!, E("p"), new HandbookShardEntry(null!, 1UL, false, Seen), E("q") }, H("p"))!;
        Assert.Equal(new[] { "p", "q" }, healed.Select(e => e.PageCode));
    }

    [Fact]
    public void NoEntriesChangeNothing() => Assert.Null(Apply(Array.Empty<HandbookShardEntry>(), H("p")));

    [Fact]
    public void ApplyRejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookShardHeal.Apply(null!, Array.Empty<HandbookPageHeal>(), out _));
        Assert.Throws<ArgumentNullException>(() => HandbookShardHeal.Apply(Array.Empty<HandbookShardEntry>(), null!, out _));
    }
}
