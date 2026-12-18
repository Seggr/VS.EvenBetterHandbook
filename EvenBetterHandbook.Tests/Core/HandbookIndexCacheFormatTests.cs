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
/// <see cref="HandbookIndexCacheFormat"/> (round trip, every kind of damage throws <see cref="InvalidDataException"/>) and
/// <see cref="HandbookIndexCacheEviction"/>.
/// </summary>
public sealed class HandbookIndexCacheFormatTests
{
    private const string Fp = "0123456789abcdef0123456789abcdef";

    private static readonly HandbookEntry[] Entries =
    {
        new()
        {
            Key = "item-game-ingot-iron", Title = "iron ingot", Body = "smelted from iron ore", Kind = HandbookKind.Stack,
            CategoryCode = "stack", Domain = "game", CreativeTabs = new[] { "general", "items" }, Order = 4_194_400,
            SearchWeight = 1f, Visible = true, IsItemPage = true, Components = "iron ore\ncharcoal\niron pickaxe head",
        },
        new()
        {
            Key = "nocategory", Title = "plain", Body = "", Kind = HandbookKind.Other, CategoryCode = null, Domain = "",
            CreativeTabs = Array.Empty<string>(), IsDuplicate = true, Order = -7, SearchWeight = 1.75f, Visible = false,
            IsItemPage = false, Components = "",
        },
        new()
        {
            Key = "gamemechanicinfo-unicode", Title = "épée ✓ 漢字", Body = "line1\nline2\r\n\0tab\t", Kind = HandbookKind.Guide,
            CategoryCode = "", Domain = "mymod", CreativeTabs = new[] { "", "x" }, Order = int.MaxValue, SearchWeight = -0.125f,
            Visible = true, IsItemPage = true, Components = "epee ✓ 漢字\r\n\0\t" + new string('c', 200), // > 127 bytes: two-byte length prefix
        },
        new() { Key = "tut", Title = "t", Kind = HandbookKind.Tutorial, CategoryCode = "tutorial", SearchWeight = float.Epsilon },
    };

    private static byte[] Written(IReadOnlyCollection<HandbookEntry> entries, string fingerprint = Fp)
    {
        using var ms = new MemoryStream();
        HandbookIndexCacheFormat.Write(ms, fingerprint, entries);
        return ms.ToArray();
    }

    private static List<HandbookEntry> Read(byte[] bytes, string fingerprint = Fp)
        => HandbookIndexCacheFormat.Read(new MemoryStream(bytes), fingerprint);

