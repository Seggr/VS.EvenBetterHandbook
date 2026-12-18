using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookValstacksFormat"/>: Write / Read round trip (empty cache, extreme stack sizes, 7-bit index deltas), every read
/// status (damage never throws), the format's rules on read (Corrupt) and on write (<see cref="ArgumentException"/>), the gzip trailer
/// check, I/O errors kept, and <see cref="HandbookValstacksReadResult.ShouldDelete"/>.
/// </summary>
public sealed class HandbookValstacksFormatTests
{
    private const ulong Ctx = 0xC0FFEE0123456789UL;
    private const ulong Key = 0x1122334455667788UL;
    private const int EndMarker = 0x21444E45; // "END!"

    private static HandbookValstacksCache Sample() => new(Key,
        new ulong[] { 0UL, ulong.MaxValue, 7UL, 0x8000000000000000UL, 12345UL },
        new[]
        {
            new HandbookValstacksRecipe("meal-a", new[]
            {
                new HandbookValstacksIngredient(1UL, new HandbookValstackMatch[] { new(0, 1), new(1, 2), new(4, 64) }),
                new HandbookValstacksIngredient(ulong.MaxValue, Array.Empty<HandbookValstackMatch>()),
            }),
            new HandbookValstacksRecipe("épée ✓ 漢字", new[]
            {
                new HandbookValstacksIngredient(0UL, new HandbookValstackMatch[] { new(3, int.MaxValue) }),
            }),
            new HandbookValstacksRecipe("", Array.Empty<HandbookValstacksIngredient>()),
        });

    private static byte[] Written(HandbookValstacksCache cache, ulong context = Ctx)
    {
        using var ms = new MemoryStream();
        HandbookValstacksFormat.Write(ms, context, cache);
        return ms.ToArray();
    }

    private static HandbookValstacksReadResult Read(byte[] bytes, ulong context = Ctx)
        => HandbookValstacksFormat.Read(new MemoryStream(bytes), context);

    private static void AssertFailed(HandbookValstacksReadResult result, HandbookShardReadStatus status, bool shouldDelete = true)
    {
        Assert.True(result.Status == status, "expected " + status + ", got " + result.Status + " " + result.Error);
        Assert.False(result.Success);
        Assert.Null(result.Cache);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Equal(shouldDelete, result.ShouldDelete);
    }

    // ---- Round trip ----

    [Fact]
    public void RoundTripKeepsEverything()
    {
        HandbookValstacksCache cache = Sample();
        HandbookValstacksReadResult result = Read(Written(cache));
        Assert.Equal(HandbookShardReadStatus.Ok, result.Status);
        Assert.True(result.Success);
        Assert.False(result.ShouldDelete);
        Assert.Null(result.Error);
        Assert.True(HandbookValstacksCache.ContentEquals(cache, result.Cache));
        Assert.Equal("épée ✓ 漢字", result.Cache!.Recipes[1].Code);
        Assert.Equal("", result.Cache.Recipes[2].Code);
    }

