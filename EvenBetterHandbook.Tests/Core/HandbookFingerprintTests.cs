using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookFingerprint"/> (canonical encoding pinned to constants, type tags, string splits, null vs "", canonical -0 and NaN,
/// unordered sets and sorted pairs, GetHash non-destructive, Reset, Of, ToHex / IsHex) and <see cref="HandbookLangHashes"/>.
/// </summary>
public sealed class HandbookFingerprintTests
{
    private static ulong Hash(Action<HandbookFingerprint> add)
    {
        var fingerprint = new HandbookFingerprint();
        add(fingerprint);
        return fingerprint.GetHash();
    }

    // ---- Pinned values: the encoding must never drift between runs, processes or versions (the cache depends on it). ----

    [Fact]
    public void NothingAddedIsTheXxHashOfNothing()
        => Assert.Equal(0xef46db3751d8e999UL, new HandbookFingerprint().GetHash());

    [Theory]
    [InlineData(null, 0x8a4127811b21e730UL)]
    [InlineData("", 0x7cd3239ea57d282cUL)]
    [InlineData("ab", 0x5453318d3b610b99UL)]
    public void OfIsPinned(string? value, ulong expected) => Assert.Equal(expected, HandbookFingerprint.Of(value));

    [Fact]
    public void StringEncodingIsTagLengthAndUtf16LittleEndian()
        => Assert.Equal(HandbookXxHash64.Hash(new byte[] { 0x02, 2, 0, 0, 0, (byte)'a', 0, (byte)'b', 0 }), HandbookFingerprint.Of("ab"));

    [Fact]
    public void IntIsPinned() => Assert.Equal(0x06e5173a244ad294UL, Hash(f => f.Add(1)));

    [Fact]
    public void ChainOfEveryKindIsPinned()
    {
        ulong hash = new HandbookFingerprint()
            .Add("x")
            .Add(true)
            .Add(42L)
            .Add(1.5d)
            .Add(0.25f)
            .Add(0xDEADBEEFUL)
            .AddUnordered(new ulong[] { 2, 1 })
            .AddSortedPairs(new[] { new KeyValuePair<string, string?>("k", "v"), new KeyValuePair<string, string?>("a", null) })
            .AddBytes(new byte[] { 1, 2, 3 })
            .Add(-7)
            .GetHash();
        byte[] expectedEncoding =
        {
            2, 1, 0, 0, 0, 0x78, 0,
            3, 1,
            5, 0x2A, 0, 0, 0, 0, 0, 0, 0,
            6, 0, 0, 0, 0, 0, 0, 0xF8, 0x3F,
            7, 0, 0, 0x80, 0x3E,
            8, 0xEF, 0xBE, 0xAD, 0xDE, 0, 0, 0, 0,
            9, 2, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0,
            0x0A, 2, 0, 0, 0, 2, 1, 0, 0, 0, 0x61, 0, 1, 2, 1, 0, 0, 0, 0x6B, 0, 2, 1, 0, 0, 0, 0x76, 0,
            0x0B, 3, 0, 0, 0, 1, 2, 3,
            4, 0xF9, 0xFF, 0xFF, 0xFF,
        };
        Assert.Equal(HandbookXxHash64.Hash(expectedEncoding), hash);
        Assert.Equal(0xa7c23a3811421076UL, hash);
    }

    // ---- Distinctness ----

    [Fact]
    public void NullDiffersFromEmpty() => Assert.NotEqual(HandbookFingerprint.Of(null), HandbookFingerprint.Of(""));

    [Fact]
    public void StringSplitsDiffer()
    {
        Assert.NotEqual(Hash(f => f.Add("ab").Add("c")), Hash(f => f.Add("a").Add("bc")));
        Assert.NotEqual(Hash(f => f.Add("abc")), Hash(f => f.Add("ab").Add("c")));
        Assert.NotEqual(Hash(f => f.Add("").Add("a")), Hash(f => f.Add("a").Add("")));
    }

