using System;
using System.Text;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookXxHash64"/>: the reference XXH64 vectors (short strings and the xxHash sanity buffer, both seeds), streaming in
/// chunks of every size equals one shot, <see cref="HandbookXxHash64.GetCurrentHash"/> is non-destructive, Reset keeps the seed, Length.
/// </summary>
public sealed class HandbookXxHash64Tests
{
    private const ulong SanityPrime = 2654435761UL; // PRIME32_1, the seed of xxHash's sanity checks

    /// <summary>xxHash's sanity buffer (tests/sanity_test_vectors.h): byteGen = PRIME32, buffer[i] = byteGen >> 56, byteGen *= PRIME64.</summary>
    private static byte[] SanityBuffer(int length)
    {
        var buffer = new byte[length];
        ulong gen = SanityPrime;
        for (int i = 0; i < length; i++)
        {
            buffer[i] = (byte)(gen >> 56);
            unchecked { gen *= 11400714785074694797UL; }
        }
        return buffer;
    }

    [Theory]
    [InlineData("", 0xef46db3751d8e999UL)]
    [InlineData("a", 0xd24ec4f1a98c6e5bUL)]
    [InlineData("abc", 0x44bc2cf5ad770999UL)]
    [InlineData("Nobody inspects the spammish repetition", 0xfbcea83c8a378bf1UL)]
    public void HashMatchesTheReferenceVectors(string text, ulong expected)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        Assert.Equal(expected, HandbookXxHash64.Hash(bytes));
        var hasher = new HandbookXxHash64();
        hasher.Append(bytes);
        Assert.Equal(expected, hasher.GetCurrentHash());
    }

    // The XXH64 values of xxHash's own sanity check (xxhsum / tests/sanity_test_vectors.h), seeds 0 and PRIME32_1; the 64 and 4161 byte
    // values were cross-checked against System.IO.Hashing.XxHash64.
    [Theory]
    [InlineData(0, 0UL, 0xEF46DB3751D8E999UL)]
    [InlineData(0, SanityPrime, 0xAC75FDA2929B17EFUL)]
    [InlineData(1, 0UL, 0xE934A84ADB052768UL)]
    [InlineData(1, SanityPrime, 0x5014607643A9B4C3UL)]
    [InlineData(4, 0UL, 0x9136A0DCA57457EEUL)]
    [InlineData(14, 0UL, 0x8282DCC4994E35C8UL)]
    [InlineData(14, SanityPrime, 0xC3BD6BF63DEB6DF0UL)]
    [InlineData(64, 0UL, 0xEF558F8ACAC2B5CDUL)]
    [InlineData(64, SanityPrime, 0xB5EEBA99264CC44FUL)]
    [InlineData(222, 0UL, 0xB641AE8CB691C174UL)]
    [InlineData(222, SanityPrime, 0x20CB8AB7AE10C14AUL)]
    [InlineData(4161, 0UL, 0xCD3D6DF2DB509A75UL)]
    [InlineData(4161, SanityPrime, 0x2394CB79E97368D1UL)]
    public void HashMatchesTheSanityBufferVectors(int length, ulong seed, ulong expected)
    {
        byte[] data = SanityBuffer(length);
        Assert.Equal(expected, HandbookXxHash64.Hash(data, seed));
        var hasher = new HandbookXxHash64(seed);
        hasher.Append(data);
        Assert.Equal(expected, hasher.GetCurrentHash());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    [InlineData(100)]
    public void ChunkedAppendsEqualOneShot(int chunk)
    {
        byte[] data = SanityBuffer(1000);
        foreach (ulong seed in new[] { 0UL, SanityPrime, ulong.MaxValue })
        {
            var hasher = new HandbookXxHash64(seed);
            for (int at = 0; at < data.Length; at += chunk)
            {
                hasher.Append(data.AsSpan(at, Math.Min(chunk, data.Length - at)));
            }
            Assert.Equal(HandbookXxHash64.Hash(data, seed), hasher.GetCurrentHash());
            Assert.Equal((ulong)data.Length, hasher.Length);
        }
    }

    [Fact]
    public void VariedChunkSizesEqualOneShot()
    {
        byte[] data = SanityBuffer(4161);
        int[] sizes = { 0, 1, 2, 5, 31, 1, 32, 33, 0, 63, 64, 65, 4, 8, 17, 200, 3 };
        var hasher = new HandbookXxHash64();
        int at = 0;
        for (int i = 0; at < data.Length; i++)
        {
            int take = Math.Min(sizes[i % sizes.Length], data.Length - at);
            hasher.Append(data.AsSpan(at, take));
            at += take;
        }
        Assert.Equal(0xCD3D6DF2DB509A75UL, hasher.GetCurrentHash());
    }

    [Fact]
    public void GetCurrentHashDoesNotChangeTheState()
    {
        byte[] data = SanityBuffer(222);
        var hasher = new HandbookXxHash64();
        for (int split = 0; split <= data.Length; split += 37)
        {
            hasher.Reset();
            hasher.Append(data.AsSpan(0, split));
            Assert.Equal(HandbookXxHash64.Hash(data.AsSpan(0, split)), hasher.GetCurrentHash());
            Assert.Equal(hasher.GetCurrentHash(), hasher.GetCurrentHash());
            hasher.Append(data.AsSpan(split));
            Assert.Equal(0xB641AE8CB691C174UL, hasher.GetCurrentHash());
        }
    }

    [Fact]
    public void EmptyAppendsChangeNothing()
    {
        var hasher = new HandbookXxHash64();
        hasher.Append(ReadOnlySpan<byte>.Empty);
        Assert.Equal(0xef46db3751d8e999UL, hasher.GetCurrentHash());
        hasher.Append("abc"u8);
        hasher.Append(ReadOnlySpan<byte>.Empty);
        Assert.Equal(0x44bc2cf5ad770999UL, hasher.GetCurrentHash());
        Assert.Equal(3UL, hasher.Length);
    }

    [Fact]
    public void ResetForgetsInputAndKeepsTheSeed()
    {
        var hasher = new HandbookXxHash64(SanityPrime);
        hasher.Append(SanityBuffer(100));
        hasher.Reset();
        Assert.Equal(0UL, hasher.Length);
        Assert.Equal(0xAC75FDA2929B17EFUL, hasher.GetCurrentHash());
        hasher.Append(SanityBuffer(14));
        Assert.Equal(0xC3BD6BF63DEB6DF0UL, hasher.GetCurrentHash());
    }

    [Fact]
    public void LengthCountsEveryAppendedByte()
    {
        var hasher = new HandbookXxHash64();
        Assert.Equal(0UL, hasher.Length);
        hasher.Append(new byte[5]);
        hasher.Append(new byte[40]);
        hasher.Append(new byte[0]);
        Assert.Equal(45UL, hasher.Length);
    }

    [Fact]
    public void TheSeedChangesTheHash()
        => Assert.NotEqual(HandbookXxHash64.Hash("abc"u8), HandbookXxHash64.Hash("abc"u8, 1));
}
