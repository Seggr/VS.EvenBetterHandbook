using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookContextKey"/> (every field changes the hash, patch owner normalization, null strings as "", directory names,
/// equality) and <see cref="HandbookContextRetention.SelectEvictions"/>.
/// </summary>
public sealed class HandbookContextKeyTests
{
    private static readonly string[] BaseOwners = { "b.mod", "a.mod" };

    private static HandbookContextKey Key(int formatVersion = HandbookShardFormat.FormatVersion, string modBuild = "mvid-1",
        string gameVersion = "1.22.7", string language = "en", double hoursPerDay = 24, int daysPerMonth = 9,
        ulong worldConfigHash = 0x1234, ulong hotkeysHash = 0x5678, bool extendedDebugInfo = false, string[]? patchOwners = null)
        => new()
        {
            FormatVersion = formatVersion,
            ModBuild = modBuild,
            GameVersion = gameVersion,
            Language = language,
            HoursPerDay = hoursPerDay,
            DaysPerMonth = daysPerMonth,
            WorldConfigHash = worldConfigHash,
            HotkeysHash = hotkeysHash,
            ExtendedDebugInfo = extendedDebugInfo,
            PatchOwners = patchOwners ?? BaseOwners,
        };

    private static readonly HandbookContextKey Base = Key();

    public static IEnumerable<object[]> FieldChanges()
    {
        yield return new object[] { "FormatVersion", Key(formatVersion: HandbookShardFormat.FormatVersion + 1) };
        yield return new object[] { "ModBuild", Key(modBuild: "mvid-2") };
        yield return new object[] { "GameVersion", Key(gameVersion: "1.22.8") };
        yield return new object[] { "Language", Key(language: "de") };
        yield return new object[] { "HoursPerDay", Key(hoursPerDay: 24.5) };
        yield return new object[] { "DaysPerMonth", Key(daysPerMonth: 10) };
        yield return new object[] { "WorldConfigHash", Key(worldConfigHash: 0x1235) };
        yield return new object[] { "HotkeysHash", Key(hotkeysHash: 0x5679) };
        yield return new object[] { "ExtendedDebugInfo", Key(extendedDebugInfo: true) };
        yield return new object[] { "PatchOwners added", Key(patchOwners: new[] { "a.mod", "b.mod", "c.mod" }) };
        yield return new object[] { "PatchOwners removed", Key(patchOwners: new[] { "a.mod" }) };
        yield return new object[] { "PatchOwners case", Key(patchOwners: new[] { "A.mod", "b.mod" }) };
    }

    [Theory]
    [MemberData(nameof(FieldChanges))]
    public void EveryFieldChangesTheHashAndEquality(string field, HandbookContextKey changed)
    {
        Assert.False(string.IsNullOrEmpty(field));
        Assert.NotEqual(Base.Hash, changed.Hash);
        Assert.NotEqual(Base.DirectoryName, changed.DirectoryName);
        Assert.False(Base.Equals(changed));
        Assert.False(changed.Equals(Base));
    }

    [Fact]
    public void FormatVersionDefaultsToTheShardFormat()
        => Assert.Equal(HandbookShardFormat.FormatVersion, new HandbookContextKey().FormatVersion);

    [Fact]
    public void PatchOwnerOrderDuplicatesAndEmptiesDoNotMatter()
    {
        HandbookContextKey other = Key(patchOwners: new[] { "a.mod", "", "b.mod", null!, "a.mod", "b.mod" });
        Assert.Equal(new[] { "a.mod", "b.mod" }, other.PatchOwners);
        Assert.Equal(Base.Hash, other.Hash);
        Assert.Equal(Base, other);
        Assert.Equal(Base.GetHashCode(), other.GetHashCode());
    }

    [Fact]
    public void PatchOwnersAreSortedOrdinally()
    {
        var key = new HandbookContextKey { PatchOwners = new[] { "b", "B", "a", "A" } };
        Assert.Equal(new[] { "A", "B", "a", "b" }, key.PatchOwners);
    }

    [Fact]
    public void NullOrEmptyPatchOwnersAreNone()
    {
        var none = new HandbookContextKey();
        var nullOwners = new HandbookContextKey { PatchOwners = null! };
        var emptyOwners = new HandbookContextKey { PatchOwners = new[] { "", "" } };
        Assert.Empty(nullOwners.PatchOwners);
        Assert.Empty(emptyOwners.PatchOwners);
        Assert.Equal(none.Hash, nullOwners.Hash);
        Assert.Equal(none.Hash, emptyOwners.Hash);
        Assert.Equal(none, emptyOwners);
    }