    [Fact]
    public void TypeTagsKeepEqualLookingValuesApart()
    {
        var hashes = new[]
        {
            Hash(f => f.Add(0)),
            Hash(f => f.Add(0L)),
            Hash(f => f.Add(false)),
            Hash(f => f.Add(0f)),
            Hash(f => f.Add(0d)),
            Hash(f => f.Add(0UL)),
            Hash(f => f.Add("")),
            Hash(f => f.Add((string?)null)),
            Hash(f => f.AddBytes(ReadOnlySpan<byte>.Empty)),
            Hash(f => f.AddUnordered(null)),
            Hash(f => f.AddSortedPairs(null)),
        };
        Assert.Equal(hashes.Length, new HashSet<ulong>(hashes).Count);
        Assert.NotEqual(Hash(f => f.Add(1)), Hash(f => f.Add(1L)));
        Assert.NotEqual(Hash(f => f.Add(1)), Hash(f => f.Add(true)));
        Assert.NotEqual(Hash(f => f.Add(1.5f)), Hash(f => f.Add(1.5d)));
    }

    [Fact]
    public void LongAndUlongWithTheSameBitsDiffer() => Assert.NotEqual(Hash(f => f.Add(5L)), Hash(f => f.Add(5UL)));

    [Fact]
    public void StringAndBytesWithTheSameContentDiffer()
        => Assert.NotEqual(Hash(f => f.Add("a")), Hash(f => f.AddBytes(new byte[] { (byte)'a', 0 })));

    [Fact]
    public void BytesAreLengthPrefixed()
    {
        Assert.NotEqual(Hash(f => f.AddBytes(new byte[] { 1, 2 }).AddBytes(new byte[] { 3 })),
            Hash(f => f.AddBytes(new byte[] { 1 }).AddBytes(new byte[] { 2, 3 })));
        Assert.NotEqual(Hash(f => f.AddBytes(new byte[] { 1 })), Hash(f => f.AddBytes(new byte[] { 2 })));
    }

    [Fact]
    public void LoneSurrogatesAreKeptExactly()
        => Assert.NotEqual(HandbookFingerprint.Of("\uD800"), HandbookFingerprint.Of("\uDC00"));

    // ---- Canonical floating point ----

    [Fact]
    public void NegativeZeroEqualsZero()
    {
        Assert.Equal(Hash(f => f.Add(0d)), Hash(f => f.Add(-0d)));
        Assert.Equal(Hash(f => f.Add(0f)), Hash(f => f.Add(-0f)));
    }

    [Fact]
    public void EveryNaNIsEqual()
    {
        double otherDoubleNaN = BitConverter.UInt64BitsToDouble(0xFFF0000000000123UL);
        float otherFloatNaN = BitConverter.UInt32BitsToSingle(0xFF800123U);
        Assert.True(double.IsNaN(otherDoubleNaN));
        Assert.True(float.IsNaN(otherFloatNaN));
        Assert.Equal(Hash(f => f.Add(double.NaN)), Hash(f => f.Add(otherDoubleNaN)));
        Assert.Equal(Hash(f => f.Add(double.NaN)), Hash(f => f.Add(-double.NaN)));
        Assert.Equal(Hash(f => f.Add(float.NaN)), Hash(f => f.Add(otherFloatNaN)));
        Assert.Equal(Hash(f => f.Add(float.NaN)), Hash(f => f.Add(-float.NaN)));
    }

    [Fact]
    public void InfinitiesKeepTheirSign()
    {
        Assert.NotEqual(Hash(f => f.Add(double.PositiveInfinity)), Hash(f => f.Add(double.NegativeInfinity)));
        Assert.NotEqual(Hash(f => f.Add(float.PositiveInfinity)), Hash(f => f.Add(float.NegativeInfinity)));
        Assert.NotEqual(Hash(f => f.Add(double.PositiveInfinity)), Hash(f => f.Add(double.NaN)));
    }

