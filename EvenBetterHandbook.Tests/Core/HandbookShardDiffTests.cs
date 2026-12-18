using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookShardDiff"/>: <see cref="HandbookShardDiff.SameContent"/> compares every indexed field (API contract 3 extras
/// included) but <see cref="HandbookEntry.Order"/>; <see cref="HandbookShardDiff.SameShard"/> compares page codes, fingerprints, inactive
/// flags, hidden flags (<see cref="HandbookShardDiff.IsHidden"/>: only on active entries), content and last seen drift (tolerated below <see cref="HandbookReusePlanner.LastSeenRefresh"/>), and rejects duplicates.
/// </summary>
public sealed class HandbookShardDiffTests
{
    private static readonly DateTime Seen = new(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc);

    private static HandbookEntry Full(string key = "item-mymod-ingot") => new()
    {
        Key = key,
        Title = "iron ingot",
        Body = "smelted from ore",
        Kind = HandbookKind.Stack,
        CategoryCode = "stack",
        Domain = "mymod",
        CreativeTabs = new[] { "general", "items" },
        IsDuplicate = false,
        Order = 12,
        SearchWeight = 1.5f,
        Visible = true,
        IsItemPage = true,
        Components = "ore\ncharcoal",
        Keywords = "metal\nbar",
        ExcludedFromSearch = false,
        CustomCategories = "custom:m:metals",
        ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:lore", "dragons") }),
        Boost = 0.5f,
    };

    private static HandbookShardEntry E(string code, ulong? fingerprint = 1UL, bool inactive = false, DateTime? lastSeen = null,
        HandbookEntry? entry = null, bool hidden = false)
        => new(entry ?? Full(code), fingerprint, inactive, lastSeen ?? Seen, hidden);

    // ---- SameContent ----

    [Fact]
    public void SameContentOfEqualEntries() => Assert.True(HandbookShardDiff.SameContent(Full(), Full()));

    [Fact]
    public void SameContentOfOneEntry()
    {
        HandbookEntry entry = Full();
        Assert.True(HandbookShardDiff.SameContent(entry, entry));
    }

    [Fact]
    public void SameContentOfNulls()
    {
        Assert.True(HandbookShardDiff.SameContent(null, null));
        Assert.False(HandbookShardDiff.SameContent(Full(), null));
        Assert.False(HandbookShardDiff.SameContent(null, Full()));
    }