    /// <summary>A file with a valid header and a hand-written gzip payload.</summary>
    private static byte[] Craft(Action<BinaryWriter> payload, int schema = HandbookIndexCacheFormat.SchemaVersion)
    {
        using var ms = new MemoryStream();
        ms.Write("EBHC"u8);
        ms.Write(BitConverter.GetBytes(schema));
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var w = new BinaryWriter(gzip, new UTF8Encoding(false), leaveOpen: true))
        {
            payload(w);
        }
        return ms.ToArray();
    }

    private static void WriteEntry(BinaryWriter w, string key = "k", int kind = (int)HandbookKind.Stack, int tabCount = 0,
        bool itemPage = true, string components = "made from\nused in")
    {
        w.Write(key);
        w.Write("title");
        w.Write("body");
        w.Write(kind);
        w.Write(false); // no category
        w.Write("game");
        w.Write(tabCount);
        for (int i = 0; i < tabCount; i++)
        {
            w.Write("tab" + i);
        }
        w.Write(false);
        w.Write(1);
        w.Write(1f);
        w.Write(true);
        w.Write(itemPage); // schema 2
        w.Write(components); // schema 2
    }

    private static void AssertSame(HandbookEntry expected, HandbookEntry actual)
    {
        Assert.Equal(expected.Key, actual.Key);
        Assert.Equal(expected.Title, actual.Title);
        Assert.Equal(expected.Body, actual.Body);
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.CategoryCode, actual.CategoryCode);
        Assert.Equal(expected.Domain, actual.Domain);
        Assert.Equal(expected.CreativeTabs, actual.CreativeTabs);
        Assert.Equal(expected.IsDuplicate, actual.IsDuplicate);
        Assert.Equal(expected.Order, actual.Order);
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.SearchWeight), BitConverter.SingleToInt32Bits(actual.SearchWeight));
        Assert.Equal(expected.Visible, actual.Visible);
        Assert.Equal(expected.IsItemPage, actual.IsItemPage);
        Assert.Equal(expected.Components ?? "", actual.Components);
    }

    [Fact]
    public void RoundTripKeepsEveryField()
    {
        List<HandbookEntry> read = Read(Written(Entries));
        Assert.Equal(Entries.Length, read.Count);
        for (int i = 0; i < Entries.Length; i++)
        {
            AssertSame(Entries[i], read[i]);
        }
        Assert.Null(read[1].CategoryCode);
        Assert.Equal("", read[2].CategoryCode); // empty is not null
        Assert.Empty(read[1].CreativeTabs);
    }

    [Fact]
    public void RoundTripOfNoEntries()
    {
        Assert.Empty(Read(Written(Array.Empty<HandbookEntry>())));
    }

    [Fact]
    public void NullEntriesAndNullTabsAreSkipped()
    {
        var withNullTab = Entries[0] with { CreativeTabs = new[] { "a", null!, "b" } };
        List<HandbookEntry> read = Read(Written(new[] { null!, withNullTab, null! }));
        HandbookEntry e = Assert.Single(read);
        Assert.Equal(new[] { "a", "b" }, e.CreativeTabs);
    }

    [Fact]
    public void WriteLeavesTheStreamOpenAndStartsWithTheHeader()
    {
        using var ms = new MemoryStream();
        HandbookIndexCacheFormat.Write(ms, Fp, Entries);
        Assert.True(ms.CanWrite);
        byte[] bytes = ms.ToArray();
        Assert.Equal("EBHC"u8.ToArray(), bytes[..4]);
        Assert.Equal(HandbookIndexCacheFormat.SchemaVersion, BitConverter.ToInt32(bytes, 4));
        Assert.Equal(2, HandbookIndexCacheFormat.SchemaVersion);
        Assert.Equal(".ebhcache", HandbookIndexCacheFormat.Extension);
    }

    [Fact]
    public void ReadLeavesTheStreamOpen()
    {
        var ms = new MemoryStream(Written(Entries));
        HandbookIndexCacheFormat.Read(ms, Fp);
        Assert.True(ms.CanRead);
    }

    [Fact]
    public void WrongMagicThrows()
    {
        byte[] bytes = Written(Entries);
        bytes[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => Read(bytes));
        Assert.Throws<InvalidDataException>(() => Read(Encoding.UTF8.GetBytes("{ \"json\": true }")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(-1)]
    public void WrongSchemaThrows(int schema)
    {
        byte[] bytes = Written(Entries);
        BitConverter.GetBytes(schema).CopyTo(bytes, 4);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => Read(bytes));
        Assert.Contains("schema", ex.Message);

        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(0); w.Write(0x21444E45); }, schema)));
    }

    [Fact]
    public void FingerprintMismatchThrows()
    {
        byte[] bytes = Written(Entries);
        Assert.Throws<InvalidDataException>(() => Read(bytes, "ffffffffffffffffffffffffffffffff"));
        Assert.Throws<InvalidDataException>(() => Read(bytes, Fp.ToUpperInvariant()));
        Assert.Throws<InvalidDataException>(() => Read(bytes, ""));
    }

    [Fact]
    public void TruncatedFilesThrowOrAreComplete()
    {
        // A cut that only loses the gzip flush / final block / trailer bytes still holds every entry and the end marker (.NET does not
        // check the gzip trailer); any cut that loses payload must throw. So: every cut throws or reads the complete entries, and
        // every cut shorter than the first readable one throws.
        byte[] bytes = Written(Entries);
        int firstReadable = -1;
        for (int length = 0; length < bytes.Length; length++)
        {
            try
            {
                List<HandbookEntry> read = Read(bytes[..length]);
                Assert.Equal(Entries.Length, read.Count);
                for (int i = 0; i < Entries.Length; i++)
                {
                    AssertSame(Entries[i], read[i]);
                }
                if (firstReadable < 0)
                {
                    firstReadable = length;
                }
            }
            catch (InvalidDataException)
            {
                Assert.True(firstReadable < 0, $"a cut to {length} bytes threw after a shorter cut ({firstReadable}) was readable");
            }
        }
        // At most the gzip framing after the payload (sync flush 5, final block 2-3, trailer 8) may be missing.
        Assert.True(firstReadable < 0 || bytes.Length - firstReadable <= 16, $"readable from {firstReadable} of {bytes.Length} bytes");
    }

    [Fact]
    public void TruncatedPayloadThrows()
    {
        // The decompressed payload cut anywhere (re-compressed properly) always throws.
        byte[] bytes = Written(Entries);
        byte[] payload;
        using (var gzip = new GZipStream(new MemoryStream(bytes, 8, bytes.Length - 8), CompressionMode.Decompress))
        using (var ms = new MemoryStream())
        {
            gzip.CopyTo(ms);
            payload = ms.ToArray();
        }
        for (int length = 0; length < payload.Length; length++)
        {
            byte[] cut = payload[..length];
            Assert.Throws<InvalidDataException>(() => Read(Craft(w => w.Write(cut))));
        }
        Assert.Equal(Entries.Length, Read(Craft(w => w.Write(payload))).Count);
    }

    [Fact]
    public void MissingEndMarkerThrows()
    {
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(1); WriteEntry(w); })));
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(1); WriteEntry(w); w.Write(0x12345678); })));
        // Fewer entries than announced: the next read hits the marker / end of stream.
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(2); WriteEntry(w); w.Write(0x21444E45); })));
    }

    [Fact]
    public void CraftedValidFileIsRead()
    {
        // Sanity check of the crafting helper used by the damage tests.
        List<HandbookEntry> read = Read(Craft(w => { w.Write(Fp); w.Write(1); WriteEntry(w, tabCount: 2); w.Write(0x21444E45); }));
        HandbookEntry e = Assert.Single(read);
        Assert.Equal("k", e.Key);
        Assert.Equal(new[] { "tab0", "tab1" }, e.CreativeTabs);
        Assert.True(e.IsItemPage);
        Assert.Equal("made from\nused in", e.Components);
    }

    [Fact]
    public void V2EntryLayoutHasItemPageThenComponentsAfterVisible()
    {
        // Hand-written v2 entries: the two new fields sit right after Visible, in this order.
        List<HandbookEntry> read = Read(Craft(w =>
        {
            w.Write(Fp);
            w.Write(2);
            WriteEntry(w, key: "a", itemPage: false, components: "");
            WriteEntry(w, key: "b", itemPage: true, components: "stick\nflint");
            w.Write(0x21444E45);
        }));
        Assert.Equal(2, read.Count);
        Assert.Equal("a", read[0].Key);
        Assert.False(read[0].IsItemPage);
        Assert.Equal("", read[0].Components);
        Assert.True(read[0].Visible);
        Assert.Equal("b", read[1].Key);
        Assert.True(read[1].IsItemPage);
        Assert.Equal("stick\nflint", read[1].Components);
        Assert.True(read[1].Visible);
    }

    [Fact]
    public void V1EntryLayoutUnderTheV2HeaderThrows()
    {
        // A schema 1 entry (no IsItemPage / Components) labelled as schema 2 must not be read as valid.
        Assert.Throws<InvalidDataException>(() => Read(Craft(w =>
        {
            w.Write(Fp);
            w.Write(1);
            w.Write("k");
            w.Write("title");
            w.Write("body");
            w.Write((int)HandbookKind.Stack);
            w.Write(false);
            w.Write("game");
            w.Write(0);
            w.Write(false);
            w.Write(1);
            w.Write(1f);
            w.Write(true);
            w.Write(0x21444E45);
        })));
    }

    [Fact]
    public void RoundTripKeepsItemPageAndComponents()
    {
        var entries = new[]
        {
            new HandbookEntry { Key = "item", Title = "Iron pickaxe", IsItemPage = true, Components = "iron pickaxe head\nstick\nore" },
            new HandbookEntry { Key = "guide", Title = "Smithing", IsItemPage = false, Components = "" },
            new HandbookEntry { Key = "nulls", Title = "n", IsItemPage = true, Components = null! },
            new HandbookEntry { Key = "default", Title = "d" },
        };
        List<HandbookEntry> read = Read(Written(entries));
        Assert.Equal(4, read.Count);
        Assert.True(read[0].IsItemPage);
        Assert.Equal("iron pickaxe head\nstick\nore", read[0].Components);
        Assert.False(read[1].IsItemPage);
        Assert.Equal("", read[1].Components);
        Assert.True(read[2].IsItemPage);
        Assert.Equal("", read[2].Components); // null is written as empty
        Assert.False(read[3].IsItemPage);
        Assert.Equal("", read[3].Components);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(99)]
    [InlineData(int.MinValue)]
    public void BadKindThrows(int kind)
    {
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(1); WriteEntry(w, kind: kind); w.Write(0x21444E45); })));
    }

    [Fact]
    public void OtherDamageThrows()
    {
        // Empty page code.
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(1); WriteEntry(w, key: ""); w.Write(0x21444E45); })));
        // Bad counts.
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(-1); w.Write(0x21444E45); })));
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(HandbookIndexCacheFormat.MaxEntries + 1); })));
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(1); WriteEntry(w, tabCount: -1); })));
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(1); WriteEntry(w, tabCount: 4097); })));
        // Invalid UTF-8 in a string.
        Assert.Throws<InvalidDataException>(() => Read(Craft(w => { w.Write(Fp); w.Write(1); w.Write((byte)2); w.Write((byte)0xC3); w.Write((byte)0x28); })));
        // Not gzip after the header.
        byte[] bytes = Written(Entries);
        for (int i = 8; i < 18; i++)
        {
            bytes[i] ^= 0xFF;
        }
        Assert.Throws<InvalidDataException>(() => Read(bytes));
    }

    [Fact]
    public void FlippedPayloadBytesNeverEscapeAsAnotherException()
    {
        byte[] good = Written(Entries);
        for (int i = 8; i < good.Length; i++)
        {
            byte[] bad = (byte[])good.Clone();
            bad[i] ^= 0x5A;
            try
            {
                Read(bad);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    [Fact]
    public void NullArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookIndexCacheFormat.Write(null!, Fp, Entries));
        Assert.Throws<ArgumentNullException>(() => HandbookIndexCacheFormat.Write(new MemoryStream(), null!, Entries));
        Assert.Throws<ArgumentNullException>(() => HandbookIndexCacheFormat.Write(new MemoryStream(), Fp, null!));
        Assert.Throws<ArgumentNullException>(() => HandbookIndexCacheFormat.Read(null!, Fp));
        Assert.Throws<ArgumentNullException>(() => HandbookIndexCacheFormat.Read(new MemoryStream(), null!));
    }

    public static TheoryData<Exception> CorruptionErrors() => new()
    {
        new InvalidDataException("damaged"),
        new InvalidDataException("damaged", new EndOfStreamException()),
        new InvalidDataException("damaged", new DecoderFallbackException()),
        new InvalidDataException("damaged", new FormatException()),
        new EndOfStreamException(),
        new DecoderFallbackException(),
        new FormatException(),
    };

    public static TheoryData<Exception> PassingErrors() => new()
    {
        new InvalidDataException("read failed", new IOException("disk")),
        new InvalidDataException("read failed", new FileNotFoundException()),
        new IOException("sharing violation"),
        new FileNotFoundException(),
        new UnauthorizedAccessException(),
        new InvalidOperationException(),
        new ArgumentException(),
    };

    [Theory]
    [MemberData(nameof(CorruptionErrors))]
    public void IsCorruptionForDamage(Exception error) => Assert.True(HandbookIndexCacheFormat.IsCorruption(error));

    [Theory]
    [MemberData(nameof(PassingErrors))]
    public void IsCorruptionNotForPassingProblems(Exception error) => Assert.False(HandbookIndexCacheFormat.IsCorruption(error));

    [Fact]
    public void IsCorruptionOfNullIsFalse() => Assert.False(HandbookIndexCacheFormat.IsCorruption(null));

    [Fact]
    public void EveryDamageReadReportsIsCorruption()
    {
        byte[] good = Written(Entries);
        for (int length = 0; length < good.Length; length++)
        {
            try
            {
                Read(good[..length]);
            }
            catch (InvalidDataException ex)
            {
                Assert.True(HandbookIndexCacheFormat.IsCorruption(ex), "truncated to " + length + ": " + ex);
            }
        }
        for (int i = 0; i < good.Length; i++)
        {
            byte[] bad = (byte[])good.Clone();
            bad[i] ^= 0x5A;
            try
            {
                Read(bad);
            }
            catch (InvalidDataException ex)
            {
                Assert.True(HandbookIndexCacheFormat.IsCorruption(ex), "byte " + i + " flipped: " + ex);
            }
        }
        Assert.True(HandbookIndexCacheFormat.IsCorruption(Assert.Throws<InvalidDataException>(() => Read(good, Fp.Replace('0', '1')))));
    }

    [Fact]
    public void ReadErrorOfTheStreamIsNotCorruption()
    {
        byte[] good = Written(Entries);
        var input = new FailingStream(good, failAt: 8);
        // Read wraps the stream's IOException in an InvalidDataException; that one must not count as damage (keep the file).
        var error = Assert.Throws<InvalidDataException>(() => HandbookIndexCacheFormat.Read(input, Fp));
        Assert.IsType<IOException>(error.InnerException);
        Assert.False(HandbookIndexCacheFormat.IsCorruption(error), error.ToString());
    }

    /// <summary>A readable stream over <c>bytes</c> that throws a plain <see cref="IOException"/> once reading reaches <c>failAt</c>.</summary>
    private sealed class FailingStream : MemoryStream
    {
        private readonly int failAt;

        public FailingStream(byte[] bytes, int failAt)
            : base(bytes, writable: false) => this.failAt = failAt;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= failAt)
            {
                throw new IOException("disk error");
            }
            return base.Read(buffer, offset, Math.Min(count, failAt - (int)Position));
        }

        public override int Read(Span<byte> buffer)
        {
            if (Position >= failAt)
            {
                throw new IOException("disk error");
            }
            return base.Read(buffer[..Math.Min(buffer.Length, failAt - (int)Position)]);
        }
    }

    private static readonly DateTime T0 = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void EvictionKeepsTheNewest()
    {
        var files = new[]
        {
            ("a", T0.AddHours(1)),
            ("b", T0.AddHours(5)),
            ("c", T0.AddHours(3)),
            ("d", T0.AddHours(4)),
            ("e", T0.AddHours(2)),
        };
        Assert.Equal(new[] { "c", "e", "a" }, HandbookIndexCacheEviction.SelectEvictions(files, 2));
        Assert.Equal(new[] { "e", "a" }, HandbookIndexCacheEviction.SelectEvictions(files));
        Assert.Equal(3, HandbookIndexCacheEviction.DefaultKeep);
        Assert.Empty(HandbookIndexCacheEviction.SelectEvictions(files, 5));
        Assert.Empty(HandbookIndexCacheEviction.SelectEvictions(files, 100));
    }

    [Fact]
    public void EvictionTiesAreBrokenByPathOrdinal()
    {
        var files = new[] { ("z", T0), ("B", T0), ("a", T0), ("new", T0.AddMinutes(1)) };
        // Order kept: new, B, a, z (ordinal: 'B' < 'a' < 'z').
        Assert.Equal(new[] { "a", "z" }, HandbookIndexCacheEviction.SelectEvictions(files, 2));
        Assert.Equal(new[] { "B", "a", "z" }, HandbookIndexCacheEviction.SelectEvictions(files, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void EvictionKeepZeroOrLessDeletesEverything(int keep)
    {
        var files = new[] { ("a", T0), ("b", T0.AddDays(1)) };
        Assert.Equal(new[] { "b", "a" }, HandbookIndexCacheEviction.SelectEvictions(files, keep));
    }

    [Fact]
    public void EvictionOfNothing()
    {
        Assert.Empty(HandbookIndexCacheEviction.SelectEvictions(Array.Empty<(string, DateTime)>(), 0));
        Assert.Throws<ArgumentNullException>(() => HandbookIndexCacheEviction.SelectEvictions(null!));
    }
}