    [Fact]
    public void NullStringsCountAsEmpty()
    {
        var nulls = new HandbookContextKey { ModBuild = null!, GameVersion = null!, Language = null! };
        var empties = new HandbookContextKey { ModBuild = "", GameVersion = "", Language = "" };
        Assert.Equal("", nulls.ModBuild);
        Assert.Equal("", nulls.GameVersion);
        Assert.Equal("", nulls.Language);
        Assert.Equal(empties.Hash, nulls.Hash);
        Assert.Equal(empties, nulls);
    }

    [Fact]
    public void StringFieldsDoNotBleedIntoEachOther()
    {
        var a = new HandbookContextKey { ModBuild = "x", GameVersion = "" };
        var b = new HandbookContextKey { ModBuild = "", GameVersion = "x" };
        var c = new HandbookContextKey { GameVersion = "", Language = "x" };
        Assert.NotEqual(a.Hash, b.Hash);
        Assert.NotEqual(b.Hash, c.Hash);
    }

    [Fact]
    public void HoursPerDayIsCanonical()
    {
        Assert.Equal(new HandbookContextKey { HoursPerDay = 0 }.Hash, new HandbookContextKey { HoursPerDay = -0d }.Hash);
        Assert.Equal(new HandbookContextKey { HoursPerDay = 0 }, new HandbookContextKey { HoursPerDay = -0d });
        Assert.Equal(new HandbookContextKey { HoursPerDay = double.NaN }, new HandbookContextKey { HoursPerDay = -double.NaN });
    }

    [Fact]
    public void EqualKeysHaveEqualHashesAndHashCodes()
    {
        HandbookContextKey copy = Key();
        Assert.NotSame(Base, copy);
        Assert.True(Base.Equals(copy));
        Assert.True(Base.Equals((object)copy));
        Assert.Equal(Base.Hash, copy.Hash);
        Assert.Equal(Base.GetHashCode(), copy.GetHashCode());
        Assert.Equal(Base.DirectoryName, copy.DirectoryName);
        Assert.True(Base.Equals(Base));
        Assert.False(Base.Equals(null));
        Assert.False(Base.Equals((object)"ctx"));
    }

    [Fact]
    public void HashIsStableForTheSameKey() => Assert.Equal(Base.Hash, Base.Hash);

    // Pinned: the context directory of an unchanged setup must be the same in every run and process (else every load is a full build).
    [Fact]
    public void DirectoryNameIsPinned() => Assert.Equal("ctx-5b9270e9aa45780a", Key(formatVersion: 1).DirectoryName);