    public static IEnumerable<object[]> FieldChanges()
    {
        static object[] Row(string field, Func<HandbookEntry, HandbookEntry> change) => new object[] { field, change };
        yield return Row("Key", e => e with { Key = "item-mymod-other" });
        yield return Row("Key case", e => e with { Key = e.Key.ToUpperInvariant() });
        yield return Row("Title", e => e with { Title = "copper ingot" });
        yield return Row("Title case", e => e with { Title = "Iron ingot" });
        yield return Row("Body", e => e with { Body = "smelted from ore." });
        yield return Row("Kind", e => e with { Kind = HandbookKind.Guide });
        yield return Row("CategoryCode", e => e with { CategoryCode = "guide" });
        yield return Row("CategoryCode to null", e => e with { CategoryCode = null });
        yield return Row("Domain", e => e with { Domain = "game" });
        yield return Row("CreativeTabs order", e => e with { CreativeTabs = new[] { "items", "general" } });
        yield return Row("CreativeTabs added", e => e with { CreativeTabs = new[] { "general", "items", "more" } });
        yield return Row("CreativeTabs removed", e => e with { CreativeTabs = new[] { "general" } });
        yield return Row("CreativeTabs empty", e => e with { CreativeTabs = Array.Empty<string>() });
        yield return Row("CreativeTabs case", e => e with { CreativeTabs = new[] { "General", "items" } });
        yield return Row("IsDuplicate", e => e with { IsDuplicate = true });
        yield return Row("SearchWeight", e => e with { SearchWeight = 2f });
        yield return Row("SearchWeight one ulp", e => e with { SearchWeight = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(1.5f) + 1) });
        yield return Row("Visible", e => e with { Visible = false });
        yield return Row("IsItemPage", e => e with { IsItemPage = false });
        yield return Row("Components", e => e with { Components = "ore" });
        yield return Row("Keywords", e => e with { Keywords = "metal" });
        yield return Row("ExcludedFromSearch", e => e with { ExcludedFromSearch = true });
        yield return Row("CustomCategories", e => e with { CustomCategories = "custom:m:other" });
        yield return Row("ScopeTexts text", e => e with { ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:lore", "wyverns") }) });
        yield return Row("ScopeTexts code", e => e with { ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:tale", "dragons") }) });
        yield return Row("ScopeTexts added", e => e with
        {
            ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:lore", "dragons"), ("custom:m:z", "more") }),
        });
        yield return Row("ScopeTexts empty", e => e with { ScopeTexts = HandbookScopeTexts.Empty });
        yield return Row("Boost", e => e with { Boost = 0.25f });
        yield return Row("Boost zero", e => e with { Boost = 0f });
    }

    [Theory]
    [MemberData(nameof(FieldChanges))]
    public void AnyIndexedFieldChangeIsDifferent(string field, Func<HandbookEntry, HandbookEntry> change)
    {
        HandbookEntry a = Full();
        HandbookEntry b = change(Full());
        Assert.False(HandbookShardDiff.SameContent(a, b), field);
        Assert.False(HandbookShardDiff.SameContent(b, a), field + " (reversed)");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void OrderIsIgnored(int order) => Assert.True(HandbookShardDiff.SameContent(Full(), Full() with { Order = order }));

    public static IEnumerable<object[]> NullStringFields()
    {
        static object[] Row(string field, Func<HandbookEntry, HandbookEntry> toNull, Func<HandbookEntry, HandbookEntry> toEmpty)
            => new object[] { field, toNull, toEmpty };
        yield return Row("Title", e => e with { Title = null! }, e => e with { Title = "" });
        yield return Row("Body", e => e with { Body = null! }, e => e with { Body = "" });
        yield return Row("Domain", e => e with { Domain = null! }, e => e with { Domain = "" });
        yield return Row("Components", e => e with { Components = null! }, e => e with { Components = "" });
        yield return Row("Keywords", e => e with { Keywords = null! }, e => e with { Keywords = "" });
        yield return Row("CustomCategories", e => e with { CustomCategories = null! }, e => e with { CustomCategories = "" });
    }

    [Theory]
    [MemberData(nameof(NullStringFields))]
    public void NullStringsEqualEmpty(string field, Func<HandbookEntry, HandbookEntry> toNull, Func<HandbookEntry, HandbookEntry> toEmpty)
    {
        Assert.True(HandbookShardDiff.SameContent(toNull(Full()), toEmpty(Full())), field);
        Assert.True(HandbookShardDiff.SameContent(toEmpty(Full()), toNull(Full())), field + " (reversed)");
        Assert.False(HandbookShardDiff.SameContent(toNull(Full()), Full()), field + " (null vs a value)");
    }

    [Fact]
    public void NullKeyEqualsEmptyKey()
        => Assert.True(HandbookShardDiff.SameContent(Full() with { Key = null! }, Full() with { Key = "" }));

    [Fact]
    public void CategoryCodeNullAndEmptyDiffer()
    {
        // Pinned (intentional): CategoryCode is compared exactly with string.Equals, not through the null-as-"" helper, so a missing
        // category and an empty one are different (the shard format keeps the two apart and the index treats them differently).
        Assert.False(HandbookShardDiff.SameContent(Full() with { CategoryCode = null }, Full() with { CategoryCode = "" }));
        Assert.False(HandbookShardDiff.SameContent(Full() with { CategoryCode = "" }, Full() with { CategoryCode = null }));
        Assert.True(HandbookShardDiff.SameContent(Full() with { CategoryCode = null }, Full() with { CategoryCode = null }));
        Assert.True(HandbookShardDiff.SameContent(Full() with { CategoryCode = "" }, Full() with { CategoryCode = "" }));
    }

    [Fact]
    public void StoredEmptyCategoryAndFreshNullCategoryAreDifferentShards()
    {
        HandbookShardEntry stored = E("a", entry: Full("a") with { CategoryCode = "" });
        HandbookShardEntry fresh = E("a", entry: Full("a") with { CategoryCode = null });
        Assert.False(HandbookShardDiff.SameShard(new[] { stored }, new[] { fresh }));
        Assert.False(HandbookShardDiff.SameShard(new[] { fresh }, new[] { stored }));
    }

    [Fact]
    public void NullCreativeTabsEqualEmpty()
    {
        Assert.True(HandbookShardDiff.SameContent(Full() with { CreativeTabs = null! }, Full() with { CreativeTabs = Array.Empty<string>() }));
        Assert.True(HandbookShardDiff.SameContent(Full() with { CreativeTabs = null! }, Full() with { CreativeTabs = null! }));
        Assert.False(HandbookShardDiff.SameContent(Full() with { CreativeTabs = null! }, Full()));
    }

    [Fact]
    public void CreativeTabsCompareByValueInOrder()
    {
        HandbookEntry a = Full() with { CreativeTabs = new List<string> { "general", "items" } };
        HandbookEntry b = Full() with { CreativeTabs = new[] { "general", "items" } };
        Assert.True(HandbookShardDiff.SameContent(a, b));
    }

    [Fact]
    public void NullCreativeTabElementsAreSkipped()
    {
        // HandbookShardFormat.Write drops null tabs, so SameContent skips them too: a fresh entry equals its own read-back.
        static bool Tabs(string[] a, string[] b)
            => HandbookShardDiff.SameContent(Full() with { CreativeTabs = a }, Full() with { CreativeTabs = b })
                && HandbookShardDiff.SameContent(Full() with { CreativeTabs = b }, Full() with { CreativeTabs = a });

        Assert.True(Tabs(new[] { "a", null!, "b" }, new[] { "a", "b" }));
        Assert.True(Tabs(new[] { null!, "a", "b", null! }, new[] { "a", "b" }));
        Assert.True(Tabs(new[] { "a", null! }, new[] { "a", null! }));
        Assert.True(Tabs(new[] { "a", null! }, new[] { null!, "a" }));
        Assert.True(Tabs(new string[] { null! }, Array.Empty<string>()));
        Assert.True(Tabs(new string[] { null!, null! }, Array.Empty<string>()));
        Assert.True(HandbookShardDiff.SameContent(Full() with { CreativeTabs = new string[] { null! } }, Full() with { CreativeTabs = null! }));
        Assert.True(HandbookShardDiff.SameContent(Full() with { CreativeTabs = null! }, Full() with { CreativeTabs = new string[] { null! } }));
    }

    [Fact]
    public void NullCreativeTabElementsStillCompareOrderCaseAndEmpty()
    {
        static bool Tabs(string[] a, string[] b)
            => HandbookShardDiff.SameContent(Full() with { CreativeTabs = a }, Full() with { CreativeTabs = b })
                || HandbookShardDiff.SameContent(Full() with { CreativeTabs = b }, Full() with { CreativeTabs = a });

        // A null tab is skipped, an empty one is a real tab.
        Assert.False(Tabs(new[] { "a", null! }, new[] { "a", "" }));
        Assert.False(Tabs(new string[] { null! }, new[] { "" }));
        Assert.False(Tabs(new[] { "a", null!, "b" }, new[] { "b", "a" }));
        Assert.False(Tabs(new[] { "a", null!, "b" }, new[] { "A", "b" }));
        Assert.False(Tabs(new[] { "a", null!, "b" }, new[] { "a" }));
        Assert.False(Tabs(new[] { "a", null!, "b" }, new[] { "a", "b", "c" }));
        Assert.False(Tabs(new string[] { null! }, new[] { "a" }));
    }

    [Fact]
    public void EntryWithNullCreativeTabsIsSameAsItsShardReadBack()
    {
        HandbookShardEntry[] entries =
        {
            E("a", entry: Full("a") with { CreativeTabs = new[] { "general", null!, "items" } }),
            E("b", entry: Full("b") with { CreativeTabs = new string[] { null! } }),
            E("c", entry: Full("c") with { CreativeTabs = new[] { null!, "x", null! } }),
        };
        using var ms = new MemoryStream();
        HandbookShardFormat.Write(ms, 7UL, "mymod", entries);
        ms.Position = 0;
        HandbookShardReadResult read = HandbookShardFormat.Read(ms, 7UL, "mymod");
        Assert.True(read.Success, read.Error);
        Assert.Equal(new[] { "general", "items" }, read.Shard!.Entries[0].Entry.CreativeTabs);
        for (int i = 0; i < entries.Length; i++)
        {
            Assert.True(HandbookShardDiff.SameContent(entries[i].Entry, read.Shard.Entries[i].Entry), entries[i].PageCode);
            Assert.True(HandbookShardDiff.SameContent(read.Shard.Entries[i].Entry, entries[i].Entry), entries[i].PageCode + " (reversed)");
        }
        Assert.True(HandbookShardDiff.SameShard(read.Shard.Entries, entries));
    }

    [Fact]
    public void NullScopeTextsEqualEmpty()
    {
        Assert.True(HandbookShardDiff.SameContent(Full() with { ScopeTexts = null! }, Full() with { ScopeTexts = HandbookScopeTexts.Empty }));
        Assert.True(HandbookShardDiff.SameContent(Full() with { ScopeTexts = HandbookScopeTexts.Empty }, Full() with { ScopeTexts = null! }));
        Assert.False(HandbookShardDiff.SameContent(Full() with { ScopeTexts = null! }, Full()));
    }

    [Fact]
    public void ScopeTextsCompareByValue()
    {
        HandbookEntry a = Full() with { ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("b", "2"), ("a", "1") }) };
        HandbookEntry b = Full() with { ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("a", "1"), ("b", "2") }) };
        Assert.True(HandbookShardDiff.SameContent(a, b));
    }

