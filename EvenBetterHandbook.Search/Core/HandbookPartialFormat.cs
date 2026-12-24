using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace EvenBetterHandbook.Core;

/// <summary>What a segment of an unfinished build holds (<see cref="HandbookPartialFormat"/>).</summary>
public enum HandbookPartialKind
{
    /// <summary>Item pages as vanilla's constructor made them (full text), each with its stack's fingerprint.</summary>
    Pages = 0,

    /// <summary>Item page names only: good for the first seconds of the next build, never for the page itself.</summary>
    Names = 1,
}

/// <summary>The outcome of <see cref="HandbookPartialFormat.Read"/>.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Kind">What the entries are.</param>
/// <param name="Entries">The entries when the read succeeded, else empty.</param>
/// <param name="Error">A short reason when the read failed (for the log), else null.</param>
public sealed record HandbookPartialReadResult(HandbookShardReadStatus Status, HandbookPartialKind Kind, IReadOnlyList<HandbookShardEntry> Entries, string? Error)
{
    /// <summary>Whether the segment was read.</summary>
    public bool Success => Status == HandbookShardReadStatus.Ok;

    /// <summary>Whether the file itself is unusable and should be deleted.</summary>
    public bool ShouldDelete => Status is not (HandbookShardReadStatus.Ok or HandbookShardReadStatus.IoError);
}

/// <summary>
/// The file format of one segment of an unfinished handbook build (pure): the item pages (or names) finished since the segment before. A
/// segment is never a shard: it has its own extension and its own magic in front, so neither a reader of shards nor an older version of the
/// mod can take one for the finished cache of an owner.
/// <para>
/// Layout: the magic <c>EBHP</c>, the format version (int32 LE), the context hash (uint64 LE), then a whole shard stream
/// (<see cref="HandbookShardFormat"/>, with its own checks against damage) whose owner is a marker for the kind.
/// </para>
/// Writing to a temporary file and renaming it is the caller's job.
/// </summary>
public static class HandbookPartialFormat
{
    /// <summary>The current format. Bump on any change of the layout or of what a segment means.</summary>
    public const int FormatVersion = 1;

    /// <summary>The segment file extension.</summary>
    public const string Extension = ".ebhpart";

    /// <summary>The header size in bytes: magic, format version, context hash.</summary>
    public const int HeaderSize = 16;

    private static readonly byte[] Magic = "EBHP"u8.ToArray();

    /// <summary>
    /// A segment's file name: <paramref name="createdUtc"/> and <paramref name="number"/> (the segments of one session), so names sort by age.
    /// </summary>
    public static string FileName(DateTime createdUtc, int number)
        => "build-" + createdUtc.Ticks.ToString("x16", CultureInfo.InvariantCulture) + "-" + number.ToString("x4", CultureInfo.InvariantCulture) + Extension;

