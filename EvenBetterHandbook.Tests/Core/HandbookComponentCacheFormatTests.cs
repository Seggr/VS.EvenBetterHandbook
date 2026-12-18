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
/// <see cref="HandbookComponentCacheFormat"/>: Write / Read round trip (null names and codes, the shared string table, every reference
/// kind), the payload layout, every read status (damage never throws), the format's rules on read (Corrupt) and on write
/// (<see cref="ArgumentException"/>, nothing written), the gzip trailer check, I/O errors kept, <see cref="HandbookComponentCacheFormat.IsValid"/>
/// per kind and <see cref="HandbookComponentCacheReadResult.ShouldDelete"/>.
/// </summary>
public sealed class HandbookComponentCacheFormatTests
{
    private const ulong Ctx = 0xC0FFEE0123456789UL;
    private const ulong Key = 0x1122334455667788UL;
    private const int EndMarker = 0x21444E45; // "END!"

    private static HandbookComponentRef Collectible(int index) => new(HandbookComponentRefKind.Collectible, index, null);

    private static HandbookComponentRef Output(int index, string? code) => new(HandbookComponentRefKind.Output, index, code);

    private static HandbookComponentRef Page(string? code) => new(HandbookComponentRefKind.Page, -1, code);

    private static HandbookComponentRecipe Recipe(HandbookComponentRef output, string? name, params (HandbookComponentRef, string?)[] ingredients)
        => new(output, name, ingredients);

    private static HandbookComponentRecipes Sample() => new(Key, 4, new[]
    {
        Recipe(Output(0, "item-a"), "Alpha",
            (Collectible(1), "Stick"), (HandbookComponentRef.None, "Fire"), (Page("handbook-mealrecipe-x"), "Stick"), (Output(2, null), null)),
        Recipe(Page("handbook-mealrecipe-x"), "épée ✓ 漢字 😀", (Collectible(3), "Alpha"), (Output(-1, "item-a"), "")),
        Recipe(HandbookComponentRef.None, null),
        Recipe(Output(-1, null), "Alpha"),
    });

    /// <summary>The distinct non-null strings of <see cref="Sample"/>.</summary>
    private const int SampleStrings = 7;

    private static HandbookComponentRecipes Empty(int collectibles = 0) => new(0UL, collectibles, Array.Empty<HandbookComponentRecipe>());

    private static byte[] Written(HandbookComponentRecipes cache, ulong context = Ctx)
    {
        using var ms = new MemoryStream();
        HandbookComponentCacheFormat.Write(ms, context, cache);
        return ms.ToArray();
    }

    private static HandbookComponentCacheReadResult Read(byte[] bytes, ulong context = Ctx)
        => HandbookComponentCacheFormat.Read(new MemoryStream(bytes), context);

    private static void AssertFailed(HandbookComponentCacheReadResult result, HandbookShardReadStatus status, bool shouldDelete = true)
    {
        Assert.True(result.Status == status, "expected " + status + ", got " + result.Status + " " + result.Error);
        Assert.False(result.Success);
        Assert.Null(result.Cache);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Equal(shouldDelete, result.ShouldDelete);
    }