    [Theory]
    [InlineData(float.NaN, float.NaN, true)]
    [InlineData(0f, -0f, true)]
    [InlineData(float.PositiveInfinity, float.PositiveInfinity, true)]
    [InlineData(float.PositiveInfinity, float.NegativeInfinity, false)]
    [InlineData(1f, 1.0001f, false)]
    [InlineData(float.Epsilon, 0f, false)]
    public void FloatsCompareWithFloatEquals(float x, float y, bool same)
    {
        Assert.Equal(same, HandbookShardDiff.SameContent(Full() with { SearchWeight = x }, Full() with { SearchWeight = y }));
        Assert.Equal(same, HandbookShardDiff.SameContent(Full() with { Boost = x }, Full() with { Boost = y }));
    }

    [Fact]
    public void ShardRoundTripKeepsTheSameContent()
    {
        HandbookShardEntry[] entries =
        {
            E("a"),
            E("b", entry: new HandbookEntry { Key = "b", Title = "plain", CategoryCode = null }),
            E("c", entry: Full("c") with { CategoryCode = "", CreativeTabs = Array.Empty<string>(), ScopeTexts = HandbookScopeTexts.Empty }),
        };
        using var ms = new MemoryStream();
        HandbookShardFormat.Write(ms, 7UL, "mymod", entries);
        ms.Position = 0;
        HandbookShardReadResult read = HandbookShardFormat.Read(ms, 7UL, "mymod");
        Assert.True(read.Success, read.Error);
        for (int i = 0; i < entries.Length; i++)
        {
            Assert.True(HandbookShardDiff.SameContent(entries[i].Entry, read.Shard!.Entries[i].Entry), entries[i].PageCode);
        }
        Assert.True(HandbookShardDiff.SameShard(read.Shard!.Entries, entries));
    }