    [Fact]
    public void DistinctNumbersDiffer()
    {
        Assert.NotEqual(Hash(f => f.Add(1.0)), Hash(f => f.Add(1.0000000000000002)));
        Assert.NotEqual(Hash(f => f.Add(int.MinValue)), Hash(f => f.Add(int.MaxValue)));
    }

    // ---- Unordered sets ----

    [Fact]
    public void AddUnorderedIgnoresOrder()
        => Assert.Equal(Hash(f => f.AddUnordered(new ulong[] { 3, 1, 2, ulong.MaxValue })),
            Hash(f => f.AddUnordered(new ulong[] { ulong.MaxValue, 2, 1, 3 })));

    [Fact]
    public void AddUnorderedCountsDuplicates()
    {
        Assert.NotEqual(Hash(f => f.AddUnordered(new ulong[] { 1 })), Hash(f => f.AddUnordered(new ulong[] { 1, 1 })));
        Assert.Equal(Hash(f => f.AddUnordered(new ulong[] { 1, 2, 1 })), Hash(f => f.AddUnordered(new ulong[] { 1, 1, 2 })));
    }

    [Fact]
    public void AddUnorderedNullEqualsEmpty()
        => Assert.Equal(Hash(f => f.AddUnordered(null)), Hash(f => f.AddUnordered(Array.Empty<ulong>())));

    [Fact]
    public void AddUnorderedIsCountPrefixed()
        => Assert.NotEqual(Hash(f => f.AddUnordered(new ulong[] { 1, 2 }).AddUnordered(new ulong[] { 3 })),
            Hash(f => f.AddUnordered(new ulong[] { 1 }).AddUnordered(new ulong[] { 2, 3 })));

    // ---- Sorted pairs ----

    private static KeyValuePair<string, string?> P(string key, string? value) => new(key, value);

    [Fact]
    public void AddSortedPairsIgnoresOrder()
        => Assert.Equal(Hash(f => f.AddSortedPairs(new[] { P("b", "2"), P("a", "1"), P("a", "0"), P("c", null) })),
            Hash(f => f.AddSortedPairs(new[] { P("c", null), P("a", "0"), P("a", "1"), P("b", "2") })));

    [Fact]
    public void AddSortedPairsNullValueDiffersFromEmpty()
        => Assert.NotEqual(Hash(f => f.AddSortedPairs(new[] { P("a", null) })), Hash(f => f.AddSortedPairs(new[] { P("a", "") })));

    [Fact]
    public void AddSortedPairsKeepsDuplicateKeys()
    {
        Assert.NotEqual(Hash(f => f.AddSortedPairs(new[] { P("a", "1") })), Hash(f => f.AddSortedPairs(new[] { P("a", "1"), P("a", "1") })));
        Assert.NotEqual(Hash(f => f.AddSortedPairs(new[] { P("a", "1") })), Hash(f => f.AddSortedPairs(new[] { P("a", "1"), P("a", "2") })));
    }

    [Fact]
    public void AddSortedPairsNullEqualsEmpty()
        => Assert.Equal(Hash(f => f.AddSortedPairs(null)), Hash(f => f.AddSortedPairs(Array.Empty<KeyValuePair<string, string?>>())));

    [Fact]
    public void AddSortedPairsKeyAndValueAreNotInterchangeable()
        => Assert.NotEqual(Hash(f => f.AddSortedPairs(new[] { P("a", "b") })), Hash(f => f.AddSortedPairs(new[] { P("b", "a") })));

    [Fact]
    public void AddSortedPairsIsOrdinal()
        => Assert.NotEqual(Hash(f => f.AddSortedPairs(new[] { P("A", "1") })), Hash(f => f.AddSortedPairs(new[] { P("a", "1") })));

    // ---- State ----

    [Fact]
    public void GetHashIsNonDestructive()
    {
        var fingerprint = new HandbookFingerprint().Add("a");
        ulong first = fingerprint.GetHash();
        Assert.Equal(first, fingerprint.GetHash());
        fingerprint.Add("b");
        Assert.Equal(Hash(f => f.Add("a").Add("b")), fingerprint.GetHash());
    }

