using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookShardFormat"/>: Write / Read round trip of every entry field (API contract 3 extras included), UTC last seen
/// times, every read status (damage never throws), <see cref="HandbookShardReadResult.ShouldDelete"/>, <see cref="HandbookShardFormat.FileName"/>,
/// the gzip trailer check (cut, flipped, appended data, shards larger than the kept tail), <see cref="HandbookShardFormat.ReadAnyOwner"/>
/// and the format 2 entry state byte (<see cref="HandbookShardFormat.EntryState"/>: bit 0 inactive, bit 1 hidden, hidden only kept on an
/// active entry, any other value damage).
/// </summary>
public sealed class HandbookShardFormatTests
{
    private const ulong Ctx = 0xC0FFEE0123456789UL;
    private const string Owner = "mymod";
    private static readonly DateTime Seen = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    private static readonly HandbookShardEntry[] Sample =
    {
        new(new HandbookEntry
        {
            Key = "item-mymod-ingot-iron", Title = "iron ingot", Body = "smelted from iron ore", Kind = HandbookKind.Stack,
            CategoryCode = "stack", Domain = "mymod", CreativeTabs = new[] { "general", "items" }, IsDuplicate = false, Order = 4_194_400,
            SearchWeight = 1.25f, Visible = true, IsItemPage = true, Components = "iron ore\ncharcoal",
            Keywords = "metal\nbar", ExcludedFromSearch = true, CustomCategories = "custom:m:metals\ncustom:m:other",
            ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:lore", "dragons"), ("custom:m:a", "first") }),
            Boost = -2.5f,
        }, 0xFFFFFFFFFFFFFFFFUL, false, Seen),
        new(new HandbookEntry
        {
            Key = "nocategory", Title = "plain", Body = "", Kind = HandbookKind.Other, CategoryCode = null, Domain = "",
            CreativeTabs = Array.Empty<string>(), IsDuplicate = true, Order = int.MinValue, SearchWeight = float.Epsilon, Visible = false,
            IsItemPage = false,
        }, null, true, DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)),
        new(new HandbookEntry
        {
            Key = "guide-unicode", Title = "épée ✓ 漢字", Body = "line1\nline2\r\n\0tab\t" + new string('b', 300), Kind = HandbookKind.Guide,
            CategoryCode = "", Domain = "mymod", CreativeTabs = new[] { "", "x" }, Order = int.MaxValue, SearchWeight = -0.125f,
            Keywords = "ключ", CustomCategories = "", Boost = 1e30f,
        }, 0UL, false, DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc)),
        new(new HandbookEntry { Key = "tut", Title = "t", Kind = HandbookKind.Tutorial, CategoryCode = "tutorial" }, 42UL, true, Seen),
    };

    private static byte[] Written(IEnumerable<HandbookShardEntry> entries, ulong context = Ctx, string owner = Owner)
    {
        using var ms = new MemoryStream();
        HandbookShardFormat.Write(ms, context, owner, entries);
        return ms.ToArray();
    }

    private static HandbookShardReadResult Read(byte[] bytes, ulong context = Ctx, string owner = Owner)
        => HandbookShardFormat.Read(new MemoryStream(bytes), context, owner);

    private static void AssertSameEntry(HandbookShardEntry expected, HandbookShardEntry actual)
    {
        HandbookEntry e = expected.Entry;
        HandbookEntry a = actual.Entry;
        Assert.Equal(e.Key, a.Key);
        Assert.Equal(e.Title, a.Title);
        Assert.Equal(e.Body, a.Body);
        Assert.Equal(e.Kind, a.Kind);
        Assert.Equal(e.CategoryCode, a.CategoryCode);
        Assert.Equal(e.Domain, a.Domain);
        Assert.Equal(e.CreativeTabs, a.CreativeTabs);
        Assert.Equal(e.IsDuplicate, a.IsDuplicate);
        Assert.Equal(e.Order, a.Order);
        Assert.Equal(BitConverter.SingleToInt32Bits(e.SearchWeight), BitConverter.SingleToInt32Bits(a.SearchWeight));
        Assert.Equal(e.Visible, a.Visible);
        Assert.Equal(e.IsItemPage, a.IsItemPage);
        Assert.Equal(e.Components, a.Components);
        Assert.Equal(e.Keywords, a.Keywords);
        Assert.Equal(e.ExcludedFromSearch, a.ExcludedFromSearch);
        Assert.Equal(e.CustomCategories, a.CustomCategories);
        Assert.Equal(e.ScopeTexts, a.ScopeTexts);
        Assert.Equal(e.ScopeTexts.Items, a.ScopeTexts.Items);
        Assert.Equal(BitConverter.SingleToInt32Bits(e.Boost), BitConverter.SingleToInt32Bits(a.Boost));
        Assert.Equal(expected.Fingerprint, actual.Fingerprint);
        Assert.Equal(expected.Inactive, actual.Inactive);
        Assert.Equal(HandbookShardDiff.IsHidden(expected), actual.Hidden);
        Assert.Equal(HandbookShardFormat.ToUtc(expected.LastSeenUtc), actual.LastSeenUtc);
        Assert.Equal(DateTimeKind.Utc, actual.LastSeenUtc.Kind);
        Assert.Equal(expected.PageCode, actual.PageCode);
    }

    // ---- Round trip ----

    [Fact]
    public void RoundTripKeepsEveryField()
    {
        HandbookShardReadResult result = Read(Written(Sample));
        Assert.Equal(HandbookShardReadStatus.Ok, result.Status);
        Assert.True(result.Success);
        Assert.False(result.ShouldDelete);
        Assert.Null(result.Error);
        Assert.NotNull(result.Shard);
        Assert.Equal(Owner, result.Shard!.Owner);
        Assert.Equal(Sample.Length, result.Shard.Entries.Count);
        for (int i = 0; i < Sample.Length; i++)
        {
            AssertSameEntry(Sample[i], result.Shard.Entries[i]);
        }
        Assert.Null(result.Shard.Entries[1].Entry.CategoryCode);
        Assert.Null(result.Shard.Entries[1].Fingerprint);
        Assert.Equal("", result.Shard.Entries[2].Entry.CategoryCode);
    }

    [Fact]
    public void RoundTripOfNoEntries()
    {
        HandbookShardReadResult result = Read(Written(Array.Empty<HandbookShardEntry>()));
        Assert.True(result.Success);
        Assert.Empty(result.Shard!.Entries);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    public void RoundTripOfExtremeContextHashes(ulong context)
        => Assert.True(Read(Written(Sample, context), context).Success);

    [Fact]
    public void LocalLastSeenIsConvertedToUtc()
    {
        DateTime local = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc).ToLocalTime();
        var entry = Sample[3] with { LastSeenUtc = local };
        HandbookShardEntry read = Read(Written(new[] { entry })).Shard!.Entries[0];
        Assert.Equal(DateTimeKind.Utc, read.LastSeenUtc.Kind);
        Assert.Equal(new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc), read.LastSeenUtc);
    }

    [Fact]
    public void UnspecifiedLastSeenIsTakenAsUtc()
    {
        var entry = Sample[3] with { LastSeenUtc = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Unspecified) };
        HandbookShardEntry read = Read(Written(new[] { entry })).Shard!.Entries[0];
        Assert.Equal(DateTimeKind.Utc, read.LastSeenUtc.Kind);
        Assert.Equal(new DateTime(2026, 7, 1, 12, 0, 0).Ticks, read.LastSeenUtc.Ticks);
    }

    [Fact]
    public void NullCreativeTabsAreDropped()
    {
        var entry = Sample[3] with { Entry = Sample[3].Entry with { CreativeTabs = new[] { "a", null!, "b" } } };
        Assert.Equal(new[] { "a", "b" }, Read(Written(new[] { entry })).Shard!.Entries[0].Entry.CreativeTabs);
    }

    [Fact]
    public void WriteSkipsNullAndKeylessEntries()
    {
        var entries = new HandbookShardEntry[]
        {
            null!,
            Sample[0],
            new(new HandbookEntry { Key = "", Title = "keyless" }, 1UL, false, Seen),
            new(null!, 1UL, false, Seen),
            Sample[3],
        };
        HandbookShardReadResult result = Read(Written(entries));
        Assert.True(result.Success);
        Assert.Equal(new[] { Sample[0].PageCode, Sample[3].PageCode }, new[] { result.Shard!.Entries[0].PageCode, result.Shard.Entries[1].PageCode });
        Assert.Equal(2, result.Shard.Entries.Count);
    }

    [Fact]
    public void WriteLeavesTheStreamOpenAndReadWorksFromThePosition()
    {
        using var ms = new MemoryStream();
        ms.Write("prefix"u8);
        HandbookShardFormat.Write(ms, Ctx, Owner, Sample);
        Assert.True(ms.CanWrite);
        Assert.Equal(ms.Length, ms.Position);
        ms.WriteByte(1);
        ms.Position = 6;
        HandbookShardReadResult result = HandbookShardFormat.Read(ms, Ctx, Owner);
        Assert.True(result.Success);
        Assert.True(ms.CanRead);
        Assert.Equal(Sample.Length, result.Shard!.Entries.Count);
    }

    [Fact]
    public void HeaderIsMagicVersionAndContext()
    {
        byte[] bytes = Written(Sample);
        Assert.Equal("EBHS"u8.ToArray(), bytes[..4]);
        Assert.Equal(HandbookShardFormat.FormatVersion, BitConverter.ToInt32(bytes, 4));
        Assert.Equal(Ctx, BitConverter.ToUInt64(bytes, 8));
        Assert.Equal(16, HandbookShardFormat.HeaderSize);
    }

    // ---- Statuses ----

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { (byte)'E', (byte)'B' })]
    [InlineData(new byte[] { (byte)'E', (byte)'B', (byte)'H', (byte)'C', 1, 0, 0, 0 })]
    [InlineData(new byte[] { (byte)'X', (byte)'X', (byte)'X', (byte)'X', 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    public void BadMagicIsNotAShard(byte[] bytes)
    {
        HandbookShardReadResult result = Read(bytes);
        Assert.Equal(HandbookShardReadStatus.NotAShard, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void OtherVersionIsWrongVersion()
    {
        byte[] bytes = Written(Sample);
        BitConverter.GetBytes(HandbookShardFormat.FormatVersion + 1).CopyTo(bytes, 4);
        HandbookShardReadResult result = Read(bytes);
        Assert.Equal(HandbookShardReadStatus.WrongVersion, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void OtherContextIsWrongContext()
    {
        HandbookShardReadResult result = Read(Written(Sample), Ctx + 1);
        Assert.Equal(HandbookShardReadStatus.WrongContext, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("MyMod")]
    [InlineData("")]
    public void OtherOwnerIsWrongOwner(string expected)
    {
        HandbookShardReadResult result = Read(Written(Sample), owner: expected);
        Assert.Equal(HandbookShardReadStatus.WrongOwner, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    public void TruncatedHeaderIsCorrupt(int length)
    {
        HandbookShardReadResult result = Read(Written(Sample)[..length]);
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void HeaderOnlyIsCorrupt()
    {
        HandbookShardReadResult result = Read(Written(Sample)[..HandbookShardFormat.HeaderSize]);
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void TruncatedBodyIsCorrupt()
    {
        byte[] bytes = Written(Sample);
        int body = bytes.Length - HandbookShardFormat.HeaderSize;
        foreach (int keep in new[] { 1, 2, 10, body / 4, body / 2, body * 3 / 4 })
        {
            HandbookShardReadResult result = Read(bytes[..(HandbookShardFormat.HeaderSize + keep)]);
            Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
            AssertFailed(result, shouldDelete: true);
        }
    }

    [Fact]
    public void GarbageAfterTheHeaderIsCorrupt()
    {
        byte[] bytes = Written(Sample)[..HandbookShardFormat.HeaderSize];
        var garbage = new byte[200];
        new Random(7).NextBytes(garbage);
        garbage[0] = 0x00; // not the gzip magic
        HandbookShardReadResult result = Read([.. bytes, .. garbage]);
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void BadEndMarkerIsCorrupt()
    {
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write(Owner);
            w.Write(0);
            w.Write(0x12345678);
        }));
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void CraftedValidPayloadReads()
    {
        // Guards the crafting helpers: the same layout with valid values is read.
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write(Owner);
            w.Write(1);
            RawEntry(w);
            w.Write(EndMarker);
        }));
        Assert.True(result.Success, result.Error);
        Assert.Equal("k", result.Shard!.Entries[0].PageCode);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(HandbookShardFormat.MaxEntries + 1)]
    [InlineData(int.MinValue)]
    public void InvalidEntryCountIsCorrupt(int count)
    {
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write(Owner);
            w.Write(count);
            w.Write(EndMarker);
        }));
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void MoreEntriesCountedThanWrittenIsCorrupt()
    {
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write(Owner);
            w.Write(2);
            RawEntry(w);
            w.Write(EndMarker);
        }));
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
    }

    [Fact]
    public void FewerEntriesCountedThanWrittenIsCorrupt()
    {
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write(Owner);
            w.Write(1);
            RawEntry(w);
            RawEntry(w, key: "k2");
            w.Write(EndMarker);
        }));
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
    }

    public static IEnumerable<object[]> DamagedEntries()
    {
        yield return new object[] { "negative tab count", (Action<BinaryWriter>)(w => RawEntry(w, tabCount: -1)) };
        yield return new object[] { "huge tab count", (Action<BinaryWriter>)(w => RawEntry(w, tabCount: HandbookShardFormat.MaxListCount + 1)) };
        yield return new object[] { "negative scope count", (Action<BinaryWriter>)(w => RawEntry(w, scopeCount: -1)) };
        yield return new object[] { "huge scope count", (Action<BinaryWriter>)(w => RawEntry(w, scopeCount: HandbookShardFormat.MaxListCount + 1)) };
        yield return new object[] { "empty key", (Action<BinaryWriter>)(w => RawEntry(w, key: "")) };
        yield return new object[] { "bad kind", (Action<BinaryWriter>)(w => RawEntry(w, kind: 99)) };
        yield return new object[] { "negative kind", (Action<BinaryWriter>)(w => RawEntry(w, kind: -1)) };
        yield return new object[] { "negative ticks", (Action<BinaryWriter>)(w => RawEntry(w, ticks: -1)) };
        yield return new object[] { "ticks past max", (Action<BinaryWriter>)(w => RawEntry(w, ticks: DateTime.MaxValue.Ticks + 1)) };
        yield return new object[] { "unsorted scopes", (Action<BinaryWriter>)(w => RawEntry(w, scopes: new[] { ("b", "x"), ("a", "y") })) };
        yield return new object[] { "duplicate scopes", (Action<BinaryWriter>)(w => RawEntry(w, scopes: new[] { ("a", "x"), ("a", "y") })) };
        yield return new object[] { "blank scope code", (Action<BinaryWriter>)(w => RawEntry(w, scopes: new[] { (" ", "x") })) };
        yield return new object[] { "empty scope text", (Action<BinaryWriter>)(w => RawEntry(w, scopes: new[] { ("a", "") })) };
    }

    [Theory]
    [MemberData(nameof(DamagedEntries))]
    public void DamagedEntryIsCorrupt(string damage, Action<BinaryWriter> entry)
    {
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write(Owner);
            w.Write(1);
            entry(w);
            w.Write(EndMarker);
        }));
        Assert.True(result.Status == HandbookShardReadStatus.Corrupt, damage + ": " + result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    // ---- Entry state (format 2) ----

    [Fact]
    public void FormatVersionIsTwo() => Assert.Equal(2, HandbookShardFormat.FormatVersion);

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, true, 1)]
    public void EntryStateIsInactiveBitThenHiddenBitOnlyWhenActive(bool inactive, bool hidden, byte expected)
        => Assert.Equal(expected, HandbookShardFormat.EntryState(inactive, hidden));

    [Fact]
    public void MaxEntryStateIsTheLargestEntryState()
    {
        Assert.Equal(3, HandbookShardFormat.MaxEntryState);
        byte max = 0;
        foreach (bool inactive in new[] { false, true })
        {
            foreach (bool hidden in new[] { false, true })
            {
                max = Math.Max(max, HandbookShardFormat.EntryState(inactive, hidden));
            }
        }
        Assert.True(max <= HandbookShardFormat.MaxEntryState);
    }

    [Fact]
    public void HiddenIsFalseByDefault()
        => Assert.False(new HandbookShardEntry(new HandbookEntry { Key = "k", Title = "t" }, 1UL, false, Seen).Hidden);

    [Fact]
    public void HiddenRoundTrips()
    {
        HandbookShardEntry hidden = Sample[0] with { Hidden = true };
        HandbookShardEntry shown = Sample[1] with { Hidden = false };
        HandbookShardReadResult result = Read(Written(new[] { hidden, shown }));
        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.Shard!.Entries.Count);
        AssertSameEntry(hidden, result.Shard.Entries[0]);
        Assert.True(result.Shard.Entries[0].Hidden);
        Assert.False(result.Shard.Entries[0].Inactive);
        AssertSameEntry(shown, result.Shard.Entries[1]);
        Assert.False(result.Shard.Entries[1].Hidden);
    }

    [Fact]
    public void InactiveHiddenEntryIsWrittenAsInactiveAndReadsNotHidden()
    {
        HandbookShardEntry entry = Sample[3] with { Inactive = true, Hidden = true };
        HandbookShardReadResult result = Read(Written(new[] { entry }));
        Assert.True(result.Success, result.Error);
        HandbookShardEntry read = Assert.Single(result.Shard!.Entries);
        Assert.True(read.Inactive);
        Assert.False(read.Hidden);
        // Same bytes as the plain inactive entry.
        Assert.Equal(Gunzip(Written(new[] { Sample[3] with { Inactive = true, Hidden = false } })), Gunzip(Written(new[] { entry })));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, true)]
    [InlineData(3, true, false)]
    public void ValidStateBytesRead(byte state, bool inactive, bool hidden)
    {
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write(Owner);
            w.Write(1);
            RawEntry(w, state: state);
            w.Write(EndMarker);
        }));
        Assert.True(result.Success, result.Error);
        HandbookShardEntry read = Assert.Single(result.Shard!.Entries);
        Assert.Equal(inactive, read.Inactive);
        Assert.Equal(hidden, read.Hidden);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(0x10)]
    [InlineData(0x80)]
    [InlineData(0xFE)]
    [InlineData(0xFF)]
    public void OtherStateBytesAreCorrupt(byte state)
    {
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write(Owner);
            w.Write(1);
            RawEntry(w, state: state);
            w.Write(EndMarker);
        }));
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
        AssertFailed(result, shouldDelete: true);
        Assert.Equal("bad entry state", result.Error);
    }

    [Fact]
    public void EveryStateByteAboveMaxIsCorrupt()
    {
        for (int state = HandbookShardFormat.MaxEntryState + 1; state <= byte.MaxValue; state++)
        {
            byte b = (byte)state;
            HandbookShardReadResult result = Read(Craft(w =>
            {
                w.Write(Owner);
                w.Write(1);
                RawEntry(w, state: b);
                w.Write(EndMarker);
            }));
            Assert.True(result.Status == HandbookShardReadStatus.Corrupt, "state " + state + ": " + result.Status);
        }
    }

    [Fact]
    public void InvalidUtf8IsCorrupt()
    {
        HandbookShardReadResult result = Read(Craft(w =>
        {
            w.Write((byte)2);
            w.Write((byte)0xC3);
            w.Write((byte)0x28); // invalid UTF-8 sequence for the owner
            w.Write(0);
            w.Write(EndMarker);
        }));
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void FlippedBytesNeverThrow()
    {
        byte[] good = Written(Sample);
        var random = new Random(1234);
        for (int i = 0; i < 300; i++)
        {
            byte[] bytes = (byte[])good.Clone();
            int at = HandbookShardFormat.HeaderSize + random.Next(bytes.Length - HandbookShardFormat.HeaderSize);
            bytes[at] ^= (byte)(1 + random.Next(255));
            HandbookShardReadResult result = Read(bytes); // must not throw
            Assert.NotEqual(HandbookShardReadStatus.IoError, result.Status);
            Assert.Equal(result.Status != HandbookShardReadStatus.Ok, result.ShouldDelete);
        }
    }

    [Fact]
    public void ThrowingStreamIsIoErrorAndKept()
    {
        HandbookShardReadResult atStart = HandbookShardFormat.Read(new ThrowingStream(Array.Empty<byte>(), () => new IOException("disk")), Ctx, Owner);
        Assert.Equal(HandbookShardReadStatus.IoError, atStart.Status);
        AssertFailed(atStart, shouldDelete: false);

        byte[] bytes = Written(Sample);
        HandbookShardReadResult inBody = HandbookShardFormat.Read(
            new ThrowingStream(bytes[..(HandbookShardFormat.HeaderSize + 4)], () => new IOException("sharing violation")), Ctx, Owner);
        Assert.Equal(HandbookShardReadStatus.IoError, inBody.Status);
        AssertFailed(inBody, shouldDelete: false);
    }

    [Fact]
    public void AccessDeniedIsIoError()
    {
        HandbookShardReadResult result = HandbookShardFormat.Read(
            new ThrowingStream(Array.Empty<byte>(), () => new UnauthorizedAccessException()), Ctx, Owner);
        Assert.Equal(HandbookShardReadStatus.IoError, result.Status);
        Assert.False(result.ShouldDelete);
    }

    [Fact]
    public void DisposedStreamIsIoError()
    {
        var ms = new MemoryStream(Written(Sample));
        ms.Dispose();
        HandbookShardReadResult result = HandbookShardFormat.Read(ms, Ctx, Owner);
        Assert.Equal(HandbookShardReadStatus.IoError, result.Status);
        Assert.False(result.ShouldDelete);
    }

    [Fact]
    public void StreamEndOfStreamExceptionIsCorrupt()
    {
        HandbookShardReadResult result = HandbookShardFormat.Read(
            new ThrowingStream(Array.Empty<byte>(), () => new EndOfStreamException()), Ctx, Owner);
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
        Assert.True(result.ShouldDelete);
    }

    [Fact]
    public void ReadRejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookShardFormat.Read(null!, Ctx, Owner));
        Assert.Throws<ArgumentNullException>(() => HandbookShardFormat.Read(new MemoryStream(), Ctx, null!));
    }

    [Fact]
    public void WriteRejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookShardFormat.Write(null!, Ctx, Owner, Sample));
        Assert.Throws<ArgumentNullException>(() => HandbookShardFormat.Write(new MemoryStream(), Ctx, null!, Sample));
        Assert.Throws<ArgumentNullException>(() => HandbookShardFormat.Write(new MemoryStream(), Ctx, Owner, null!));
    }

    [Fact]
    public void ShouldDeleteForEveryFailureButIoError()
    {
        foreach (HandbookShardReadStatus status in Enum.GetValues<HandbookShardReadStatus>())
        {
            var result = new HandbookShardReadResult(status, null, "x");
            Assert.Equal(status is not (HandbookShardReadStatus.Ok or HandbookShardReadStatus.IoError), result.ShouldDelete);
            Assert.False(result.Success);
        }
    }

    // ---- File names ----

    [Theory]
    [InlineData("game")]
    [InlineData("mymod")]
    [InlineData("my-mod_2.x")]
    [InlineData("0mod")]
    [InlineData("a")]
    [InlineData("con1")]
    [InlineData("comx")]
    [InlineData("a.b")]
    public void PlainOwnersKeepTheirName(string owner) => Assert.Equal(owner + ".ebhshard", HandbookShardFormat.FileName(owner));

    [Fact]
    public void SixtyFourCharactersStayPlain()
    {
        string owner = new('a', HandbookShardFormat.MaxPlainOwnerLength);
        Assert.Equal(64, owner.Length);
        Assert.Equal(owner + HandbookShardFormat.Extension, HandbookShardFormat.FileName(owner));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Game")]
    [InlineData("_mod")]
    [InlineData(".mod")]
    [InlineData("-mod")]
    [InlineData("mod.")]
    [InlineData("my mod")]
    [InlineData("my/mod")]
    [InlineData("my\\mod")]
    [InlineData("my:mod")]
    [InlineData("épée")]
    [InlineData("con")]
    [InlineData("CON")]
    [InlineData("prn")]
    [InlineData("aux")]
    [InlineData("nul")]
    [InlineData("com0")]
    [InlineData("com9")]
    [InlineData("lpt1")]
    [InlineData("LPT9")]
    public void OtherOwnersAreHashed(string owner)
    {
        string name = HandbookShardFormat.FileName(owner);
        Assert.Equal("_" + HandbookFingerprint.ToHex(HandbookFingerprint.Of(owner)) + ".ebhshard", name);
    }

    [Fact]
    public void SixtyFiveCharactersAreHashed()
    {
        string owner = new('a', HandbookShardFormat.MaxPlainOwnerLength + 1);
        Assert.StartsWith("_", HandbookShardFormat.FileName(owner), StringComparison.Ordinal);
    }

    [Fact]
    public void FileNamesNeverCollide()
    {
        string hashedLookalike = "_" + HandbookFingerprint.ToHex(HandbookFingerprint.Of("Game"));
        string[] owners =
        {
            "game", "Game", "GAME", "con", "con1", "a", "_a", "a.", "a.b", "", " ", hashedLookalike, new('a', 64), new('a', 65),
            HandbookFingerprint.ToHex(HandbookFingerprint.Of("Game")),
        };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string owner in owners)
        {
            Assert.True(names.Add(HandbookShardFormat.FileName(owner)), owner);
        }
    }

    [Fact]
    public void FileNameRejectsNull() => Assert.Throws<ArgumentNullException>(() => HandbookShardFormat.FileName(null!));

    [Fact]
    public void ExtensionIsEbhShard() => Assert.Equal(".ebhshard", HandbookShardFormat.Extension);

    // ---- Gzip trailer ----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void CutInsideTheTrailerIsCorrupt(int cut)
    {
        byte[] bytes = Written(Sample);
        HandbookShardReadResult result = Read(bytes[..^cut]);
        Assert.True(result.Status == HandbookShardReadStatus.Corrupt, "cut " + cut + ": " + result.Status + " " + result.Error);
        AssertFailed(result, shouldDelete: true);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void CutBeforeTheTrailerIsCorrupt(int cut)
    {
        byte[] bytes = Written(Sample);
        Assert.True(bytes.Length - cut > HandbookShardFormat.HeaderSize);
        HandbookShardReadResult result = Read(bytes[..^cut]);
        Assert.True(result.Status == HandbookShardReadStatus.Corrupt, "cut " + cut + ": " + result.Status + " " + result.Error);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void EveryCutOfAnEmptyShardIsCorrupt()
    {
        byte[] bytes = Written(Array.Empty<HandbookShardEntry>());
        for (int cut = 1; cut < bytes.Length - HandbookShardFormat.HeaderSize; cut++)
        {
            HandbookShardReadResult result = Read(bytes[..^cut]);
            Assert.True(result.Status == HandbookShardReadStatus.Corrupt, "cut " + cut + ": " + result.Status + " " + result.Error);
        }
    }

    [Theory]
    [InlineData((byte)0x00)]
    [InlineData((byte)0x01)]
    [InlineData((byte)0x42)]
    [InlineData((byte)0xFF)]
    public void OneRawByteAfterTheGzipStreamIsIgnored(byte extra)
    {
        HandbookShardReadResult result = Read([.. Written(Sample), extra]);
        Assert.True(result.Success, result.Status + " " + result.Error);
        Assert.Equal(Sample.Length, result.Shard!.Entries.Count);
    }

    [Fact]
    public void RawBytesAfterTheGzipStreamAreIgnored()
    {
        HandbookShardReadResult result = Read([.. Written(Sample), .. "not gzip data at all"u8]);
        Assert.True(result.Success, result.Status + " " + result.Error);
    }

    [Fact]
    public void SecondGzipMemberIsCorrupt()
    {
        HandbookShardReadResult result = Read([.. Written(Sample), .. Gzip("more data"u8.ToArray())]);
        Assert.True(result.Status == HandbookShardReadStatus.Corrupt, result.Status + " " + result.Error);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void SecondShardAppendedIsCorrupt()
    {
        byte[] shard = Written(Sample);
        HandbookShardReadResult result = Read([.. shard, .. shard[HandbookShardFormat.HeaderSize..]]);
        Assert.True(result.Status == HandbookShardReadStatus.Corrupt, result.Status + " " + result.Error);
    }

    [Fact]
    public void LargeShardReads()
    {
        HandbookShardEntry[] entries = LargeEntries();
        byte[] bytes = Written(entries);
        Assert.True(bytes.Length - HandbookShardFormat.HeaderSize > 64 * 1024, "compressed size " + bytes.Length);
        HandbookShardReadResult result = Read(bytes);
        Assert.True(result.Success, result.Status + " " + result.Error);
        Assert.Equal(entries.Length, result.Shard!.Entries.Count);
        AssertSameEntry(entries[^1], result.Shard.Entries[^1]);
    }

    [Fact]
    public void LargeShardReadsFromASlowStream()
    {
        HandbookShardEntry[] entries = LargeEntries();
        HandbookShardReadResult result = HandbookShardFormat.Read(new TrickleStream(Written(entries), 997), Ctx, Owner);
        Assert.True(result.Success, result.Status + " " + result.Error);
        Assert.Equal(entries.Length, result.Shard!.Entries.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(100)]
    public void CutLargeShardIsCorrupt(int cut)
    {
        HandbookShardReadResult result = Read(Written(LargeEntries())[..^cut]);
        Assert.True(result.Status == HandbookShardReadStatus.Corrupt, "cut " + cut + ": " + result.Status + " " + result.Error);
    }

    [Fact]
    public void LargeShardWithRawByteAfterReads()
    {
        HandbookShardReadResult result = Read([.. Written(LargeEntries()), 0x00]);
        Assert.True(result.Success, result.Status + " " + result.Error);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void FlippedTrailerByteIsCorrupt(int fromEnd)
    {
        foreach (byte mask in new byte[] { 0x01, 0x80, 0xFF })
        {
            byte[] bytes = Written(Sample);
            bytes[^fromEnd] ^= mask;
            HandbookShardReadResult result = Read(bytes);
            Assert.True(result.Status == HandbookShardReadStatus.Corrupt,
                "byte -" + fromEnd + " ^ " + mask + ": " + result.Status + " " + result.Error);
            AssertFailed(result, shouldDelete: true);
        }
    }

    // ---- ReadAnyOwner ----

    [Theory]
    [InlineData("mymod")]
    [InlineData("game")]
    [InlineData("My Mod")]
    [InlineData("")]
    [InlineData("con")]
    public void ReadAnyOwnerReturnsTheStoredOwner(string owner)
    {
        byte[] bytes = Written(Sample, owner: owner);
        HandbookShardReadResult byName = HandbookShardFormat.ReadAnyOwner(new MemoryStream(bytes), Ctx, HandbookShardFormat.FileName(owner));
        Assert.True(byName.Success, byName.Status + " " + byName.Error);
        Assert.Equal(owner, byName.Shard!.Owner);
        Assert.Equal(Sample.Length, byName.Shard.Entries.Count);

        HandbookShardReadResult noName = HandbookShardFormat.ReadAnyOwner(new MemoryStream(bytes), Ctx);
        Assert.True(noName.Success, noName.Status + " " + noName.Error);
        Assert.Equal(owner, noName.Shard!.Owner);
    }

    [Fact]
    public void ReadAnyOwnerHashedName()
    {
        const string owner = "Some Mod/With:Odd Chars";
        string name = HandbookShardFormat.FileName(owner);
        Assert.StartsWith("_", name, StringComparison.Ordinal);
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(Written(Sample, owner: owner)), Ctx, name);
        Assert.True(result.Success, result.Status + " " + result.Error);
        Assert.Equal(owner, result.Shard!.Owner);
    }

    [Fact]
    public void ReadAnyOwnerNullNameIsOk()
    {
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(Written(Sample)), Ctx, null);
        Assert.True(result.Success, result.Status + " " + result.Error);
        Assert.Equal(Owner, result.Shard!.Owner);
    }

    [Theory]
    [InlineData("other.ebhshard")]
    [InlineData("MyMod.ebhshard")]
    [InlineData("mymod")]
    [InlineData("mymod.EBHSHARD")]
    [InlineData("mymod.ebhshard ")]
    [InlineData("")]
    [InlineData("_0123456789abcdef.ebhshard")]
    public void ReadAnyOwnerWrongFileNameIsWrongOwner(string fileName)
    {
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(Written(Sample)), Ctx, fileName);
        Assert.Equal(HandbookShardReadStatus.WrongOwner, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Fact]
    public void ReadAnyOwnerHashedOwnerUnderAnotherHashIsWrongOwner()
    {
        byte[] bytes = Written(Sample, owner: "Mod A");
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(bytes), Ctx, HandbookShardFormat.FileName("Mod B"));
        Assert.Equal(HandbookShardReadStatus.WrongOwner, result.Status);
    }

    [Fact]
    public void ReadAnyOwnerPlainOwnerUnderItsHashedNameIsWrongOwner()
    {
        string hashed = "_" + HandbookFingerprint.ToHex(HandbookFingerprint.Of(Owner)) + HandbookShardFormat.Extension;
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(Written(Sample)), Ctx, hashed);
        Assert.Equal(HandbookShardReadStatus.WrongOwner, result.Status);
    }

    [Theory]
    [InlineData(@"C:\cache\handbook\mymod.ebhshard")]
    [InlineData(@"cache\mymod.ebhshard")]
    [InlineData("cache/sub/mymod.ebhshard")]
    [InlineData("/abs/mymod.ebhshard")]
    public void ReadAnyOwnerIgnoresTheDirectoryPart(string path)
    {
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(Written(Sample)), Ctx, path);
        Assert.True(result.Success, result.Status + " " + result.Error);
        Assert.Equal(Owner, result.Shard!.Owner);
    }

    [Fact]
    public void ReadAnyOwnerDirectoryNamedLikeTheFileIsWrongOwner()
    {
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(Written(Sample)), Ctx, @"mymod.ebhshard\other.ebhshard");
        Assert.Equal(HandbookShardReadStatus.WrongOwner, result.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("mymod.ebhshard")]
    public void ReadAnyOwnerWrongContextIsWrongContext(string? fileName)
    {
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(Written(Sample)), Ctx + 1, fileName);
        Assert.Equal(HandbookShardReadStatus.WrongContext, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("mymod.ebhshard")]
    public void ReadAnyOwnerWrongVersionIsWrongVersion(string? fileName)
    {
        byte[] bytes = Written(Sample);
        BitConverter.GetBytes(HandbookShardFormat.FormatVersion + 1).CopyTo(bytes, 4);
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(bytes), Ctx, fileName);
        Assert.Equal(HandbookShardReadStatus.WrongVersion, result.Status);
        AssertFailed(result, shouldDelete: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("mymod.ebhshard")]
    public void ReadAnyOwnerBadMagicIsNotAShard(string? fileName)
    {
        byte[] bytes = Written(Sample);
        bytes[0] = (byte)'X';
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(bytes), Ctx, fileName);
        Assert.Equal(HandbookShardReadStatus.NotAShard, result.Status);
        AssertFailed(result, shouldDelete: true);
        Assert.Equal(HandbookShardReadStatus.NotAShard, HandbookShardFormat.ReadAnyOwner(new MemoryStream(), Ctx, fileName).Status);
    }

    [Fact]
    public void ReadAnyOwnerStatusesMatchRead()
    {
        byte[] good = Written(Sample);
        byte[] badVersion = (byte[])good.Clone();
        BitConverter.GetBytes(HandbookShardFormat.FormatVersion + 7).CopyTo(badVersion, 4);
        byte[] badMagic = (byte[])good.Clone();
        badMagic[3] = 0;
        foreach (byte[] bytes in new[] { good, badVersion, badMagic, good[..5], good[..^3], good[..^20], good[..HandbookShardFormat.HeaderSize] })
        {
            foreach (ulong context in new[] { Ctx, Ctx ^ 1 })
            {
                HandbookShardReadStatus read = HandbookShardFormat.Read(new MemoryStream(bytes), context, Owner).Status;
                HandbookShardReadStatus any = HandbookShardFormat.ReadAnyOwner(new MemoryStream(bytes), context).Status;
                Assert.Equal(read, any);
            }
        }
    }

    [Fact]
    public void ReadAnyOwnerRejectsNullInput()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookShardFormat.ReadAnyOwner(null!, Ctx));
        Assert.Throws<ArgumentNullException>(() => HandbookShardFormat.ReadAnyOwner(null!, Ctx, "mymod.ebhshard"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(9)]
    public void ReadAnyOwnerCutTrailerIsCorrupt(int cut)
    {
        byte[] bytes = Written(Sample)[..^cut];
        foreach (string? fileName in new[] { null, "mymod.ebhshard" })
        {
            HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new MemoryStream(bytes), Ctx, fileName);
            Assert.True(result.Status == HandbookShardReadStatus.Corrupt, "cut " + cut + ": " + result.Status + " " + result.Error);
            AssertFailed(result, shouldDelete: true);
        }
    }

    [Fact]
    public void ReadAnyOwnerSecondGzipMemberIsCorrupt()
    {
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(
            new MemoryStream([.. Written(Sample), .. Gzip("more"u8.ToArray())]), Ctx, "mymod.ebhshard");
        Assert.Equal(HandbookShardReadStatus.Corrupt, result.Status);
    }

    [Fact]
    public void ReadAnyOwnerThrowingStreamIsIoError()
    {
        HandbookShardReadResult result = HandbookShardFormat.ReadAnyOwner(new ThrowingStream(Array.Empty<byte>(), () => new IOException("disk")), Ctx);
        Assert.Equal(HandbookShardReadStatus.IoError, result.Status);
        Assert.False(result.ShouldDelete);
    }

    // ---- Helpers ----

    private const int EndMarker = 0x21444E45; // "END!"

    /// <summary>The decompressed payload of a shard written by <see cref="Written"/> (the header skipped).</summary>
    private static byte[] Gunzip(byte[] shard)
    {
        using var input = new MemoryStream(shard, HandbookShardFormat.HeaderSize, shard.Length - HandbookShardFormat.HeaderSize);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] Gzip(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(data);
        }
        return ms.ToArray();
    }

    /// <summary>Entries whose random bodies make a shard of well over 64 KiB compressed.</summary>
    private static HandbookShardEntry[] LargeEntries()
    {
        var random = new Random(4242);
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789 \néàü漢";
        var entries = new HandbookShardEntry[300];
        for (int i = 0; i < entries.Length; i++)
        {
            var body = new char[800];
            for (int c = 0; c < body.Length; c++)
            {
                body[c] = alphabet[random.Next(alphabet.Length)];
            }
            entries[i] = new HandbookShardEntry(new HandbookEntry
            {
                Key = "page-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Title = "title " + random.Next(),
                Body = new string(body),
                Kind = HandbookKind.Stack,
                CategoryCode = "stack",
                Order = i,
            }, (ulong)random.NextInt64(), i % 7 == 0, Seen.AddMinutes(i));
        }
        return entries;
    }

    /// <summary>A memory stream that returns at most <c>chunk</c> bytes per read.</summary>
    private sealed class TrickleStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, chunk));

        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, chunk)]);
    }

    private static void AssertFailed(HandbookShardReadResult result, bool shouldDelete)
    {
        Assert.False(result.Success);
        Assert.Null(result.Shard);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Equal(shouldDelete, result.ShouldDelete);
    }

    /// <summary>A valid header (context <see cref="Ctx"/>) and a hand-written gzip payload.</summary>
    private static byte[] Craft(Action<BinaryWriter> payload)
    {
        using var ms = new MemoryStream();
        ms.Write("EBHS"u8);
        ms.Write(BitConverter.GetBytes(HandbookShardFormat.FormatVersion));
        ms.Write(BitConverter.GetBytes(Ctx));
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var w = new BinaryWriter(gzip, new UTF8Encoding(false), leaveOpen: true))
        {
            payload(w);
        }
        return ms.ToArray();
    }

    /// <summary>One entry in the shard layout, valid unless a parameter says otherwise.</summary>
    private static void RawEntry(BinaryWriter w, string key = "k", int kind = (int)HandbookKind.Stack, int tabCount = 0,
        int scopeCount = -2, (string Code, string Text)[]? scopes = null, long ticks = 0, byte state = 0)
    {
        w.Write(key);
        w.Write("title");
        w.Write("body");
        w.Write(kind);
        w.Write(true);
        w.Write("stack");
        w.Write("game");
        w.Write(tabCount);
        for (int i = 0; i < Math.Max(0, Math.Min(tabCount, 2)); i++)
        {
            w.Write("tab");
        }
        w.Write(false); // duplicate
        w.Write(3); // order
        w.Write(1f); // search weight
        w.Write(true); // visible
        w.Write(true); // item page
        w.Write(""); // components
        w.Write(""); // keywords
        w.Write(false); // excluded
        w.Write(""); // custom categories
        scopes ??= Array.Empty<(string, string)>();
        w.Write(scopeCount == -2 ? scopes.Length : scopeCount);
        foreach ((string code, string text) in scopes)
        {
            w.Write(code);
            w.Write(text);
        }
        w.Write(0f); // boost
        w.Write(true);
        w.Write(7UL); // fingerprint
        w.Write(state); // state (format 2): bit 0 inactive, bit 1 hidden
        w.Write(ticks);
    }

    /// <summary>Serves <c>data</c>, then throws on the next read.</summary>
    private sealed class ThrowingStream : Stream
    {
        private readonly byte[] data;
        private readonly Func<Exception> error;
        private int position;

        public ThrowingStream(byte[] data, Func<Exception> error)
        {
            this.data = data;
            this.error = error;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (position >= data.Length)
            {
                throw error();
            }
            int n = Math.Min(count, data.Length - position);
            Array.Copy(data, position, buffer, offset, n);
            position += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