    private static void AssertSameContent(HandbookComponentRecipes expected, HandbookComponentRecipes? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Key, actual!.Key);
        Assert.Equal(expected.CollectibleCount, actual.CollectibleCount);
        Assert.Equal(expected.Recipes.Count, actual.Recipes.Count);
        for (int r = 0; r < expected.Recipes.Count; r++)
        {
            Assert.Equal(expected.Recipes[r].Output, actual.Recipes[r].Output);
            Assert.Equal(expected.Recipes[r].OutputName, actual.Recipes[r].OutputName);
            Assert.Equal(expected.Recipes[r].Ingredients, actual.Recipes[r].Ingredients);
        }
    }

    // ---- Round trip ----

    [Fact]
    public void RoundTripKeepsEverything()
    {
        HandbookComponentRecipes cache = Sample();
        HandbookComponentCacheReadResult result = Read(Written(cache));
        Assert.Equal(HandbookShardReadStatus.Ok, result.Status);
        Assert.True(result.Success);
        Assert.False(result.ShouldDelete);
        Assert.Null(result.Error);
        AssertSameContent(cache, result.Cache);
    }

    [Fact]
    public void RoundTripKeepsNullAndEmptyApart()
    {
        HandbookComponentRecipes cache = Read(Written(Sample())).Cache!;
        Assert.Null(cache.Recipes[0].Ingredients[3].Name);
        Assert.Null(cache.Recipes[0].Ingredients[3].Ref.Code);
        Assert.Equal("", cache.Recipes[1].Ingredients[1].Name);
        Assert.Null(cache.Recipes[2].OutputName);
        Assert.Null(cache.Recipes[3].Output.Code);
        Assert.Equal("épée ✓ 漢字 😀", cache.Recipes[1].OutputName);
    }

    [Fact]
    public void RoundTripOfAnEmptyCache()
    {
        HandbookComponentCacheReadResult result = Read(Written(Empty()));
        Assert.True(result.Success, result.Error);
        Assert.Equal(0UL, result.Cache!.Key);
        Assert.Equal(0, result.Cache.CollectibleCount);
        Assert.Empty(result.Cache.Recipes);
    }

    [Fact]
    public void RoundTripOfAnEmptyIngredientList()
    {
        var cache = new HandbookComponentRecipes(Key, 1, new[] { Recipe(Collectible(0), "solo") });
        HandbookComponentCacheReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        AssertSameContent(cache, result.Cache);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    public void RoundTripOfExtremeContextHashesAndKeys(ulong value)
    {
        HandbookComponentRecipes cache = Sample() with { Key = value };
        HandbookComponentCacheReadResult result = Read(Written(cache, value), value);
        Assert.True(result.Success, result.Error);
        Assert.Equal(value, result.Cache!.Key);
    }

    [Fact]
    public void RoundTripOfCollectibleIndicesAcrossVarintBoundaries()
    {
        int[] indices = { 0, 126, 127, 128, 16_382, 16_383, 16_384, 199_999 };
        var cache = new HandbookComponentRecipes(Key, 200_000,
            indices.Select(i => Recipe(Output(i, "o" + i), "n" + i, (Collectible(i), "i" + i))).ToArray());
        HandbookComponentCacheReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        AssertSameContent(cache, result.Cache);
    }

    [Fact]
    public void RoundTripOfManyStringsAcrossVarintBoundaries()
    {
        // String indices + 1 of 1, 2 and 3 bytes.
        var cache = new HandbookComponentRecipes(Key, 1,
            Enumerable.Range(0, 20_000).Select(i => Recipe(Output(0, "code-" + i), "name-" + i)).ToArray());
        HandbookComponentCacheReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        AssertSameContent(cache, result.Cache);
    }

    [Fact]
    public void RoundTripOfACollectibleCountOfMaxCount()
    {
        var cache = new HandbookComponentRecipes(Key, HandbookComponentCacheFormat.MaxCount,
            new[] { Recipe(Collectible(HandbookComponentCacheFormat.MaxCount - 1), "last") });
        HandbookComponentCacheReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        AssertSameContent(cache, result.Cache);
    }

    [Fact]
    public void ReadBackCacheReplaysToTheSameIndex()
    {
        string?[][] table = { new[] { "item-a" }, new[] { "item-stick" }, new[] { "item-c" }, new[] { "block-log" } };
        var pages = new HashSet<string>(table.SelectMany(t => t).OfType<string>(), StringComparer.Ordinal);
        IEnumerable<string?> Lookup(int i) => (uint)i < (uint)table.Length ? table[i] : Array.Empty<string?>();
        string[] codes = pages.Append("handbook-mealrecipe-x").ToArray();

        var original = Sample().Replay(Lookup, pages.Contains);
        var replayed = Read(Written(Sample())).Cache!.Replay(Lookup, pages.Contains);
        Assert.Equal(codes.Select(c => original.Text(c)), codes.Select(c => replayed.Text(c)));
        Assert.Equal(original.PageCount, replayed.PageCount);
    }

    // ---- Layout ----

    [Fact]
    public void HeaderIsMagicVersionAndContext()
    {
        byte[] bytes = Written(Sample());
        Assert.Equal("EBHK"u8.ToArray(), bytes[..4]);
        Assert.Equal(HandbookComponentCacheFormat.FormatVersion, BitConverter.ToInt32(bytes, 4));
        Assert.Equal(Ctx, BitConverter.ToUInt64(bytes, 8));
        Assert.Equal(16, HandbookComponentCacheFormat.HeaderSize);
        Assert.Equal("components.ebhcomponents", HandbookComponentCacheFormat.FileName);
        Assert.NotEqual(HandbookValstacksFormat.FileName, HandbookComponentCacheFormat.FileName);
        Assert.NotEqual(HandbookValstacksFormat.AcaFileName, HandbookComponentCacheFormat.FileName);
    }

    [Fact]
    public void StringsAreStoredOnceInFirstSeenOrder()
    {
        byte[] payload = Gunzip(Written(Sample()));
        Assert.Equal(Key, BitConverter.ToUInt64(payload, 0));
        Assert.Equal(4, BitConverter.ToInt32(payload, 8));
        Assert.Equal(SampleStrings, BitConverter.ToInt32(payload, 12));
        using var reader = new BinaryReader(new MemoryStream(payload, 16, payload.Length - 16), Encoding.UTF8);
        string[] table = Enumerable.Range(0, SampleStrings).Select(_ => reader.ReadString()).ToArray();
        Assert.Equal(new[] { "item-a", "Alpha", "Stick", "Fire", "handbook-mealrecipe-x", "épée ✓ 漢字 😀", "" }, table);
    }

    [Fact]
    public void ReadSharesOneInstancePerTableString()
    {
        HandbookComponentRecipes cache = Read(Written(Sample())).Cache!;
        // "Stick" twice as an ingredient name, "Alpha" as output names and as an ingredient name, "item-a" as two codes.
        Assert.Same(cache.Recipes[0].Ingredients[0].Name, cache.Recipes[0].Ingredients[2].Name);
        Assert.Same(cache.Recipes[0].OutputName, cache.Recipes[1].Ingredients[0].Name);
        Assert.Same(cache.Recipes[0].OutputName, cache.Recipes[3].OutputName);
        Assert.Same(cache.Recipes[0].Output.Code, cache.Recipes[1].Ingredients[1].Ref.Code);
        Assert.Same(cache.Recipes[0].Ingredients[2].Ref.Code, cache.Recipes[1].Output.Code);
    }

    [Fact]
    public void ReferencesAreKindCollectiblePlusOneAndStringIndexPlusOne()
    {
        var cache = new HandbookComponentRecipes(Key, 2, new[] { Recipe(Output(1, "c"), null) });
        byte[] payload = Gunzip(Written(cache));
        // key 8 + collectibles 4 + string count 4 + "c" (1 + 1) + recipe count 4.
        int at = 8 + 4 + 4 + 2 + 4;
        Assert.Equal(1, BitConverter.ToInt32(payload, at - 4));
        Assert.Equal(new byte[] { (byte)HandbookComponentRefKind.Output, 2, 1, 0 }, payload[at..(at + 4)]);
        Assert.Equal(0, BitConverter.ToInt32(payload, at + 4)); // ingredient count
        Assert.Equal(EndMarker, BitConverter.ToInt32(payload, at + 8));
        Assert.Equal(at + 12, payload.Length);
    }

    [Fact]
    public void WriteLeavesTheStreamOpen()
    {
        using var ms = new MemoryStream();
        HandbookComponentCacheFormat.Write(ms, Ctx, Sample());
        Assert.True(ms.CanWrite);
        Assert.True(Read(ms.ToArray()).Success);
    }

    // ---- Header statuses ----

    [Theory]
    [InlineData("EBHV")] // a valstacks file
    [InlineData("EBHS")] // a shard file
    [InlineData("ebhk")]
    [InlineData("\0\0\0\0")]
    public void WrongMagicIsNotAShard(string magic)
    {
        byte[] bytes = Written(Sample());
        Encoding.ASCII.GetBytes(magic).CopyTo(bytes, 0);
        AssertFailed(Read(bytes), HandbookShardReadStatus.NotAShard);
    }

    [Fact]
    public void AValstacksFileIsNotAComponentCache()
    {
        var valstacks = new HandbookValstacksCache(Key, new ulong[] { 1 }, Array.Empty<HandbookValstacksRecipe>());
        using var ms = new MemoryStream();
        HandbookValstacksFormat.Write(ms, Ctx, valstacks);
        AssertFailed(Read(ms.ToArray()), HandbookShardReadStatus.NotAShard);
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
        => AssertFailed(Read(Written(Sample())[..HandbookComponentCacheFormat.HeaderSize]), HandbookShardReadStatus.Corrupt);

    // ---- Body damage ----

    [Fact]
    public void CraftedValidPayloadReads()
    {
        // Guards the crafting helpers: the layout with valid values is read.
        HandbookComponentCacheReadResult result = Read(Craft(w =>
        {
            Head(w, 3, "item-a", "Alpha");
            w.Write(1);
            RawRef(w, HandbookComponentRefKind.Output, 1, 1);
            w.Write7BitEncodedInt(2);
            w.Write(2);
            RawRef(w, HandbookComponentRefKind.Collectible, 3, 0);
            w.Write7BitEncodedInt(0);
            RawRef(w, HandbookComponentRefKind.Page, 0, 1);
            w.Write7BitEncodedInt(2);
            w.Write(EndMarker);
        }));
        Assert.True(result.Success, result.Error);
        AssertSameContent(new HandbookComponentRecipes(Key, 3, new[]
        {
            Recipe(Output(0, "item-a"), "Alpha", (Collectible(2), null), (Page("item-a"), "Alpha")),
        }), result.Cache);
    }

    [Fact]
    public void MissingEndMarkerIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            Head(w, 1);
            w.Write(0);
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void WrongEndMarkerIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            Head(w, 1);
            w.Write(0);
            w.Write(0x12345678);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void DataAfterTheEndMarkerIsCorrupt(int extra)
        => AssertFailed(Read(Craft(w =>
        {
            Head(w, 1);
            w.Write(0);
            w.Write(EndMarker);
            w.Write(new byte[extra]);
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void TruncatedBodyIsCorrupt()
    {
        byte[] bytes = Written(Sample());
        int body = bytes.Length - HandbookComponentCacheFormat.HeaderSize;
        foreach (int keep in new[] { 1, 2, 10, body / 4, body / 2, body * 3 / 4 })
        {
            AssertFailed(Read(bytes[..(HandbookComponentCacheFormat.HeaderSize + keep)]), HandbookShardReadStatus.Corrupt);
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
        byte[] bytes = Written(Empty());
        for (int cut = 1; cut < bytes.Length - HandbookComponentCacheFormat.HeaderSize; cut++)
        {
            HandbookComponentCacheReadResult result = Read(bytes[..^cut]);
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
        for (int i = 0; i < 500; i++)
        {
            byte[] bytes = (byte[])good.Clone();
            int at = random.Next(bytes.Length);
            bytes[at] ^= (byte)(1 + random.Next(255));
            HandbookComponentCacheReadResult result = Read(bytes); // must not throw
            Assert.NotEqual(HandbookShardReadStatus.IoError, result.Status);
            Assert.Equal(result.Status != HandbookShardReadStatus.Ok, result.ShouldDelete);
            Assert.Equal(result.Status == HandbookShardReadStatus.Ok, result.Cache is not null);
        }
    }

    [Fact]
    public void FlippedAndCutBytesNeverThrow()
    {
        byte[] good = Written(Sample());
        var random = new Random(8765);
        for (int i = 0; i < 300; i++)
        {
            byte[] bytes = good[..(1 + random.Next(good.Length))];
            for (int flips = random.Next(4); flips > 0; flips--)
            {
                bytes[random.Next(bytes.Length)] ^= (byte)(1 + random.Next(255));
            }
            HandbookComponentCacheReadResult result = Read(bytes); // must not throw
            Assert.NotEqual(HandbookShardReadStatus.IoError, result.Status);
            Assert.Equal(result.Status != HandbookShardReadStatus.Ok, result.ShouldDelete);
        }
    }

    // ---- Format rules on read ----

    [Theory]
    [InlineData(-1)]
    [InlineData(HandbookComponentCacheFormat.MaxCount + 1)]
    [InlineData(int.MinValue)]
    public void BadCollectibleCountIsCorrupt(int count)
        => AssertFailed(Read(Craft(w =>
        {
            w.Write(Key);
            w.Write(count);
            w.Write(0);
            w.Write(0);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(-1)]
    [InlineData(HandbookComponentCacheFormat.MaxCount + 1)]
    [InlineData(int.MinValue)]
    public void BadStringCountIsCorrupt(int count)
        => AssertFailed(Read(Craft(w =>
        {
            w.Write(Key);
            w.Write(1);
            w.Write(count);
            w.Write(0);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void FewerStringsThanCountedIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            w.Write(Key);
            w.Write(1);
            w.Write(3);
            w.Write("a");
            w.Write("b");
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void InvalidUtf8StringIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            w.Write(Key);
            w.Write(1);
            w.Write(1);
            w.Write7BitEncodedInt(2);
            w.Write(new byte[] { 0xFF, 0xFE });
            w.Write(0);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(-1)]
    [InlineData(HandbookComponentCacheFormat.MaxCount + 1)]
    [InlineData(int.MinValue)]
    public void BadRecipeCountIsCorrupt(int count)
        => AssertFailed(Read(Craft(w =>
        {
            Head(w, 1);
            w.Write(count);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Fact]
    public void FewerRecipesThanCountedIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            Head(w, 1, "a");
            w.Write(2);
            RawRef(w, HandbookComponentRefKind.Collectible, 1, 0);
            w.Write7BitEncodedInt(1);
            w.Write(0);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(-1)]
    [InlineData(HandbookComponentCacheFormat.MaxCount + 1)]
    [InlineData(int.MinValue)]
    public void BadIngredientCountIsCorrupt(int count)
        => AssertFailed(Read(Craft(w =>
        {
            Head(w, 1);
            w.Write(1);
            RawRef(w, HandbookComponentRefKind.Collectible, 1, 0);
            w.Write7BitEncodedInt(0);
            w.Write(count);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(4)] // = string count + 1
    [InlineData(100)]
    [InlineData(int.MaxValue)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void StringIndexOutOfRangeIsCorrupt(int index)
    {
        // As the output's name, an ingredient's name, the output's code and an ingredient's code.
        AssertFailed(Read(OneRecipe(output: (HandbookComponentRefKind.Output, 1, 0), outputName: index)), HandbookShardReadStatus.Corrupt);
        AssertFailed(Read(OneRecipe(ingredientName: index)), HandbookShardReadStatus.Corrupt);
        AssertFailed(Read(OneRecipe(output: (HandbookComponentRefKind.Output, 1, index))), HandbookShardReadStatus.Corrupt);
        AssertFailed(Read(OneRecipe(ingredient: (HandbookComponentRefKind.Output, 1, index))), HandbookShardReadStatus.Corrupt);
    }

    [Fact]
    public void LastStringIndexIsInRange()
    {
        // Index + 1 = string count: the last string (the empty one).
        HandbookComponentCacheReadResult result = Read(OneRecipe(output: (HandbookComponentRefKind.Output, 1, 3), outputName: 3));
        Assert.True(result.Success, result.Error);
        Assert.Equal("", result.Cache!.Recipes[0].OutputName);
        Assert.Equal("", result.Cache.Recipes[0].Output.Code);
    }

    [Theory]
    [InlineData(4)] // collectible 3 = collectible count
    [InlineData(1000)]
    [InlineData(int.MaxValue)]
    [InlineData(-1)] // collectible -2
    [InlineData(int.MinValue)]
    public void CollectibleOutOfRangeIsCorrupt(int collectiblePlusOne)
    {
        AssertFailed(Read(OneRecipe(output: (HandbookComponentRefKind.Collectible, collectiblePlusOne, 0))), HandbookShardReadStatus.Corrupt);
        AssertFailed(Read(OneRecipe(output: (HandbookComponentRefKind.Output, collectiblePlusOne, 1))), HandbookShardReadStatus.Corrupt);
        AssertFailed(Read(OneRecipe(ingredient: (HandbookComponentRefKind.Collectible, collectiblePlusOne, 0))), HandbookShardReadStatus.Corrupt);
    }

    [Fact]
    public void LastCollectibleIsInRange()
    {
        HandbookComponentCacheReadResult result = Read(OneRecipe(output: (HandbookComponentRefKind.Collectible, 3, 0)));
        Assert.True(result.Success, result.Error);
        Assert.Equal(Collectible(2), result.Cache!.Recipes[0].Output);
    }

    [Fact]
    public void ACollectibleIndexWithNoCollectiblesIsCorrupt()
        => AssertFailed(Read(Craft(w =>
        {
            Head(w, 0);
            w.Write(1);
            RawRef(w, HandbookComponentRefKind.Output, 1, 0);
            w.Write7BitEncodedInt(0);
            w.Write(0);
            w.Write(EndMarker);
        })), HandbookShardReadStatus.Corrupt);

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(128)]
    [InlineData(255)]
    public void UnknownKindIsCorrupt(int kind)
    {
        AssertFailed(Read(OneRecipe(output: ((HandbookComponentRefKind)(byte)kind, 0, 0))), HandbookShardReadStatus.Corrupt);
        AssertFailed(Read(OneRecipe(ingredient: ((HandbookComponentRefKind)(byte)kind, 0, 0))), HandbookShardReadStatus.Corrupt);
    }

    [Theory]
    [InlineData(HandbookComponentRefKind.Page, 1, 1)] // a page reference with a collectible
    [InlineData(HandbookComponentRefKind.Page, 0, 0)] // a page reference without a code
    [InlineData(HandbookComponentRefKind.Page, 0, 3)] // a page reference with an empty code
    [InlineData(HandbookComponentRefKind.None, 1, 0)] // no page, but a collectible
    [InlineData(HandbookComponentRefKind.Collectible, 0, 0)] // a collectible reference without a collectible
    public void ReferenceBreakingTheRulesIsCorrupt(HandbookComponentRefKind kind, int collectiblePlusOne, int code)
    {
        AssertFailed(Read(OneRecipe(output: (kind, collectiblePlusOne, code))), HandbookShardReadStatus.Corrupt);
        AssertFailed(Read(OneRecipe(ingredient: (kind, collectiblePlusOne, code))), HandbookShardReadStatus.Corrupt);
    }

    [Theory]
    [InlineData(HandbookComponentRefKind.None, 0, 0)]
    [InlineData(HandbookComponentRefKind.None, 0, 1)] // a code on a None reference is kept (and ignored by Pages)
    [InlineData(HandbookComponentRefKind.Collectible, 1, 0)]
    [InlineData(HandbookComponentRefKind.Output, 0, 0)]
    [InlineData(HandbookComponentRefKind.Output, 0, 3)]
    [InlineData(HandbookComponentRefKind.Output, 3, 1)]
    [InlineData(HandbookComponentRefKind.Page, 0, 1)]
    public void ReferenceFollowingTheRulesReads(HandbookComponentRefKind kind, int collectiblePlusOne, int code)
    {
        HandbookComponentCacheReadResult result = Read(OneRecipe(output: (kind, collectiblePlusOne, code), ingredient: (kind, collectiblePlusOne, code)));
        Assert.True(result.Success, result.Error);
        string?[] strings = { null, "a", "b", "" };
        var expected = new HandbookComponentRef(kind, collectiblePlusOne - 1, strings[code]);
        Assert.Equal(expected, result.Cache!.Recipes[0].Output);
        Assert.Equal(expected, result.Cache.Recipes[0].Ingredients[0].Ref);
    }

    // ---- IsValid ----

    [Theory]
    [InlineData(HandbookComponentRefKind.None, -1, null, 0, true)]
    [InlineData(HandbookComponentRefKind.None, -1, "x", 1, true)]
    [InlineData(HandbookComponentRefKind.None, 0, null, 1, false)]
    [InlineData(HandbookComponentRefKind.Collectible, 0, null, 1, true)]
    [InlineData(HandbookComponentRefKind.Collectible, 4, "x", 5, true)]
    [InlineData(HandbookComponentRefKind.Collectible, -1, null, 1, false)]
    [InlineData(HandbookComponentRefKind.Collectible, 1, null, 1, false)]
    [InlineData(HandbookComponentRefKind.Collectible, 0, null, 0, false)]
    [InlineData(HandbookComponentRefKind.Output, -1, null, 0, true)]
    [InlineData(HandbookComponentRefKind.Output, -1, "x", 0, true)]
    [InlineData(HandbookComponentRefKind.Output, 0, "", 1, true)]
    [InlineData(HandbookComponentRefKind.Output, 2, "x", 3, true)]
    [InlineData(HandbookComponentRefKind.Output, 3, "x", 3, false)]
    [InlineData(HandbookComponentRefKind.Output, -2, null, 3, false)]
    [InlineData(HandbookComponentRefKind.Output, int.MinValue, null, 3, false)]
    [InlineData(HandbookComponentRefKind.Page, -1, "p", 0, true)]
    [InlineData(HandbookComponentRefKind.Page, -1, null, 1, false)]
    [InlineData(HandbookComponentRefKind.Page, -1, "", 1, false)]
    [InlineData(HandbookComponentRefKind.Page, 0, "p", 1, false)]
    [InlineData((HandbookComponentRefKind)4, -1, "p", 1, false)]
    [InlineData((HandbookComponentRefKind)255, 0, "p", 1, false)]
    public void IsValidPerKind(HandbookComponentRefKind kind, int collectible, string? code, int collectibles, bool expected)
        => Assert.Equal(expected, HandbookComponentCacheFormat.IsValid(new HandbookComponentRef(kind, collectible, code), collectibles));

    [Fact]
    public void TheNoneReferenceIsValidWithoutCollectibles()
        => Assert.True(HandbookComponentCacheFormat.IsValid(HandbookComponentRef.None, 0));

    // ---- Format rules on write ----

    [Fact]
    public void WriteRejectsANullRecipeList()
        => AssertWriteRejects(new HandbookComponentRecipes(Key, 1, null!));

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void WriteRejectsANegativeCollectibleCount(int count)
        => AssertWriteRejects(new HandbookComponentRecipes(Key, count, Array.Empty<HandbookComponentRecipe>()));

    [Fact]
    public void WriteRejectsANullRecipe()
        => AssertWriteRejects(new HandbookComponentRecipes(Key, 1, new HandbookComponentRecipe[] { Recipe(Collectible(0), "a"), null! }));

    [Fact]
    public void WriteRejectsANullIngredientList()
        => AssertWriteRejects(new HandbookComponentRecipes(Key, 1, new[] { new HandbookComponentRecipe(Collectible(0), "a", null!) }));

    /// <summary>References that break the rules over a table of 2 collectibles: kind (as int), collectible, code.</summary>
    public static TheoryData<int, int, string?> InvalidRefs => new()
    {
        { 4, -1, null }, // unknown kind
        { 255, 0, "p" },
        { (int)HandbookComponentRefKind.Collectible, 2, null }, // = collectible count
        { (int)HandbookComponentRefKind.Collectible, -1, null },
        { (int)HandbookComponentRefKind.Output, 2, "o" },
        { (int)HandbookComponentRefKind.Output, -2, "o" },
        { (int)HandbookComponentRefKind.Page, 0, "p" }, // a collectible on a page reference
        { (int)HandbookComponentRefKind.Page, -1, null },
        { (int)HandbookComponentRefKind.Page, -1, "" },
        { (int)HandbookComponentRefKind.None, 0, null }, // a collectible on a None reference
    };

    [Theory]
    [MemberData(nameof(InvalidRefs))]
    public void WriteRejectsAnInvalidOutputReference(int kind, int collectible, string? code)
    {
        var reference = new HandbookComponentRef((HandbookComponentRefKind)(byte)kind, collectible, code);
        AssertWriteRejects(new HandbookComponentRecipes(Key, 2, new[] { Recipe(Collectible(0), "ok"), Recipe(reference, "bad") }));
    }

    [Theory]
    [MemberData(nameof(InvalidRefs))]
    public void WriteRejectsAnInvalidIngredientReference(int kind, int collectible, string? code)
    {
        var reference = new HandbookComponentRef((HandbookComponentRefKind)(byte)kind, collectible, code);
        AssertWriteRejects(new HandbookComponentRecipes(Key, 2, new[] { Recipe(Collectible(0), "ok", (Collectible(1), "fine"), (reference, "bad")) }));
    }

    [Fact]
    public void WriteRejectsLoneSurrogates()
    {
        foreach (string text in new[] { "\uD800", "a\uD800", "a\uD800b", "\uDC00", "a\uDC00b", "\uDC00\uD800" })
        {
            AssertWriteRejects(new HandbookComponentRecipes(Key, 1, new[] { Recipe(Output(0, text), "ok") }));
            AssertWriteRejects(new HandbookComponentRecipes(Key, 1, new[] { Recipe(Collectible(0), text) }));
            AssertWriteRejects(new HandbookComponentRecipes(Key, 1, new[] { Recipe(Collectible(0), "ok", (Page(text), "ok")) }));
            AssertWriteRejects(new HandbookComponentRecipes(Key, 1, new[] { Recipe(Collectible(0), "ok", (Collectible(0), text)) }));
            // Also in a later recipe, after valid ones.
            AssertWriteRejects(new HandbookComponentRecipes(Key, 1, new[] { Recipe(Collectible(0), "ok"), Recipe(Page("p"), "ok", (HandbookComponentRef.None, text)) }));
        }
    }

    [Fact]
    public void WriteAcceptsSurrogatePairs()
    {
        var cache = new HandbookComponentRecipes(Key, 1, new[] { Recipe(Output(0, "a😀"), "😀", (Page("𐀀"), "x😀y")) });
        HandbookComponentCacheReadResult result = Read(Written(cache));
        Assert.True(result.Success, result.Error);
        AssertSameContent(cache, result.Cache);
    }

    [Fact]
    public void WriteRejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookComponentCacheFormat.Write(null!, Ctx, Sample()));
        Assert.Throws<ArgumentNullException>(() => HandbookComponentCacheFormat.Write(new MemoryStream(), Ctx, null!));
    }

    [Fact]
    public void ReadRejectsNullInput() => Assert.Throws<ArgumentNullException>(() => HandbookComponentCacheFormat.Read(null!, Ctx));

    // ---- I/O errors and ShouldDelete ----

    [Fact]
    public void ThrowingStreamIsIoErrorAndKept()
    {
        AssertFailed(HandbookComponentCacheFormat.Read(new ThrowingStream(Array.Empty<byte>(), () => new IOException("disk")), Ctx),
            HandbookShardReadStatus.IoError, shouldDelete: false);

        byte[] bytes = Written(Sample());
        AssertFailed(HandbookComponentCacheFormat.Read(
                new ThrowingStream(bytes[..(HandbookComponentCacheFormat.HeaderSize + 4)], () => new IOException("sharing violation")), Ctx),
            HandbookShardReadStatus.IoError, shouldDelete: false);
    }

    [Fact]
    public void AccessDeniedIsIoError()
        => AssertFailed(HandbookComponentCacheFormat.Read(new ThrowingStream(Array.Empty<byte>(), () => new UnauthorizedAccessException()), Ctx),
            HandbookShardReadStatus.IoError, shouldDelete: false);

    [Fact]
    public void DisposedStreamIsIoError()
    {
        var ms = new MemoryStream(Written(Sample()));
        ms.Dispose();
        AssertFailed(HandbookComponentCacheFormat.Read(ms, Ctx), HandbookShardReadStatus.IoError, shouldDelete: false);
    }

    [Fact]
    public void StreamEndOfStreamExceptionIsCorrupt()
        => AssertFailed(HandbookComponentCacheFormat.Read(new ThrowingStream(Array.Empty<byte>(), () => new EndOfStreamException()), Ctx),
            HandbookShardReadStatus.Corrupt);

    [Fact]
    public void ShouldDeleteForEveryFailureButIoError()
    {
        foreach (HandbookShardReadStatus status in Enum.GetValues<HandbookShardReadStatus>())
        {
            var result = new HandbookComponentCacheReadResult(status, null, "x");
            Assert.Equal(status is not (HandbookShardReadStatus.Ok or HandbookShardReadStatus.IoError), result.ShouldDelete);
            Assert.False(result.Success);
        }
        Assert.True(new HandbookComponentCacheReadResult(HandbookShardReadStatus.Ok, Empty(), null).Success);
    }

    // ---- Size limits ----

    /// <summary>The most a damaged count may make one <see cref="HandbookComponentCacheFormat.Read"/> allocate.</summary>
    private const long CheapReadBytes = 10L * 1024 * 1024;

    [Fact]
    public void FormatVersionIsStillOne()
    {
        // The size limits changed no layout: files written before them still read.
        int version = HandbookComponentCacheFormat.FormatVersion;
        Assert.Equal(1, version);
    }

    [Fact]
    public void WriteRejectsACollectibleCountAboveMaxCount()
        => AssertWriteRejects(new HandbookComponentRecipes(Key, HandbookComponentCacheFormat.MaxCount + 1, Array.Empty<HandbookComponentRecipe>()));

    [Fact]
    public void WriteRejectsARecipeCountAboveMaxCountBeforeLookingAtTheRecipes()
        // The list throws on any element access: the count check must run first.
        => AssertWriteRejects(new HandbookComponentRecipes(Key, 1,
            new CountOnlyList<HandbookComponentRecipe>(HandbookComponentCacheFormat.MaxCount + 1)));

    [Fact]
    public void WriteRejectsAnIngredientCountAboveMaxCountBeforeLookingAtTheIngredients()
        => AssertWriteRejects(new HandbookComponentRecipes(Key, 1, new[]
        {
            new HandbookComponentRecipe(Collectible(0), "a",
                new CountOnlyList<(HandbookComponentRef Ref, string? Name)>(HandbookComponentCacheFormat.MaxCount + 1)),
        }));

    // A cache with more than MaxCount distinct strings is not tested: it needs 8M+ distinct strings (too heavy for a unit test).

    [Fact]
    public void AHugeStringCountWithNoStringsIsCheaplyCorrupt()
        => AssertCheaplyCorrupt(Craft(w =>
        {
            w.Write(Key);
            w.Write(1);
            w.Write(HandbookComponentCacheFormat.MaxCount);
        }));

    [Fact]
    public void AHugeRecipeCountWithNoRecipesIsCheaplyCorrupt()
        => AssertCheaplyCorrupt(Craft(w =>
        {
            Head(w, 1);
            w.Write(HandbookComponentCacheFormat.MaxCount);
        }));

    [Fact]
    public void AHugeIngredientCountWithNoIngredientsIsCheaplyCorrupt()
        => AssertCheaplyCorrupt(Craft(w =>
        {
            Head(w, 1);
            w.Write(1);
            RawRef(w, HandbookComponentRefKind.Collectible, 1, 0);
            w.Write7BitEncodedInt(0);
            w.Write(HandbookComponentCacheFormat.MaxCount);
        }));

    [Fact]
    public void RoundTripOfMoreThan65536StringsRecipesAndIngredients()
    {
        const int n = 70_000;
        var recipes = new List<HandbookComponentRecipe>(n + 1);
        for (int i = 0; i < n; i++)
        {
            recipes.Add(Recipe(Output(i, "o" + i), "n" + i));
        }
        var ingredients = new (HandbookComponentRef, string?)[n];
        for (int i = 0; i < n; i++)
        {
            ingredients[i] = (Collectible(n - 1 - i), "i" + i);
        }
        recipes.Add(new HandbookComponentRecipe(HandbookComponentRef.None, "big", ingredients));
        var cache = new HandbookComponentRecipes(Key, n, recipes);

        byte[] bytes = Written(cache);
        Assert.Equal(3 * n + 1, BitConverter.ToInt32(Gunzip(bytes), 12)); // the string table really is that large
        HandbookComponentCacheReadResult result = Read(bytes);
        Assert.True(result.Success, result.Error);
        AssertSameContent(cache, result.Cache);
        Assert.Equal(n, result.Cache!.Recipes[n].Ingredients.Count);
    }

    // ---- Helpers ----

    /// <summary>
    /// <paramref name="bytes"/> reads as <see cref="HandbookShardReadStatus.Corrupt"/> (to be deleted) without throwing and without allocating
    /// more than <see cref="CheapReadBytes"/>.
    /// </summary>
    private static void AssertCheaplyCorrupt(byte[] bytes)
    {
        Read(bytes); // warm-up (first-call costs are not the count's)
        var input = new MemoryStream(bytes);
        long before = GC.GetAllocatedBytesForCurrentThread();
        HandbookComponentCacheReadResult result = HandbookComponentCacheFormat.Read(input, Ctx);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        AssertFailed(result, HandbookShardReadStatus.Corrupt);
        Assert.True(allocated < CheapReadBytes, "the read allocated " + allocated + " bytes");
    }

    /// <summary>A list that only has a count: any element access throws (proves a count check runs before the elements are looked at).</summary>
    private sealed class CountOnlyList<T>(int count) : IReadOnlyList<T>
    {
        public int Count => count;
        public T this[int index] => throw new InvalidOperationException("an element was read");
        public IEnumerator<T> GetEnumerator() => throw new InvalidOperationException("the list was enumerated");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void AssertWriteRejects(HandbookComponentRecipes cache)
    {
        using var ms = new MemoryStream();
        Assert.Throws<ArgumentException>(() => HandbookComponentCacheFormat.Write(ms, Ctx, cache));
        Assert.Equal(0, ms.Length); // nothing written, not even the header
    }

    /// <summary>The key, the collectible count and the string table.</summary>
    private static void Head(BinaryWriter w, int collectibles, params string[] strings)
    {
        w.Write(Key);
        w.Write(collectibles);
        w.Write(strings.Length);
        foreach (string text in strings)
        {
            w.Write(text);
        }
    }

    /// <summary>A reference as stored: kind, collectible index + 1, code string index + 1 (both raw, 7-bit encoded).</summary>
    private static void RawRef(BinaryWriter w, HandbookComponentRefKind kind, int collectiblePlusOne, int codeIndex)
    {
        w.Write((byte)kind);
        w.Write7BitEncodedInt(collectiblePlusOne);
        w.Write7BitEncodedInt(codeIndex);
    }

    /// <summary>
    /// One recipe with one ingredient over 3 collectibles and the strings "a", "b", "" (indices 1-3) with the given raw values; by default a
    /// valid file (Output of collectible 0 named "a", from a Collectible 0 named "b").
    /// </summary>
    private static byte[] OneRecipe((HandbookComponentRefKind Kind, int CollectiblePlusOne, int Code)? output = null, int outputName = 1,
        (HandbookComponentRefKind Kind, int CollectiblePlusOne, int Code)? ingredient = null, int ingredientName = 2)
    {
        var o = output ?? (HandbookComponentRefKind.Output, 1, 0);
        var i = ingredient ?? (HandbookComponentRefKind.Collectible, 1, 0);
        return Craft(w =>
        {
            Head(w, 3, "a", "b", "");
            w.Write(1);
            RawRef(w, o.Kind, o.CollectiblePlusOne, o.Code);
            w.Write7BitEncodedInt(outputName);
            w.Write(1);
            RawRef(w, i.Kind, i.CollectiblePlusOne, i.Code);
            w.Write7BitEncodedInt(ingredientName);
            w.Write(EndMarker);
        });
    }

    [Fact]
    public void OneRecipeDefaultIsValid()
    {
        // Guards the OneRecipe helper: its defaults read.
        HandbookComponentCacheReadResult result = Read(OneRecipe());
        Assert.True(result.Success, result.Error);
        AssertSameContent(new HandbookComponentRecipes(Key, 3, new[] { Recipe(Output(0, null), "a", (Collectible(0), "b")) }), result.Cache);
    }

    /// <summary>A valid header (context <see cref="Ctx"/>) and a hand-written gzip payload.</summary>
    private static byte[] Craft(Action<BinaryWriter> payload)
    {
        using var ms = new MemoryStream();
        ms.Write("EBHK"u8);
        ms.Write(BitConverter.GetBytes(HandbookComponentCacheFormat.FormatVersion));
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
        using var input = new MemoryStream(file, HandbookComponentCacheFormat.HeaderSize, file.Length - HandbookComponentCacheFormat.HeaderSize);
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