    // ---- SameShard ----

    [Fact]
    public void SameShardOfEqualEntries()
        => Assert.True(HandbookShardDiff.SameShard(new[] { E("a"), E("b") }, new[] { E("a"), E("b") }));

    [Fact]
    public void SameShardIgnoresEntryOrder()
        => Assert.True(HandbookShardDiff.SameShard(new[] { E("a"), E("b"), E("c") }, new[] { E("c"), E("a"), E("b") }));

    [Fact]
    public void SameShardIgnoresOrderField()
        => Assert.True(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("a", entry: Full("a") with { Order = 999 }) }));

    [Fact]
    public void NoFileAndNothingToWriteAreSame()
    {
        Assert.True(HandbookShardDiff.SameShard(null, Array.Empty<HandbookShardEntry>()));
        Assert.True(HandbookShardDiff.SameShard(Array.Empty<HandbookShardEntry>(), Array.Empty<HandbookShardEntry>()));
        Assert.True(HandbookShardDiff.SameShard(null, new HandbookShardEntry[] { null! }));
    }

    [Fact]
    public void NoFileAndEntriesToWriteDiffer() => Assert.False(HandbookShardDiff.SameShard(null, new[] { E("a") }));

    [Fact]
    public void EntriesInFileAndNothingToWriteDiffer() => Assert.False(HandbookShardDiff.SameShard(new[] { E("a") }, Array.Empty<HandbookShardEntry>()));

    [Fact]
    public void AddedCodeDiffers() => Assert.False(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("a"), E("b") }));

    [Fact]
    public void RemovedCodeDiffers() => Assert.False(HandbookShardDiff.SameShard(new[] { E("a"), E("b") }, new[] { E("a") }));

    [Fact]
    public void ReplacedCodeDiffers() => Assert.False(HandbookShardDiff.SameShard(new[] { E("a"), E("b") }, new[] { E("a"), E("c") }));

    [Fact]
    public void CodesCompareOrdinal() => Assert.False(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("A", entry: Full("a") with { Key = "A" }) }));

    [Theory]
    [InlineData(1UL, 2UL)]
    [InlineData(1UL, null)]
    [InlineData(null, 1UL)]
    [InlineData(0UL, ulong.MaxValue)]
    public void FingerprintChangeDiffers(ulong? before, ulong? after)
        => Assert.False(HandbookShardDiff.SameShard(new[] { E("a", before) }, new[] { E("a", after) }));

    [Fact]
    public void NoFingerprintOnBothSidesIsSame() => Assert.True(HandbookShardDiff.SameShard(new[] { E("a", null) }, new[] { E("a", null) }));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void InactiveChangeDiffers(bool before, bool after)
        => Assert.False(HandbookShardDiff.SameShard(new[] { E("a", inactive: before) }, new[] { E("a", inactive: after) }));

    [Fact]
    public void InactiveOnBothSidesIsSame()
        => Assert.True(HandbookShardDiff.SameShard(new[] { E("a", inactive: true) }, new[] { E("a", inactive: true) }));

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void IsHiddenOnlyOnActiveEntries(bool hidden, bool inactive, bool expected)
        => Assert.Equal(expected, HandbookShardDiff.IsHidden(E("a", inactive: inactive, hidden: hidden)));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void HiddenChangeOfActiveEntryDiffers(bool before, bool after)
        => Assert.False(HandbookShardDiff.SameShard(new[] { E("a", hidden: before) }, new[] { E("a", hidden: after) }));

    [Fact]
    public void HiddenOnBothSidesIsSame()
        => Assert.True(HandbookShardDiff.SameShard(new[] { E("a", hidden: true), E("b") }, new[] { E("b"), E("a", hidden: true) }));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void InactiveEntriesDifferingOnlyByHiddenAreSame(bool before, bool after)
        => Assert.True(HandbookShardDiff.SameShard(new[] { E("a", inactive: true, hidden: before) },
            new[] { E("a", inactive: true, hidden: after) }));

    [Fact]
    public void HiddenEntriesWrittenAndReadBackAreSame()
    {
        HandbookShardEntry[] after = { E("a", hidden: true), E("b"), E("c", inactive: true, hidden: true) };
        using var ms = new MemoryStream();
        HandbookShardFormat.Write(ms, 1UL, "mymod", after);
        ms.Position = 0;
        HandbookShardReadResult read = HandbookShardFormat.Read(ms, 1UL, "mymod");
        Assert.True(read.Success, read.Error);
        Assert.True(HandbookShardDiff.SameShard(read.Shard!.Entries, after));
    }

    [Fact]
    public void ContentChangeDiffers()
        => Assert.False(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("a", entry: Full("a") with { Title = "changed" }) }));

    [Fact]
    public void LastSeenRefreshIsOneDay() => Assert.Equal(TimeSpan.FromDays(1), HandbookReusePlanner.LastSeenRefresh);

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(-1L)]
    [InlineData(TimeSpan.TicksPerHour * 23)]
    [InlineData(TimeSpan.TicksPerDay - 1)]
    [InlineData(-(TimeSpan.TicksPerDay - 1))]
    public void LastSeenDriftBelowTheRefreshIsSame(long ticks)
        => Assert.True(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("a", lastSeen: Seen.AddTicks(ticks)) }));

    [Theory]
    [InlineData(TimeSpan.TicksPerDay)]
    [InlineData(-TimeSpan.TicksPerDay)]
    [InlineData(TimeSpan.TicksPerDay + 1)]
    [InlineData(TimeSpan.TicksPerDay * 30)]
    public void LastSeenDriftOfTheRefreshOrMoreDiffers(long ticks)
        => Assert.False(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("a", lastSeen: Seen.AddTicks(ticks)) }));

    [Fact]
    public void LastSeenComparesInUtc()
    {
        DateTime local = Seen.ToLocalTime();
        Assert.True(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("a", lastSeen: local) }));
        DateTime unspecified = DateTime.SpecifyKind(Seen, DateTimeKind.Unspecified);
        Assert.True(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("a", lastSeen: unspecified) }));
    }

    [Fact]
    public void DuplicateCodeInBeforeDiffers()
    {
        Assert.False(HandbookShardDiff.SameShard(new[] { E("a"), E("a") }, new[] { E("a") }));
        Assert.False(HandbookShardDiff.SameShard(new[] { E("a"), E("b"), E("a") }, new[] { E("a"), E("b") }));
    }

    [Fact]
    public void DuplicateCodeInAfterDiffers()
    {
        Assert.False(HandbookShardDiff.SameShard(new[] { E("a") }, new[] { E("a"), E("a") }));
        Assert.False(HandbookShardDiff.SameShard(new[] { E("a"), E("b") }, new[] { E("a"), E("b"), E("a") }));
    }

    [Fact]
    public void NullEntriesAreSkipped()
    {
        HandbookShardEntry noEntry = new(null!, 1UL, false, Seen);
        HandbookShardEntry noCode = E("", entry: Full("") with { Key = "" });
        Assert.True(HandbookShardDiff.SameShard(
            new[] { null!, E("a"), noEntry, noCode, E("b") },
            new[] { E("b"), null!, noEntry, noCode, E("a"), null! }));
        Assert.True(HandbookShardDiff.SameShard(new[] { null!, noEntry, noCode }, Array.Empty<HandbookShardEntry>()));
        Assert.True(HandbookShardDiff.SameShard(new[] { E("a"), null! }, new[] { E("a") }));
    }

    [Fact]
    public void SkippedEntriesDoNotCountAsDuplicates()
    {
        HandbookShardEntry noCode = E("", entry: Full("") with { Key = "" });
        Assert.True(HandbookShardDiff.SameShard(new[] { noCode, noCode, E("a") }, new[] { E("a"), noCode, noCode }));
    }

    [Fact]
    public void SameShardRejectsNullAfter() => Assert.Throws<ArgumentNullException>(() => HandbookShardDiff.SameShard(null, null!));

    [Fact]
    public void LargeShardsCompare()
    {
        HandbookShardEntry[] before = Enumerable.Range(0, 2000).Select(i => E("p" + i, (ulong)i)).ToArray();
        HandbookShardEntry[] after = before.Reverse().ToArray();
        Assert.True(HandbookShardDiff.SameShard(before, after));
        after[1000] = after[1000] with { Fingerprint = 123456789UL };
        Assert.False(HandbookShardDiff.SameShard(before, after));
    }
}