    [Fact]
    public void ResetForgetsEverything()
    {
        var fingerprint = new HandbookFingerprint().Add("a").Add(1);
        fingerprint.Reset();
        Assert.Equal(new HandbookFingerprint().GetHash(), fingerprint.GetHash());
        fingerprint.Add("ab");
        Assert.Equal(HandbookFingerprint.Of("ab"), fingerprint.GetHash());
    }

    [Fact]
    public void AddReturnsTheSameInstance()
    {
        var fingerprint = new HandbookFingerprint();
        Assert.Same(fingerprint, fingerprint.Add("a"));
        Assert.Same(fingerprint, fingerprint.Add(1));
        Assert.Same(fingerprint, fingerprint.AddBytes(new byte[1]));
        Assert.Same(fingerprint, fingerprint.AddUnordered(null));
        Assert.Same(fingerprint, fingerprint.AddSortedPairs(null));
    }

    [Fact]
    public void OfEqualsANewFingerprintOfTheString()
        => Assert.Equal(Hash(f => f.Add("hello")), HandbookFingerprint.Of("hello"));

    // ---- Hex ----

    [Theory]
    [InlineData(0UL, "0000000000000000")]
    [InlineData(0xABCDEF0123456789UL, "abcdef0123456789")]
    [InlineData(ulong.MaxValue, "ffffffffffffffff")]
    public void ToHexIsSixteenLowerCaseHexCharacters(ulong value, string expected)
    {
        Assert.Equal(expected, HandbookFingerprint.ToHex(value));
        Assert.Equal(HandbookFingerprint.HexLength, HandbookFingerprint.ToHex(value).Length);
        Assert.True(HandbookFingerprint.IsHex(HandbookFingerprint.ToHex(value)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789abcde")]
    [InlineData("0123456789abcdef0")]
    [InlineData("0123456789ABCDEF")]
    [InlineData("0123456789abcdeg")]
    [InlineData("0123456789abcde ")]
    public void IsHexRejectsOtherText(string text) => Assert.False(HandbookFingerprint.IsHex(text));

    [Fact]
    public void HexLengthIsSixteen() => Assert.Equal(16, HandbookFingerprint.HexLength);

    // ---- HandbookLangHashes ----

    [Theory]
    [InlineData(null, "game")]
    [InlineData("", "game")]
    [InlineData("nocolon", "game")]
    [InlineData(":leading", "game")]
    [InlineData("mymod:key", "mymod")]
    [InlineData("MyMod:key", "MyMod")]
    [InlineData("a:b:c", "a")]
    [InlineData("game:item-x", "game")]
    public void DomainOfTakesTheTextBeforeTheFirstColon(string? key, string expected)
        => Assert.Equal(expected, HandbookLangHashes.DomainOf(key));

    [Fact]
    public void DefaultDomainIsGame() => Assert.Equal("game", HandbookLangHashes.DefaultDomain);

    private static KeyValuePair<string, string> L(string key, string value) => new(key, value);

    [Fact]
    public void HashByDomainGroupsByDomain()
    {
        IReadOnlyDictionary<string, ulong> hashes = HandbookLangHashes.HashByDomain(new[]
        {
            L("plain", "x"), L("game:a", "y"), L("mod:a", "z"), L("Mod:a", "z"), L(":odd", "w"),
        });
        Assert.Equal(new[] { "Mod", "game", "mod" }, Sorted(hashes.Keys));
        Assert.NotEqual(hashes["mod"], hashes["Mod"]);
    }

    [Fact]
    public void HashByDomainIgnoresOrder()
    {
        var a = HandbookLangHashes.HashByDomain(new[] { L("game:a", "1"), L("m:b", "2"), L("game:c", "3"), L("m:d", "4") });
        var b = HandbookLangHashes.HashByDomain(new[] { L("m:d", "4"), L("game:c", "3"), L("m:b", "2"), L("game:a", "1") });
        Assert.Equal(a["game"], b["game"]);
        Assert.Equal(a["m"], b["m"]);
    }

    [Fact]
    public void ChangingOneEntryChangesOnlyItsDomain()
    {
        var before = HandbookLangHashes.HashByDomain(new[] { L("game:a", "1"), L("m:b", "2"), L("n:c", "3") });
        var after = HandbookLangHashes.HashByDomain(new[] { L("game:a", "1"), L("m:b", "changed"), L("n:c", "3") });
        Assert.Equal(before["game"], after["game"]);
        Assert.Equal(before["n"], after["n"]);
        Assert.NotEqual(before["m"], after["m"]);
    }

    [Fact]
    public void HashByDomainTellsKeysAndTextsApart()
    {
        var a = HandbookLangHashes.HashByDomain(new[] { L("m:a", "x") });
        var renamed = HandbookLangHashes.HashByDomain(new[] { L("m:b", "x") });
        var added = HandbookLangHashes.HashByDomain(new[] { L("m:a", "x"), L("m:a", "x") });
        Assert.NotEqual(a["m"], renamed["m"]);
        Assert.NotEqual(a["m"], added["m"]);
    }

    [Fact]
    public void HashByDomainOfNothingIsEmpty() => Assert.Empty(HandbookLangHashes.HashByDomain(Array.Empty<KeyValuePair<string, string>>()));

    [Fact]
    public void HashByDomainRejectsNull() => Assert.Throws<ArgumentNullException>(() => HandbookLangHashes.HashByDomain(null!));

    [Fact]
    public void HashByDomainIsStableAcrossCalls()
    {
        var entries = new[] { L("game:a", "1"), L("m:b", "2") };
        Assert.Equal(HandbookLangHashes.HashByDomain(entries)["m"], HandbookLangHashes.HashByDomain(entries)["m"]);
    }

    // ---- Mirror (diagnostics, TODO-0035) ----

    private static void AddEveryKind(HandbookFingerprint f) => f
        .Add("x")
        .Add((string?)null)
        .Add(true)
        .Add(7)
        .Add(42L)
        .Add(1.5d)
        .Add(0.25f)
        .Add(0xDEADBEEFUL)
        .AddUnordered(new ulong[] { 2, 1 })
        .AddSortedPairs(new[] { new KeyValuePair<string, string?>("k", "v") })
        .AddBytes(new byte[] { 1, 2, 3 });

    [Fact]
    public void MirrorChainDoesNotChangeTheHash()
    {
        var mirrored = new HandbookFingerprint { Mirror = new HandbookFingerprint { Mirror = new HandbookFingerprint() } };
        AddEveryKind(mirrored);
        Assert.Equal(Hash(AddEveryKind), mirrored.GetHash());
    }

    [Fact]
    public void MirrorChainReceivesExactlyTheBytesAddedWhileAttached()
    {
        var target = new HandbookFingerprint();
        var first = new HandbookFingerprint();
        var second = new HandbookFingerprint();
        target.Add("before");
        target.Mirror = first;
        first.Mirror = second;
        AddEveryKind(target);
        target.Mirror = null;
        target.Add("after");

        ulong expected = Hash(AddEveryKind);
        Assert.Equal(expected, first.GetHash());
        Assert.Equal(expected, second.GetHash());
        Assert.Equal(Hash(f => { f.Add("before"); AddEveryKind(f); f.Add("after"); }), target.GetHash());
    }

    [Fact]
    public void ResetLeavesTheMirrorAlone()
    {
        var mirror = new HandbookFingerprint();
        var target = new HandbookFingerprint { Mirror = mirror };
        target.Add(1);
        target.Reset();
        Assert.Same(mirror, target.Mirror);
        Assert.Equal(Hash(f => f.Add(1)), mirror.GetHash());
        target.Add(2);
        Assert.Equal(Hash(f => f.Add(2)), target.GetHash());
        Assert.Equal(Hash(f => f.Add(1).Add(2)), mirror.GetHash());
    }

    private static string[] Sorted(IEnumerable<string> values)
    {
        var list = new List<string>(values);
        list.Sort(StringComparer.Ordinal);
        return list.ToArray();
    }
}
