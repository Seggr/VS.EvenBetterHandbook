using System;
using System.Buffers.Binary;
using System.Numerics;

namespace EvenBetterHandbook.Core;

/// <summary>
/// XXH64 (xxHash, 64-bit; the reference algorithm by Yann Collet), pure and streaming, so the mod needs no extra dependency
/// (System.IO.Hashing is not part of the shared framework). Byte-for-byte compatible with the reference implementation: the same input
/// and seed give the same value in every process, run and platform. Not thread safe; not a cryptographic hash.
/// </summary>
public sealed class HandbookXxHash64
{
    private const ulong Prime1 = 11400714785074694791UL;
    private const ulong Prime2 = 14029467366897019727UL;
    private const ulong Prime3 = 1609587929392839161UL;
    private const ulong Prime4 = 9650029242287828579UL;
    private const ulong Prime5 = 2870177450012600261UL;
    private const int StripeSize = 32;

    private readonly ulong seed;
    private readonly byte[] buffer = new byte[StripeSize];
    private ulong acc1;
    private ulong acc2;
    private ulong acc3;
    private ulong acc4;
    private int bufferLength;
    private ulong totalLength;

    /// <summary>A hasher with <paramref name="seed"/> (0 by default) and no input yet.</summary>
    public HandbookXxHash64(ulong seed = 0)
    {
        this.seed = seed;
        Reset();
    }

    /// <summary>The bytes appended so far.</summary>
    public ulong Length => totalLength;

    /// <summary>The XXH64 of <paramref name="data"/> with <paramref name="seed"/>.</summary>
    public static ulong Hash(ReadOnlySpan<byte> data, ulong seed = 0)
    {
        var hasher = new HandbookXxHash64(seed);
        hasher.Append(data);
        return hasher.GetCurrentHash();
    }

    /// <summary>Forgets all input (the seed stays).</summary>
    public void Reset()
    {
        acc1 = unchecked(seed + Prime1 + Prime2);
        acc2 = unchecked(seed + Prime2);
        acc3 = seed;
        acc4 = unchecked(seed - Prime1);
        bufferLength = 0;
        totalLength = 0;
    }

    /// <summary>Appends <paramref name="data"/> to the input.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        totalLength += (ulong)data.Length;
        if (bufferLength > 0)
        {
            int take = Math.Min(StripeSize - bufferLength, data.Length);
            data[..take].CopyTo(buffer.AsSpan(bufferLength));
            bufferLength += take;
            data = data[take..];
            if (bufferLength < StripeSize)
            {
                return;
            }
            ProcessStripe(buffer);
            bufferLength = 0;
        }
        while (data.Length >= StripeSize)
        {
            ProcessStripe(data[..StripeSize]);
            data = data[StripeSize..];
        }
        if (data.Length > 0)
        {
            data.CopyTo(buffer);
            bufferLength = data.Length;
        }
    }

    /// <summary>The XXH64 of the input appended so far; the state is unchanged, so more input may follow.</summary>
    public ulong GetCurrentHash()
    {
        ulong h;
        unchecked
        {
            if (totalLength >= StripeSize)
            {
                h = BitOperations.RotateLeft(acc1, 1) + BitOperations.RotateLeft(acc2, 7) + BitOperations.RotateLeft(acc3, 12)
                    + BitOperations.RotateLeft(acc4, 18);
                h = MergeRound(h, acc1);
                h = MergeRound(h, acc2);
                h = MergeRound(h, acc3);
                h = MergeRound(h, acc4);
            }
            else
            {
                h = seed + Prime5;
            }
            h += totalLength;
            ReadOnlySpan<byte> rest = buffer.AsSpan(0, bufferLength);
            while (rest.Length >= 8)
            {
                h ^= Round(0, BinaryPrimitives.ReadUInt64LittleEndian(rest));
                h = BitOperations.RotateLeft(h, 27) * Prime1 + Prime4;
                rest = rest[8..];
            }
            if (rest.Length >= 4)
            {
                h ^= BinaryPrimitives.ReadUInt32LittleEndian(rest) * Prime1;
                h = BitOperations.RotateLeft(h, 23) * Prime2 + Prime3;
                rest = rest[4..];
            }
            foreach (byte b in rest)
            {
                h ^= b * Prime5;
                h = BitOperations.RotateLeft(h, 11) * Prime1;
            }
            h ^= h >> 33;
            h *= Prime2;
            h ^= h >> 29;
            h *= Prime3;
            h ^= h >> 32;
        }
        return h;
    }

    private void ProcessStripe(ReadOnlySpan<byte> stripe)
    {
        acc1 = Round(acc1, BinaryPrimitives.ReadUInt64LittleEndian(stripe));
        acc2 = Round(acc2, BinaryPrimitives.ReadUInt64LittleEndian(stripe[8..]));
        acc3 = Round(acc3, BinaryPrimitives.ReadUInt64LittleEndian(stripe[16..]));
        acc4 = Round(acc4, BinaryPrimitives.ReadUInt64LittleEndian(stripe[24..]));
    }

    private static ulong Round(ulong acc, ulong input)
    {
        unchecked
        {
            acc += input * Prime2;
            acc = BitOperations.RotateLeft(acc, 31);
            return acc * Prime1;
        }
    }

    private static ulong MergeRound(ulong acc, ulong value)
    {
        unchecked
        {
            acc ^= Round(0, value);
            return acc * Prime1 + Prime4;
        }
    }
}