    [Fact]
    public void HashHotkeysIsPinned()
        => Assert.Equal(0x81bc0022f2af172eUL, HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("handbook", "H"), ("chat", "T") }));

    [Fact]
    public void DirectoryNameIsThePrefixAndTheHexHash()
    {
        string name = Base.DirectoryName;
        Assert.Equal("ctx-", HandbookContextKey.DirectoryPrefix);
        Assert.StartsWith("ctx-", name, StringComparison.Ordinal);
        Assert.Equal(4 + 16, name.Length);
        Assert.Equal("ctx-" + HandbookFingerprint.ToHex(Base.Hash), name);
        Assert.True(HandbookContextKey.IsDirectoryName(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ctx-")]
    [InlineData("ctx-0123456789abcde")]
    [InlineData("ctx-0123456789abcdef0")]
    [InlineData("ctx-0123456789ABCDEF")]
    [InlineData("CTX-0123456789abcdef")]
    [InlineData("0123456789abcdef")]
    [InlineData("xctx-0123456789abcdef")]
    [InlineData("ctx_0123456789abcdef")]
    public void IsDirectoryNameRejectsOtherNames(string? name) => Assert.False(HandbookContextKey.IsDirectoryName(name));

    [Fact]
    public void IsDirectoryNameAcceptsAnyHex() => Assert.True(HandbookContextKey.IsDirectoryName("ctx-0123456789abcdef"));

    // ---- HashHotkeys ----

    [Fact]
    public void HashHotkeysIgnoresOrder()
        => Assert.Equal(
            HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("inventory", "E"), ("handbook", "H"), ("chat", "T") }),
            HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("chat", "T"), ("inventory", "E"), ("handbook", "H") }));

    [Fact]
    public void HashHotkeysSeesEveryBinding()
    {
        ulong a = HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("handbook", "H") });
        Assert.NotEqual(a, HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("handbook", "J") }));
        Assert.NotEqual(a, HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("handbook", "H"), ("chat", "T") }));
        Assert.NotEqual(a, HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("handbook", null) }));
        Assert.NotEqual(a, HandbookContextKey.HashHotkeys(Array.Empty<(string?, string?)>()));
    }

    [Fact]
    public void HashHotkeysNullCodeIsEmpty()
        => Assert.Equal(HandbookContextKey.HashHotkeys(new (string?, string?)[] { (null, "H") }),
            HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("", "H") }));

    [Fact]
    public void HashHotkeysNullComboDiffersFromEmpty()
        => Assert.NotEqual(HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("h", null) }),
            HandbookContextKey.HashHotkeys(new (string?, string?)[] { ("h", "") }));

    [Fact]
    public void HashHotkeysRejectsNull() => Assert.Throws<ArgumentNullException>(() => HandbookContextKey.HashHotkeys(null!));

    // ---- HandbookContextRetention ----

    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static (string, DateTime) C(string name, int days) => (name, T0.AddDays(days));

    [Fact]
    public void KeepsTheMostRecentByDefault()
    {
        List<string> evicted = HandbookContextRetention.SelectEvictions(new[] { C("a", 1), C("b", 5), C("c", 3), C("d", 4), C("e", 2) });
        Assert.Equal(new[] { "e", "a" }, evicted);
    }

    [Fact]
    public void DefaultKeepIsThree() => Assert.Equal(3, HandbookContextRetention.DefaultKeep);

    [Fact]
    public void TiesAreBrokenByOrdinalName()
    {
        List<string> evicted = HandbookContextRetention.SelectEvictions(new[] { C("b", 1), C("a", 1), C("B", 1), C("c", 1) }, keep: 2);
        // Kept: "B", "a" (ordinal: upper case first); evicted in order: "b", "c".
        Assert.Equal(new[] { "b", "c" }, evicted);
    }

    [Fact]
    public void CurrentIsNeverEvictedAndTakesAPlace()
    {
        var contexts = new[] { C("old", 0), C("a", 3), C("b", 2), C("c", 1) };
        Assert.Equal(new[] { "b", "c" }, HandbookContextRetention.SelectEvictions(contexts, current: "old", keep: 2));
        Assert.Equal(new[] { "a", "b", "c" }, HandbookContextRetention.SelectEvictions(contexts, current: "old", keep: 1));
        Assert.Equal(new[] { "a", "b", "c" }, HandbookContextRetention.SelectEvictions(contexts, current: "old", keep: 0));
    }

    [Fact]
    public void CurrentNotInTheListTakesNoPlace()
        => Assert.Equal(new[] { "c" },
            HandbookContextRetention.SelectEvictions(new[] { C("a", 3), C("b", 2), C("c", 1) }, current: "zzz", keep: 2));

    [Fact]
    public void CurrentIsOrdinal()
        => Assert.Equal(new[] { "A" },
            HandbookContextRetention.SelectEvictions(new[] { C("A", 0), C("b", 3) }, current: "a", keep: 1));

    [Fact]
    public void DuplicateNamesCountOnceAtTheirLatestUse()
    {
        List<string> evicted = HandbookContextRetention.SelectEvictions(new[] { C("a", 1), C("b", 2), C("a", 9), C("c", 3), C("a", 0) },
            keep: 2);
        Assert.Equal(new[] { "b" }, evicted);
    }

    [Fact]
    public void NegativeKeepEvictsEverythingButCurrent()
    {
        Assert.Equal(new[] { "a", "b" }, HandbookContextRetention.SelectEvictions(new[] { C("a", 1), C("b", 0) }, keep: -5));
        Assert.Equal(new[] { "b" }, HandbookContextRetention.SelectEvictions(new[] { C("a", 1), C("b", 0) }, current: "a", keep: -5));
    }

    [Fact]
    public void FewerThanKeepEvictsNothing()
        => Assert.Empty(HandbookContextRetention.SelectEvictions(new[] { C("a", 1), C("b", 0) }));

    [Fact]
    public void LocalAndUnspecifiedTimesAreComparedAsUtc()
    {
        DateTime later = T0.AddHours(5);
        var contexts = new[]
        {
            ("utc", T0),
            ("local", later.ToLocalTime()),
            ("unspecified", DateTime.SpecifyKind(T0.AddHours(2), DateTimeKind.Unspecified)),
        };
        Assert.Equal(new[] { "utc" }, HandbookContextRetention.SelectEvictions(contexts, keep: 2));
    }

    [Fact]
    public void SelectEvictionsRejectsNull()
        => Assert.Throws<ArgumentNullException>(() => HandbookContextRetention.SelectEvictions(null!));
}