    /// <summary>Writes a segment to <paramref name="output"/> (left open).</summary>
    public static void Write(Stream output, ulong contextHash, HandbookPartialKind kind, IEnumerable<HandbookShardEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(entries);
        Span<byte> header = stackalloc byte[HeaderSize];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], FormatVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], contextHash);
        output.Write(header);
        HandbookShardFormat.Write(output, contextHash, Marker(kind), entries);
    }

    /// <summary>
    /// Reads a segment written by <see cref="Write"/>, expecting <paramref name="expectedContextHash"/>. Never throws for anything the stream
    /// or its bytes do; a file cut or damaged anywhere gives no entries at all.
    /// </summary>
    public static HandbookPartialReadResult Read(Stream input, ulong expectedContextHash)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            int got = input.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false);
            if (got < 4 || !header[..4].SequenceEqual(Magic))
            {
                return Fail(HandbookShardReadStatus.NotAShard, "not a segment of a handbook build");
            }
            if (got < HeaderSize)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the segment header is truncated");
            }
            int version = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            if (version != FormatVersion)
            {
                return Fail(HandbookShardReadStatus.WrongVersion, "segment format " + version.ToString(CultureInfo.InvariantCulture)
                    + ", expected " + FormatVersion.ToString(CultureInfo.InvariantCulture));
            }
            if (BinaryPrimitives.ReadUInt64LittleEndian(header[8..]) != expectedContextHash)
            {
                return Fail(HandbookShardReadStatus.WrongContext, "the segment belongs to another context");
            }
        }
        catch (Exception ex)
        {
            return Fail(HandbookShardFormat.IsPassingIoError(ex) ? HandbookShardReadStatus.IoError : HandbookShardReadStatus.Corrupt,
                ex.GetType().Name + ": " + ex.Message);
        }
        HandbookShardReadResult inner = HandbookShardFormat.ReadAnyOwner(input, expectedContextHash);
        if (!inner.Success)
        {
            return Fail(inner.Status, inner.Error ?? "a damaged segment");
        }
        foreach (HandbookPartialKind kind in new[] { HandbookPartialKind.Pages, HandbookPartialKind.Names })
        {
            if (string.Equals(inner.Shard!.Owner, Marker(kind), StringComparison.Ordinal))
            {
                return new HandbookPartialReadResult(HandbookShardReadStatus.Ok, kind, inner.Shard.Entries, null);
            }
        }
        return Fail(HandbookShardReadStatus.Corrupt, "a segment of an unknown kind");
    }

    // No asset domain holds an asterisk.
    private static string Marker(HandbookPartialKind kind) => kind == HandbookPartialKind.Names ? "*names" : "*pages";

    private static HandbookPartialReadResult Fail(HandbookShardReadStatus status, string error)
        => new(status, HandbookPartialKind.Pages, Array.Empty<HandbookShardEntry>(), error);
}

/// <summary>How far the build whose results a context directory holds came.</summary>
public enum HandbookBuildState
{
    /// <summary>Not recorded: no build yet, a cache of a version that did not record it, or a damaged record.</summary>
    Unknown = 0,

    /// <summary>A build began to save its results and did not reach its end.</summary>
    Unfinished = 1,

    /// <summary>The last build that saved anything wrote its whole result.</summary>
    Complete = 2,
}

/// <summary>
/// The record of <see cref="HandbookBuildState"/> in a context directory (pure): the magic <c>EBHB</c>, the format version (int32 LE), the
/// context hash (uint64 LE), the state (byte) and the CRC-32 of all that (uint32 LE). Anything else reads as
/// <see cref="HandbookBuildState.Unknown"/>, never as complete.
/// </summary>
public static class HandbookBuildStateFormat
{
    /// <summary>The current format.</summary>
    public const int FormatVersion = 1;

    /// <summary>The file name in the context directory.</summary>
    public const string FileName = "build.ebhstate";

    /// <summary>The record's size in bytes.</summary>
    public const int Size = 21;

    private const int Summed = 17;

    private static readonly byte[] Magic = "EBHB"u8.ToArray();

    /// <summary>The record's bytes.</summary>
    public static byte[] Bytes(ulong contextHash, HandbookBuildState state)
    {
        var bytes = new byte[Size];
        Magic.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), FormatVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), contextHash);
        bytes[16] = (byte)state;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(Summed), Crc(bytes));
        return bytes;
    }

    /// <summary>The state <paramref name="bytes"/> records for the context <paramref name="expectedContextHash"/>.</summary>
    public static HandbookBuildState Read(ReadOnlySpan<byte> bytes, ulong expectedContextHash)
    {
        if (bytes.Length != Size || !bytes[..4].SequenceEqual(Magic) || BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]) != FormatVersion
            || BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]) != expectedContextHash
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes[Summed..]) != Crc(bytes))
        {
            return HandbookBuildState.Unknown;
        }
        var state = (HandbookBuildState)bytes[16];
        return state is HandbookBuildState.Unfinished or HandbookBuildState.Complete ? state : HandbookBuildState.Unknown;
    }

    private static uint Crc(ReadOnlySpan<byte> bytes) => HandbookCrc32.Finish(HandbookCrc32.Append(HandbookCrc32.Initial, bytes[..Summed]));
}