    [Fact]
    public void RoundTripOfAnEmptyCache()
    {
        var cache = new HandbookValstacksCache(0UL, Array.Empty<ulong>(), Array.Empty<HandbookValstacksRecipe>());
        HandbookValstacksReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        Assert.Equal(0UL, result.Cache!.MatchingKey);
        Assert.Empty(result.Cache.Universe);
        Assert.Empty(result.Cache.Recipes);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    public void RoundTripOfExtremeContextHashesAndKeys(ulong value)
    {
        HandbookValstacksCache cache = Sample() with { MatchingKey = value };
        HandbookValstacksReadResult result = Read(Written(cache, value), value);
        Assert.True(result.Success, result.Error);
        Assert.Equal(value, result.Cache!.MatchingKey);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(-128)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void RoundTripOfAnyStackSize(int size)
    {
        var cache = new HandbookValstacksCache(Key, new ulong[] { 1, 2, 3 }, new[]
        {
            new HandbookValstacksRecipe("r", new[]
            {
                new HandbookValstacksIngredient(9UL, new HandbookValstackMatch[] { new(0, size), new(2, size) }),
            }),
        });
        HandbookValstacksReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        Assert.Equal(new HandbookValstackMatch[] { new(0, size), new(2, size) }, result.Cache!.Recipes[0].Ingredients[0].Matches);
    }

    [Fact]
    public void RoundTripOfMatchIndexDeltasAcrossVarintBoundaries()
    {
        var universe = new ulong[20_000];
        for (int i = 0; i < universe.Length; i++)
        {
            universe[i] = (ulong)i * 31 + 5;
        }
        // Deltas 1, 1, 126, 1, 127, 128, 16_384, 3_232 (1-, 2- and 3-byte varints), first and last universe index.
        int[] stacks = { 0, 1, 127, 128, 255, 383, 16_767, 19_999 };
        var matches = Array.ConvertAll(stacks, s => new HandbookValstackMatch(s, s % 5 - 2));
        var cache = new HandbookValstacksCache(Key, universe, new[]
        {
            new HandbookValstacksRecipe("big", new[] { new HandbookValstacksIngredient(3UL, matches) }),
        });
        HandbookValstacksReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        Assert.True(HandbookValstacksCache.ContentEquals(cache, result.Cache));
    }

    [Fact]
    public void MatchesAreStoredAsDeltasFromMinusOne()
    {
        var cache = new HandbookValstacksCache(Key, new ulong[] { 1, 2, 3, 4, 5 }, new[]
        {
            new HandbookValstacksRecipe("r", new[]
            {
                new HandbookValstacksIngredient(0UL, new HandbookValstackMatch[] { new(0, 1), new(2, 3), new(4, 5) }),
            }),
        });
        byte[] payload = Gunzip(Written(cache));
        // key 8 + universe count 4 + 5 * 8 + recipe count 4 + code (1 + 1) + ingredient count 4 + hash 8 + match count 4.
        int at = 8 + 4 + 40 + 4 + 2 + 4 + 8 + 4;
        Assert.Equal(new byte[] { 1, 1, 2, 3, 2, 5 }, payload[at..(at + 6)]);
        Assert.Equal(EndMarker, BitConverter.ToInt32(payload, at + 6));
        Assert.Equal(at + 10, payload.Length);
    }

    [Fact]
    public void CraftedDeltasAreDecoded()
    {
        HandbookValstacksReadResult result = Read(Craft(w =>
        {
            Universe(w, 6);
            w.Write(1);
            w.Write("r");
            w.Write(1);
            w.Write(77UL);
            w.Write(3);
            w.Write7BitEncodedInt(2); // stack 1
            w.Write7BitEncodedInt(10);
            w.Write7BitEncodedInt(3); // stack 4
            w.Write7BitEncodedInt(-4);
            w.Write7BitEncodedInt(1); // stack 5
            w.Write7BitEncodedInt(0);
            w.Write(EndMarker);
        }));
        Assert.True(result.Success, result.Error);
        HandbookValstacksIngredient ingredient = result.Cache!.Recipes[0].Ingredients[0];
        Assert.Equal(77UL, ingredient.Hash);
        Assert.Equal(new HandbookValstackMatch[] { new(1, 10), new(4, -4), new(5, 0) }, ingredient.Matches);
    }

    [Fact]
    public void HeaderIsMagicVersionAndContext()
    {
        byte[] bytes = Written(Sample());
        Assert.Equal("EBHV"u8.ToArray(), bytes[..4]);
        Assert.Equal(HandbookValstacksFormat.FormatVersion, BitConverter.ToInt32(bytes, 4));
        Assert.Equal(Ctx, BitConverter.ToUInt64(bytes, 8));
        Assert.Equal(16, HandbookValstacksFormat.HeaderSize);
        Assert.Equal("recipe-valstacks.ebhvalstacks", HandbookValstacksFormat.FileName);
    }

    [Fact]
    public void AcaFileNameIsItsOwnFileInTheSameFormat()
    {
        // The A Culinary Artillery matching cache sits next to the meal / pie one: another file, never the same.
        Assert.Equal("recipe-valstacks-aca.ebhvalstacks", HandbookValstacksFormat.AcaFileName);
        Assert.NotEqual(HandbookValstacksFormat.FileName, HandbookValstacksFormat.AcaFileName, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.GetExtension(HandbookValstacksFormat.FileName), Path.GetExtension(HandbookValstacksFormat.AcaFileName));
        Assert.Equal(HandbookValstacksFormat.AcaFileName, Path.GetFileName(HandbookValstacksFormat.AcaFileName));
        Assert.True(HandbookValstacksFormat.AcaFileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
    }

    [Fact]
    public void WriteLeavesTheStreamOpen()
    {
        using var ms = new MemoryStream();
        HandbookValstacksFormat.Write(ms, Ctx, Sample());
        Assert.True(ms.CanWrite);
        Assert.True(Read(ms.ToArray()).Success);
    }

    // ---- Header statuses ----

    [Fact]
    public void WrongMagicIsNotAShard()
    {
        byte[] bytes = Written(Sample());
        bytes[3] = (byte)'S'; // "EBHS": a shard file
        AssertFailed(Read(bytes), HandbookShardReadStatus.NotAShard);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void TooShortForTheMagicIsNotAShard(int length)
        => AssertFailed(Read(Written(Sample())[..length]), HandbookShardReadStatus.NotAShard);

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void WrongVersionIsWrongVersion(int version)
    {
        byte[] bytes = Written(Sample());
        BitConverter.GetBytes(version).CopyTo(bytes, 4);
        AssertFailed(Read(bytes), HandbookShardReadStatus.WrongVersion);
    }

    [Theory]
    [InlineData(Ctx + 1)]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    public void WrongContextIsWrongContext(ulong expected)
        => AssertFailed(Read(Written(Sample()), expected), HandbookShardReadStatus.WrongContext);

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(15)]
    public void TruncatedHeaderIsCorrupt(int length)
        => AssertFailed(Read(Written(Sample())[..length]), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void HeaderOnlyIsCorrupt()
        => AssertFailed(Read(Written(Sample())[..HandbookValstacksFormat.HeaderSize]), HandbookShardReadStatus.Corrupt);

    // ---- Body damage ----

    [Fact]
    public void CraftedValidPayloadReads()
    {
        // Guards the crafting helpers: the layout with valid values is read.
        HandbookValstacksReadResult result = Read(Craft(w =>
        {
            Universe(w, 2);
            w.Write(1);
            RawRecipe(w, "r", 1);
            w.Write(EndMarker);
        }));
        Assert.True(result.Success, result.Error);
        Assert.Equal(new HandbookValstackMatch[] { new(0, 4) }, result.Cache!.Recipes[0].Ingredients[0].Matches);
    }

    [Fact]
    public void MissingEndMarkerIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 2);
            w.Write(0);
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void WrongEndMarkerIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 2);
            w.Write(0);
            w.Write(0x12345678);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void DataAfterTheEndMarkerIsCorrupt(int extra)
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 2);
            w.Write(0);
            w.Write(EndMarker);
            w.Write(new byte[extra]);
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void TruncatedBodyIsCorrupt()
    {
        byte[] bytes = Written(Sample());
        int body = bytes.Length - HandbookValstacksFormat.HeaderSize;
        foreach (int keep in new[] { 1, 2, 10, body / 4, body / 2, body * 3 / 4 })
        {
            AssertFailed(Read(bytes[..(HandbookValstacksFormat.HeaderSize + keep)]), HandbookShardReadStatus.Corrupt);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(16)]
    public void CutGzipTrailerIsCorrupt(int cut)
        => AssertFailed(Read(Written(Sample())[..^cut]), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void EveryCutOfAnEmptyCacheIsCorrupt()
    {
        byte[] bytes = Written(new HandbookValstacksCache(0UL, Array.Empty<ulong>(), Array.Empty<HandbookValstacksRecipe>()));
        for (int cut = 1; cut < bytes.Length - HandbookValstacksFormat.HeaderSize; cut++)
        {
            HandbookValstacksReadResult result = Read(bytes[..^cut]);
            Assert.True(result.Status == HandbookShardReadStatus.Corrupt, "cut " + cut + ": " + result.Status + " " + result.Error);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public void FlippedTrailerByteIsCorrupt(int fromEnd)
    {
        byte[] bytes = Written(Sample());
        bytes[^fromEnd] ^= 0x01;
        AssertFailed(Read(bytes), HandbookShardReadStatus.Corrupt);
    }

    [Fact]
    public void FlippedBytesNeverThrow()
    {
        byte[] good = Written(Sample());
        var random = new Random(4321);
        for (int i = 0; i < 300; i++)
        {
            byte[] bytes = (byte[])good.Clone();
            int at = HandbookValstacksFormat.HeaderSize + random.Next(bytes.Length - HandbookValstacksFormat.HeaderSize);
            bytes[at] ^= (byte)(1 + random.Next(255));
            HandbookValstacksReadResult result = Read(bytes); // must not throw
            Assert.NotEqual(HandbookShardReadStatus.IoError, result.Status);
            Assert.Equal(result.Status != HandbookShardReadStatus.Ok, result.ShouldDelete);
        }
    }

    // ---- Format rules on read ----

    [Fact]
    public void DuplicateUniverseFingerprintIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            w.Write(Key);
            w.Write(3);
            w.Write(5UL);
            w.Write(6UL);
            w.Write(5UL);
            w.Write(0);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void DuplicateRecipeCodeIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 2);
            w.Write(2);
            RawRecipe(w, "r", 1);
            RawRecipe(w, "r", 1);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void RecipeCodesDifferingInCaseAreNotDuplicates()
    {
        HandbookValstacksReadResult result = Read(Craft(w =>
        {
            Universe(w, 2);
            w.Write(2);
            RawRecipe(w, "r", 1);
            RawRecipe(w, "R", 1);
            w.Write(EndMarker);
        }));
        Assert.True(result.Success, result.Error);
    }

    [Theory]
    [InlineData(new[] { 4 })] // stack 3 = universe count
    [InlineData(new[] { 1, 5 })] // stack 5
    [InlineData(new[] { int.MaxValue })]
    public void MatchOutsideTheUniverseIsCorrupt(int[] deltas)
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 3);
            w.Write(1);
            RawRecipe(w, "r", deltas);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(new[] { 0 })] // first match at -1
    [InlineData(new[] { 1, 0 })] // the same stack twice
    [InlineData(new[] { 2, -1 })] // descending
    [InlineData(new[] { int.MinValue })]
    public void MatchesNotAscendingAreCorrupt(int[] deltas)
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 3);
            w.Write(1);
            RawRecipe(w, "r", deltas);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(-1)]
    [InlineData(HandbookValstacksFormat.MaxCount + 1)]
    [InlineData(int.MinValue)]
    public void BadUniverseCountIsCorrupt(int count)
        => AssertFailed(Read(Craft(w =>
        {
            w.Write(Key);
            w.Write(count);
            w.Write(0);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(-1)]
    [InlineData(HandbookValstacksFormat.MaxCount + 1)]
    public void BadRecipeCountIsCorrupt(int count)
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 1);
            w.Write(count);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(-1)]
    [InlineData(HandbookValstacksFormat.MaxIngredients + 1)]
    public void BadIngredientCountIsCorrupt(int count)
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 1);
            w.Write(1);
            w.Write("r");
            w.Write(count);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(-1)]
    [InlineData(3)] // more matches than universe entries
    public void BadMatchCountIsCorrupt(int count)
        => AssertFailed(Read(Craft(w =>
        {
            Universe(w, 2);
            w.Write(1);
            w.Write("r");
            w.Write(1);
            w.Write(0UL);
            w.Write(count);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    // ---- Format rules on write ----

    [Fact]
    public void WriteRejectsDuplicateUniverseFingerprints()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1, 2, 1 }, Array.Empty<HandbookValstacksRecipe>()));

    [Fact]
    public void WriteRejectsDuplicateRecipeCodes()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, new[]
        {
            new HandbookValstacksRecipe("r", Array.Empty<HandbookValstacksIngredient>()),
            new HandbookValstacksRecipe("r", Array.Empty<HandbookValstacksIngredient>()),
        }));

    [Fact]
    public void WriteRejectsANullRecipeCode()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, new[]
        {
            new HandbookValstacksRecipe(null!, Array.Empty<HandbookValstacksIngredient>()),
        }));

    [Theory]
    [InlineData(new[] { 3 })] // = universe count
    [InlineData(new[] { 0, 100 })]
    [InlineData(new[] { -1 })]
    [InlineData(new[] { 1, 1 })] // not strictly ascending
    [InlineData(new[] { 2, 0 })] // descending
    public void WriteRejectsMatchesOutsideTheUniverseOrNotAscending(int[] stacks)
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1, 2, 3 }, new[]
        {
            new HandbookValstacksRecipe("r", new[]
            {
                new HandbookValstacksIngredient(0UL, Array.Empty<HandbookValstackMatch>()),
                new HandbookValstacksIngredient(0UL, Array.ConvertAll(stacks, s => new HandbookValstackMatch(s, 1))),
            }),
        }));

    [Fact]
    public void WriteRejectsTooManyIngredients()
    {
        var ingredients = new HandbookValstacksIngredient[HandbookValstacksFormat.MaxIngredients + 1];
        Array.Fill(ingredients, new HandbookValstacksIngredient(0UL, Array.Empty<HandbookValstackMatch>()));
        AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, new[] { new HandbookValstacksRecipe("r", ingredients) }));
    }

    [Fact]
    public void WriteRejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookValstacksFormat.Write(null!, Ctx, Sample()));
        Assert.Throws<ArgumentNullException>(() => HandbookValstacksFormat.Write(new MemoryStream(), Ctx, null!));
    }

    [Fact]
    public void ReadRejectsNullInput() => Assert.Throws<ArgumentNullException>(() => HandbookValstacksFormat.Read(null!, Ctx));

    [Fact]
    public void WriteRejectsANullUniverse()
        => AssertWriteRejects(new HandbookValstacksCache(Key, null!, Array.Empty<HandbookValstacksRecipe>()));

    [Fact]
    public void WriteRejectsANullRecipeList()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, null!));

    [Fact]
    public void WriteRejectsANullRecipe()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, new HandbookValstacksRecipe[] { null! }));

    [Fact]
    public void WriteRejectsANullIngredientList()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, new[] { new HandbookValstacksRecipe("r", null!) }));

    [Fact]
    public void WriteRejectsANullIngredient()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, new[]
        {
            new HandbookValstacksRecipe("r", new HandbookValstacksIngredient[]
            {
                new(0UL, Array.Empty<HandbookValstackMatch>()),
                null!,
            }),
        }));

    [Fact]
    public void WriteRejectsAnIngredientWithNullMatches()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, new[]
        {
            new HandbookValstacksRecipe("r", new[] { new HandbookValstacksIngredient(0UL, null!) }),
        }));

    [Fact]
    public void WriteRejectsLoneSurrogateCodes()
    {
        foreach (string code in new[] { "\uD800", "a\uD800", "a\uD800b", "\uDC00", "a\uDC00b", "\uDC00\uD800" })
        {
            AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 }, new[]
            {
                new HandbookValstacksRecipe(code, Array.Empty<HandbookValstacksIngredient>()),
            }));
        }
    }

    [Fact]
    public void WriteAcceptsASurrogatePairCode()
    {
        var cache = new HandbookValstacksCache(Key, new ulong[] { 1 }, new[]
        {
            new HandbookValstacksRecipe("a😀", Array.Empty<HandbookValstacksIngredient>()),
        });
        HandbookValstacksReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        Assert.Equal("a😀", result.Cache!.Recipes[0].Code);
    }

    [Fact]
    public void WriteAcceptsExactlyMaxIngredients()
    {
        var ingredients = new HandbookValstacksIngredient[HandbookValstacksFormat.MaxIngredients];
        Array.Fill(ingredients, new HandbookValstacksIngredient(0UL, Array.Empty<HandbookValstackMatch>()));
        var cache = new HandbookValstacksCache(Key, new ulong[] { 1 }, new[] { new HandbookValstacksRecipe("r", ingredients) });
        HandbookValstacksReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        Assert.Equal(HandbookValstacksFormat.MaxIngredients, result.Cache!.Recipes[0].Ingredients.Count);
    }

    // ---- IsWritableCode ----

    [Fact]
    public void WritableCodes()
    {
        foreach (string code in new[] { "", "meal-a", "a😀", "😀", "😀😀x", "𐀀", "􏿿" })
        {
            Assert.True(HandbookValstacksFormat.IsWritableCode(code), Escape(code));
        }
    }

    [Fact]
    public void LoneSurrogatesAreNotWritable()
    {
        foreach (string code in new[] { "a\uD800", "\uD800", "a\uD800b", "\uD800𐀀", "\uDC00", "a\uDC00", "\uDC00\uD800", "😀\uDC00" })
        {
            Assert.False(HandbookValstacksFormat.IsWritableCode(code), Escape(code));
        }
    }

    private static string Escape(string s) => string.Concat(s.Select(c => c < 128 ? c.ToString() : "\\u" + ((int)c).ToString("X4")));

    // ---- I/O errors and ShouldDelete ----

    [Fact]
    public void ThrowingStreamIsIoErrorAndKept()
    {
        AssertFailed(HandbookValstacksFormat.Read(new ThrowingStream(Array.Empty<byte>(), () => new IOException("disk")), Ctx),
            HandbookShardReadStatus.IoError, shouldDelete: false);

        byte[] bytes = Written(Sample());
        AssertFailed(HandbookValstacksFormat.Read(
                new ThrowingStream(bytes[..(HandbookValstacksFormat.HeaderSize + 4)], () => new IOException("sharing violation")), Ctx),
            HandbookShardReadStatus.IoError, shouldDelete: false);
    }

    [Fact]
    public void AccessDeniedIsIoError()
        => AssertFailed(HandbookValstacksFormat.Read(new ThrowingStream(Array.Empty<byte>(), () => new UnauthorizedAccessException()), Ctx),
            HandbookShardReadStatus.IoError, shouldDelete: false);

    [Fact]
    public void DisposedStreamIsIoError()
    {
        var ms = new MemoryStream(Written(Sample()));
        ms.Dispose();
        AssertFailed(HandbookValstacksFormat.Read(ms, Ctx), HandbookShardReadStatus.IoError, shouldDelete: false);
    }

    [Fact]
    public void StreamEndOfStreamExceptionIsCorrupt()
        => AssertFailed(HandbookValstacksFormat.Read(new ThrowingStream(Array.Empty<byte>(), () => new EndOfStreamException()), Ctx),
            HandbookShardReadStatus.Corrupt);

    [Fact]
    public void ShouldDeleteForEveryFailureButIoError()
    {
        foreach (HandbookShardReadStatus status in Enum.GetValues<HandbookShardReadStatus>())
        {
            var result = new HandbookValstacksReadResult(status, null, "x");
            Assert.Equal(status is not (HandbookShardReadStatus.Ok or HandbookShardReadStatus.IoError), result.ShouldDelete);
            Assert.False(result.Success);
        }
    }

    // ---- Size limits ----

    /// <summary>The most a damaged count may make one <see cref="HandbookValstacksFormat.Read"/> allocate.</summary>
    private const long CheapReadBytes = 10L * 1024 * 1024;

    [Fact]
    public void FormatVersionIsStillOne()
    {
        // The size limits changed no layout: files written before them still read.
        int version = HandbookValstacksFormat.FormatVersion;
        Assert.Equal(1, version);
    }

    [Fact]
    public void WriteRejectsAUniverseAboveMaxCountBeforeLookingAtIt()
        // The list throws on any element access: the count check must run before the distinctness check.
        => AssertWriteRejects(new HandbookValstacksCache(Key, new CountOnlyList<ulong>(HandbookValstacksFormat.MaxCount + 1),
            Array.Empty<HandbookValstacksRecipe>()));

    [Fact]
    public void WriteRejectsARecipeCountAboveMaxCountBeforeLookingAtTheRecipes()
        => AssertWriteRejects(new HandbookValstacksCache(Key, new ulong[] { 1 },
            new CountOnlyList<HandbookValstacksRecipe>(HandbookValstacksFormat.MaxCount + 1)));

    [Fact]
    public void AHugeUniverseCountWithNoUniverseIsCheaplyCorrupt()
        => AssertCheaplyCorrupt(Craft(w =>
        {
            w.Write(Key);
            w.Write(HandbookValstacksFormat.MaxCount);
        }));

    [Fact]
    public void AHugeRecipeCountWithNoRecipesIsCheaplyCorrupt()
        => AssertCheaplyCorrupt(Craft(w =>
        {
            Universe(w, 1);
            w.Write(HandbookValstacksFormat.MaxCount);
        }));

    [Fact]
    public void AHugeMatchCountWithOneMatchIsCheaplyCorrupt()
    {
        // A match count may be as large as the universe, so the universe must be large too, and reading it costs far more than the
        // match list could: compare with the same file whose match count is right (1) and which is cut at the same place.
        const int n = 1_000_000;
        byte[] Cut(int matchCount) => Craft(w =>
        {
            Universe(w, n);
            w.Write(1);
            w.Write("r");
            w.Write(1);
            w.Write(0UL);
            w.Write(matchCount);
            w.Write7BitEncodedInt(1); // stack 0
            w.Write7BitEncodedInt(4);
        });
        long baseline = CorruptReadAllocation(Cut(1));
        long damaged = CorruptReadAllocation(Cut(n));
        // Reserving the damaged count up front would cost n * 8 bytes = 8 MB more; a 65,536-element reservation costs 0.5 MB.
        Assert.True(damaged - baseline < 2L * 1024 * 1024, "the damaged match count allocated " + (damaged - baseline) + " bytes more");
    }

    [Fact]
    public void RoundTripOfMoreThan65536UniverseEntriesRecipesAndMatches()
    {
        const int n = 70_000;
        var universe = new ulong[n];
        var matches = new HandbookValstackMatch[n];
        var recipes = new List<HandbookValstacksRecipe>(n + 1);
        for (int i = 0; i < n; i++)
        {
            universe[i] = (ulong)i * 0x9E3779B97F4A7C15UL + 1;
            matches[i] = new HandbookValstackMatch(i, i % 7 - 3);
            recipes.Add(new HandbookValstacksRecipe("r" + i, Array.Empty<HandbookValstacksIngredient>()));
        }
        recipes.Add(new HandbookValstacksRecipe("big", new[] { new HandbookValstacksIngredient(42UL, matches) }));
        var cache = new HandbookValstacksCache(Key, universe, recipes);

        HandbookValstacksReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        Assert.True(HandbookValstacksCache.ContentEquals(cache, result.Cache));
        Assert.Equal(universe, result.Cache!.Universe);
        Assert.Equal(matches, result.Cache.Recipes[n].Ingredients[0].Matches);
        Assert.Equal(recipes.Select(r => r.Code), result.Cache.Recipes.Select(r => r.Code));
    }

    // ---- Helpers ----

    /// <summary>
    /// <paramref name="bytes"/> reads as <see cref="HandbookShardReadStatus.Corrupt"/> (to be deleted) without throwing and without allocating
    /// more than <see cref="CheapReadBytes"/>.
    /// </summary>
    private static void AssertCheaplyCorrupt(byte[] bytes)
    {
        long allocated = CorruptReadAllocation(bytes);
        Assert.True(allocated < CheapReadBytes, "the read allocated " + allocated + " bytes");
    }

    /// <summary>Reads <paramref name="bytes"/>, asserts Corrupt (to be deleted, no exception) and returns what the read allocated.</summary>
    private static long CorruptReadAllocation(byte[] bytes)
    {
        Read(bytes); // warm-up (first-call costs are not the count's)
        var input = new MemoryStream(bytes);
        long before = GC.GetAllocatedBytesForCurrentThread();
        HandbookValstacksReadResult result = HandbookValstacksFormat.Read(input, Ctx);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        AssertFailed(result, HandbookShardReadStatus.Corrupt);
        return allocated;
    }

    /// <summary>A list that only has a count: any element access throws (proves a count check runs before the elements are looked at).</summary>
    private sealed class CountOnlyList<T>(int count) : IReadOnlyList<T>
    {
        public int Count => count;
        public T this[int index] => throw new InvalidOperationException("an element was read");
        public IEnumerator<T> GetEnumerator() => throw new InvalidOperationException("the list was enumerated");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void AssertWriteRejects(HandbookValstacksCache cache)
    {
        using var ms = new MemoryStream();
        Assert.Throws<ArgumentException>(() => HandbookValstacksFormat.Write(ms, Ctx, cache));
        Assert.Equal(0, ms.Length); // nothing written, not even the header
    }

    /// <summary>The matching key and a universe of <paramref name="count"/> distinct fingerprints.</summary>
    private static void Universe(BinaryWriter w, int count)
    {
        w.Write(Key);
        w.Write(count);
        for (int i = 0; i < count; i++)
        {
            w.Write((ulong)(100 + i));
        }
    }

    /// <summary>A recipe with one ingredient whose matches are the given raw deltas (stack size 4 each).</summary>
    private static void RawRecipe(BinaryWriter w, string code, params int[] deltas)
    {
        w.Write(code);
        w.Write(1);
        w.Write(0UL);
        w.Write(deltas.Length);
        foreach (int delta in deltas)
        {
            w.Write7BitEncodedInt(delta);
            w.Write7BitEncodedInt(4);
        }
    }

    /// <summary>A valid header (context <see cref="Ctx"/>) and a hand-written gzip payload.</summary>
    private static byte[] Craft(Action<BinaryWriter> payload)
    {
        using var ms = new MemoryStream();
        ms.Write("EBHV"u8);
        ms.Write(BitConverter.GetBytes(HandbookValstacksFormat.FormatVersion));
        ms.Write(BitConverter.GetBytes(Ctx));
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var w = new BinaryWriter(gzip, new UTF8Encoding(false), leaveOpen: true))
        {
            payload(w);
        }
        return ms.ToArray();
    }

    private static byte[] Gunzip(byte[] file)
    {
        using var input = new MemoryStream(file, HandbookValstacksFormat.HeaderSize, file.Length - HandbookValstacksFormat.HeaderSize);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Serves <c>data</c>, then throws on the next read.</summary>
    private sealed class ThrowingStream(byte[] data, Func<Exception> error) : Stream
    {
        private int position;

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
