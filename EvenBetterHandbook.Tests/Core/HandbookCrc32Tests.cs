using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookCrc32"/> (internal): the CRC-32 (ISO-HDLC) check value, empty input, streaming by chunks and by single bytes, and
/// agreement with the CRC-32 that <see cref="GZipStream"/> writes into its trailer.
/// </summary>
public sealed class HandbookCrc32Tests
{
    [Fact]
    public void CheckValue() => Assert.Equal(0xCBF43926u, HandbookCrc32.Compute("123456789"u8));

    [Fact]
    public void KnownSentence()
        => Assert.Equal(0x414FA339u, HandbookCrc32.Compute(Encoding.ASCII.GetBytes("The quick brown fox jumps over the lazy dog")));

    [Fact]
    public void EmptyInputIsZero()
    {
        Assert.Equal(0u, HandbookCrc32.Compute(ReadOnlySpan<byte>.Empty));
        Assert.Equal(0u, HandbookCrc32.Finish(HandbookCrc32.Initial));
        Assert.Equal(HandbookCrc32.Initial, HandbookCrc32.Append(HandbookCrc32.Initial, ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void InitialIsAllOnes() => Assert.Equal(0xFFFFFFFFu, HandbookCrc32.Initial);

    [Fact]
    public void FinishInvertsTheState()
    {
        Assert.Equal(0xFFFFFFFFu, HandbookCrc32.Finish(0u));
        Assert.Equal(0x12345678u ^ 0xFFFFFFFFu, HandbookCrc32.Finish(0x12345678u));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(64)]
    [InlineData(1000)]
    public void ChunkedAppendEqualsOneShot(int chunk)
    {
        byte[] data = RandomBytes(4097, seed: chunk);
        uint state = HandbookCrc32.Initial;
        for (int at = 0; at < data.Length; at += chunk)
        {
            state = HandbookCrc32.Append(state, data.AsSpan(at, Math.Min(chunk, data.Length - at)));
        }
        Assert.Equal(HandbookCrc32.Compute(data), HandbookCrc32.Finish(state));
    }

    [Fact]
    public void ByteAppendEqualsSpanAppend()
    {
        byte[] data = RandomBytes(1024, seed: 3);
        uint bytes = HandbookCrc32.Initial;
        foreach (byte b in data)
        {
            bytes = HandbookCrc32.Append(bytes, b);
        }
        Assert.Equal(HandbookCrc32.Append(HandbookCrc32.Initial, data), bytes);
        Assert.Equal(HandbookCrc32.Compute(data), HandbookCrc32.Finish(bytes));
    }

    [Fact]
    public void ByteAndSpanAppendMix()
    {
        byte[] data = "123456789"u8.ToArray();
        uint state = HandbookCrc32.Append(HandbookCrc32.Initial, data.AsSpan(0, 4));
        state = HandbookCrc32.Append(state, data[4]);
        state = HandbookCrc32.Append(state, data.AsSpan(5));
        Assert.Equal(0xCBF43926u, HandbookCrc32.Finish(state));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(70_000)]
    public void MatchesTheGzipTrailer(int length) // not 0: GZipStream writes nothing at all (no trailer) when no byte was written
    {
        byte[] data = RandomBytes(length, seed: length);
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(data);
        }
        byte[] gz = ms.ToArray();
        uint trailerCrc = BinaryPrimitives.ReadUInt32LittleEndian(gz.AsSpan(gz.Length - 8));
        Assert.Equal(trailerCrc, HandbookCrc32.Compute(data));
    }

    [Fact]
    public void SingleBitChangesTheChecksum()
    {
        byte[] data = RandomBytes(256, seed: 9);
        uint crc = HandbookCrc32.Compute(data);
        for (int bit = 0; bit < 8; bit++)
        {
            byte[] copy = (byte[])data.Clone();
            copy[100] ^= (byte)(1 << bit);
            Assert.NotEqual(crc, HandbookCrc32.Compute(copy));
        }
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
