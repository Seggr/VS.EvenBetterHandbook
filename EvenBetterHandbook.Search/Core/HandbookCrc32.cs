using System;

namespace EvenBetterHandbook.Core;

/// <summary>
/// CRC-32 (ISO-HDLC / IEEE 802.3, reflected polynomial 0xEDB88320: the checksum of the gzip trailer), pure, so the mod needs no extra
/// dependency (System.IO.Hashing is not part of the shared framework). Streaming: start from <see cref="Initial"/>, feed the data with
/// <see cref="Append(uint, ReadOnlySpan{byte})"/>, finish with <see cref="Finish"/>. <c>Compute("123456789"u8)</c> is <c>0xCBF43926</c>.
/// </summary>
internal static class HandbookCrc32
{
    /// <summary>The running state before any data.</summary>
    public const uint Initial = 0xFFFFFFFFu;

    private static readonly uint[] Table = CreateTable();

    /// <summary>The CRC-32 of <paramref name="data"/>.</summary>
    public static uint Compute(ReadOnlySpan<byte> data) => Finish(Append(Initial, data));

    /// <summary>The running state <paramref name="state"/> after <paramref name="data"/>.</summary>
    public static uint Append(uint state, ReadOnlySpan<byte> data)
    {
        uint[] table = Table;
        foreach (byte b in data)
        {
            state = table[(state ^ b) & 0xFF] ^ (state >> 8);
        }
        return state;
    }

    /// <summary>The running state <paramref name="state"/> after the single byte <paramref name="value"/>.</summary>
    public static uint Append(uint state, byte value) => Table[(state ^ value) & 0xFF] ^ (state >> 8);

    /// <summary>The CRC-32 of the data fed into the running state <paramref name="state"/>.</summary>
    public static uint Finish(uint state) => ~state;

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }
}
