using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>
/// One cached page of a shard (pure, immutable): the indexed entry, the fingerprint of the page's inputs when it was built, and whether
/// the page existed in the last session that saw its shard.
/// </summary>
/// <param name="Entry">The indexed entry (every field, the API contract 3 extras included). Its <see cref="HandbookEntry.Key"/> is the
/// page code.</param>
/// <param name="Fingerprint">The fingerprint of the page's inputs when <paramref name="Entry"/> was built; null when none was available
/// (such an entry is never reused).</param>
/// <param name="Inactive">Whether the page was absent (its owner gone or the page itself gone): kept for a later session, but not listed
/// or indexed.</param>
/// <param name="LastSeenUtc">When the entry was last active, or when it became inactive (UTC): pruning counts from it.</param>
/// <param name="Hidden">Whether the page is current but was removed from the page list by another mod's page list patch (the foreign
/// pass, format 2): kept active with its fingerprint and texts, so its item page can be made from the cache next time (the foreign pass
/// then decides again whether it goes), but never listed, indexed or shown from the cache. Only meaningful on an active entry.</param>
public sealed record HandbookShardEntry(HandbookEntry Entry, ulong? Fingerprint, bool Inactive, DateTime LastSeenUtc, bool Hidden = false)
{
    /// <summary>The page code (<see cref="HandbookEntry.Key"/> of <see cref="Entry"/>).</summary>
    public string PageCode => Entry.Key;
}

/// <summary>The cached pages of one owner (pure).</summary>
/// <param name="Owner">The owner: the asset domain of the pages' collectibles, or the resolved owner of other pages.</param>
/// <param name="Entries">The cached pages.</param>
public sealed record HandbookShard(string Owner, IReadOnlyList<HandbookShardEntry> Entries);

/// <summary>Why <see cref="HandbookShardFormat.Read"/> did or did not return a shard.</summary>
public enum HandbookShardReadStatus
{
    /// <summary>Read: <see cref="HandbookShardReadResult.Shard"/> holds it.</summary>
    Ok = 0,

    /// <summary>Not a shard file (no magic): delete it.</summary>
    NotAShard,

    /// <summary>A shard of another format version: delete it.</summary>
    WrongVersion,

    /// <summary>A shard of another context (header context hash): delete it.</summary>
    WrongContext,

    /// <summary>A shard of another owner (read by file name: an owner whose file name is another one): delete it.</summary>
    WrongOwner,

    /// <summary>The file is damaged (truncated, also inside the gzip trailer; bad gzip, bad values, no end marker, data after the end
    /// marker): delete it.</summary>
    Corrupt,

    /// <summary>A passing I/O problem (access denied, sharing violation, a disk error, an unreadable stream): keep the file.</summary>
    IoError,
}

/// <summary>The outcome of <see cref="HandbookShardFormat.Read"/>.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Shard">The shard when <paramref name="Status"/> is <see cref="HandbookShardReadStatus.Ok"/>, else null.</param>
/// <param name="Error">A short reason when the read failed (for the log), else null.</param>
public sealed record HandbookShardReadResult(HandbookShardReadStatus Status, HandbookShard? Shard, string? Error)
{
    /// <summary>Whether the shard was read.</summary>
    public bool Success => Status == HandbookShardReadStatus.Ok && Shard is not null;

    /// <summary>Whether the file itself is unusable and should be deleted (every failure except <see cref="HandbookShardReadStatus.IoError"/>).</summary>
    public bool ShouldDelete => Status is not (HandbookShardReadStatus.Ok or HandbookShardReadStatus.IoError);
}

/// <summary>
/// The shard file format of the incremental handbook cache (pure; DES-0002): the cached pages of one owner in one context.
/// <para>
/// Layout: uncompressed header = the magic <c>EBHS</c>, the format version (int32 LE), the context hash (uint64 LE; see
/// <see cref="HandbookContextKey.Hash"/>); then a gzip stream of <see cref="BinaryWriter"/> values (strings length-prefixed UTF-8): the
/// owner, the entry count (int32), the entries, the end marker <c>END!</c> (int32). An entry: page code, title, body, kind (int32),
/// has-category (bool) [+ category], domain, creative tab count (int32) + tabs, duplicate (bool), order (int32), search weight (float),
/// visible (bool), item page (bool), components, keywords, excluded from search (bool), custom categories, scope text count (int32) +
/// (code, text) pairs, boost (float), has-fingerprint (bool) [+ fingerprint (uint64)], state (byte: bit 0 inactive, bit 1 hidden;
/// <see cref="EntryState"/>; format 1 wrote the inactive flag as a bool in the same byte), last seen (int64 UTC ticks).
/// </para>
/// Writing to a temporary file and renaming it is the caller's job.
/// </summary>
public static class HandbookShardFormat
{
    /// <summary>
    /// The current format. Bump on any change of the layout or of what an entry means (it is part of the context key too, so a new
    /// version starts a new context and the old files are never read). 2: the entry's inactive bool became a state byte with the hidden
    /// flag (<see cref="HandbookShardEntry.Hidden"/>).
    /// </summary>
    public const int FormatVersion = 2;

    /// <summary>The state byte of an entry: bit 0 inactive, bit 1 hidden (only kept on an active entry); any other bit is damage.</summary>
    public static byte EntryState(bool inactive, bool hidden) => (byte)((inactive ? 1 : 0) | (hidden && !inactive ? 2 : 0));

    /// <summary>Largest valid state byte (<see cref="EntryState"/>).</summary>
    public const byte MaxEntryState = 3;

    /// <summary>The shard file extension.</summary>
    public const string Extension = ".ebhshard";

    /// <summary>Largest entry count accepted when reading (damage guard).</summary>
    public const int MaxEntries = 1_000_000;

    /// <summary>Largest creative tab count / scope text count of one entry accepted when reading (damage guard).</summary>
    public const int MaxListCount = 4096;

    /// <summary>Longest owner kept readable in a file name; longer ones are hashed (<see cref="FileName"/>).</summary>
    public const int MaxPlainOwnerLength = 64;

    /// <summary>The header size in bytes: magic, format version, context hash.</summary>
    public const int HeaderSize = 16;

    private static readonly byte[] Magic = "EBHS"u8.ToArray();
    private const int EndMarker = 0x21444E45; // "END!"

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    /// <summary>
    /// The shard file name of <paramref name="owner"/>: the owner itself plus <see cref="Extension"/> when it is 1 to
    /// <see cref="MaxPlainOwnerLength"/> characters of <c>[a-z0-9._-]</c> starting with a letter or digit and not a reserved Windows
    /// device name; otherwise <c>_</c> + the hex fingerprint of the owner (<see cref="HandbookFingerprint.Of"/>) + <see cref="Extension"/>.
    /// The two forms never collide (a plain name never starts with <c>_</c>). The owner is also stored inside the file and checked on read.
    /// </summary>
    public static string FileName(string owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return (IsPlainOwner(owner) ? owner : "_" + HandbookFingerprint.ToHex(HandbookFingerprint.Of(owner))) + Extension;
    }

    /// <summary>Writes the shard of <paramref name="owner"/> in context <paramref name="contextHash"/> to <paramref name="output"/> (left
    /// open). Null entries and entries without a page code are skipped.</summary>
    public static void Write(Stream output, ulong contextHash, string owner, IEnumerable<HandbookShardEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(entries);
        var list = new List<HandbookShardEntry>();
        foreach (HandbookShardEntry entry in entries)
        {
            if (entry?.Entry is not null && !string.IsNullOrEmpty(entry.Entry.Key))
            {
                list.Add(entry);
            }
        }
        Span<byte> header = stackalloc byte[HeaderSize];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], FormatVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], contextHash);
        output.Write(header);
        using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
        using var writer = new BinaryWriter(gzip, new UTF8Encoding(false, true), leaveOpen: true);
        writer.Write(owner);
        writer.Write(list.Count);
        foreach (HandbookShardEntry item in list)
        {
            WriteEntry(writer, item);
        }
        writer.Write(EndMarker);
        writer.Flush();
    }

    /// <summary>
    /// Reads a shard written by <see cref="Write"/>, expecting <paramref name="expectedContextHash"/> and <paramref name="expectedOwner"/>
    /// (ordinal). The gzip stream must end right after the end marker with its complete trailer (CRC-32 and size): a file cut anywhere,
    /// even inside the trailer, or with more gzip data after the marker is <see cref="HandbookShardReadStatus.Corrupt"/>; bytes after the
    /// gzip stream that are not gzip data are ignored (the stream may continue). Never throws for anything the stream or its bytes do: every failure is a result (<see cref="HandbookShardReadResult"/>);
    /// only null arguments throw <see cref="ArgumentNullException"/>.
    /// </summary>
    public static HandbookShardReadResult Read(Stream input, ulong expectedContextHash, string expectedOwner)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(expectedOwner);
        return ReadCore(input, expectedContextHash, expectedOwner, null);
    }

    /// <summary>
    /// Reads a shard written by <see cref="Write"/> of whatever owner it holds (<see cref="HandbookShard.Owner"/> of the result), expecting
    /// <paramref name="expectedContextHash"/>, for a caller that cannot tell the owner from the file name (a hashed name of an owner absent
    /// this session). With <paramref name="fileName"/> (the file's name; a directory part is ignored), the owner read must be the one whose
    /// <see cref="FileName"/> it is (ordinal), else the result is <see cref="HandbookShardReadStatus.WrongOwner"/>. Otherwise like
    /// <see cref="Read"/>: never throws for anything the stream or its bytes do; only a null <paramref name="input"/> throws.
    /// </summary>
    public static HandbookShardReadResult ReadAnyOwner(Stream input, ulong expectedContextHash, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ReadCore(input, expectedContextHash, null, fileName is null ? null : Path.GetFileName(fileName));
    }

    /// <summary><see cref="Read"/> with an expected owner, <see cref="ReadAnyOwner"/> without one (then <paramref name="fileName"/>, when
    /// given, must be the owner's file name).</summary>
    private static HandbookShardReadResult ReadCore(Stream input, ulong expectedContextHash, string? expectedOwner, string? fileName)
    {
        try
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            int got = input.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false);
            if (got < 4 || !header[..4].SequenceEqual(Magic))
            {
                return Fail(HandbookShardReadStatus.NotAShard, "not an EvenBetterHandbook shard file");
            }
            if (got < 8)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the shard header is truncated");
            }
            int version = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            if (version != FormatVersion)
            {
                return Fail(HandbookShardReadStatus.WrongVersion, "shard format " + version.ToString(CultureInfo.InvariantCulture)
                    + ", expected " + FormatVersion.ToString(CultureInfo.InvariantCulture));
            }
            if (got < HeaderSize)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the shard header is truncated");
            }
            ulong context = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
            if (context != expectedContextHash)
            {
                return Fail(HandbookShardReadStatus.WrongContext, "the shard belongs to another context");
            }
            // GZipStream checks the trailer (CRC-32, size) when it is there but accepts a stream that ends before or inside it, so the
            // trailer's presence is checked here: the decompressed bytes are checksummed and the last compressed bytes read are kept.
            var compressed = new TrailerTrackingStream(input);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            var content = new ChecksumReadStream(gzip);
            using var reader = new BinaryReader(content, new UTF8Encoding(false, true), leaveOpen: true);
            string owner = reader.ReadString();
            if (expectedOwner is not null && !string.Equals(owner, expectedOwner, StringComparison.Ordinal))
            {
                return Fail(HandbookShardReadStatus.WrongOwner, "the shard belongs to another owner");
            }
            if (fileName is not null && !string.Equals(FileName(owner), fileName, StringComparison.Ordinal))
            {
                return Fail(HandbookShardReadStatus.WrongOwner, "the shard's owner does not match its file name");
            }
            int count = reader.ReadInt32();
            if (count < 0 || count > MaxEntries)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "bad entry count " + count.ToString(CultureInfo.InvariantCulture));
            }
            var entries = new List<HandbookShardEntry>(Math.Min(count, 65536));
            for (int i = 0; i < count; i++)
            {
                HandbookShardEntry? entry = ReadEntry(reader, out string? error);
                if (entry is null)
                {
                    return Fail(HandbookShardReadStatus.Corrupt, error ?? "a damaged entry");
                }
                entries.Add(entry);
            }
            if (reader.ReadInt32() != EndMarker)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the shard file is damaged (no end marker)");
            }
            // The BinaryReader reads exactly what it needs, so anything left in the gzip stream is data after the end marker. Reading
            // to the end also makes GZipStream consume (and check) the trailer.
            if (content.ReadByte() >= 0)
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the shard file is damaged (data after the end marker)");
            }
            if (!compressed.HasTrailer(content.Crc32, content.Length))
            {
                return Fail(HandbookShardReadStatus.Corrupt, "the shard file is truncated (no gzip trailer)");
            }
            return new HandbookShardReadResult(HandbookShardReadStatus.Ok, new HandbookShard(owner, entries), null);
        }
        catch (Exception ex)
        {
            return Fail(IsPassingIoError(ex) ? HandbookShardReadStatus.IoError : HandbookShardReadStatus.Corrupt,
                ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// Whether <paramref name="error"/> is a passing I/O problem (keep the file) rather than damage: an <see cref="IOException"/> other
    /// than <see cref="EndOfStreamException"/> (also when wrapped by an <see cref="InvalidDataException"/>),
    /// <see cref="UnauthorizedAccessException"/>, <see cref="ObjectDisposedException"/>, <see cref="NotSupportedException"/>.
    /// </summary>
    internal static bool IsPassingIoError(Exception error) => error switch
    {
        EndOfStreamException => false,
        InvalidDataException { InnerException: IOException inner } => inner is not EndOfStreamException,
        IOException => true,
        UnauthorizedAccessException => true,
        ObjectDisposedException => true,
        NotSupportedException => true,
        _ => false,
    };

    private static bool IsPlainOwner(string owner)
    {
        if (owner.Length == 0 || owner.Length > MaxPlainOwnerLength || ReservedNames.Contains(owner))
        {
            return false;
        }
        for (int i = 0; i < owner.Length; i++)
        {
            char c = owner[i];
            bool alnum = c is (>= 'a' and <= 'z') or (>= '0' and <= '9');
            if (!alnum && (i == 0 || c is not ('.' or '_' or '-')))
            {
                return false;
            }
        }
        // A trailing dot is dropped by Windows file names.
        return owner[^1] != '.';
    }

    private static HandbookShardReadResult Fail(HandbookShardReadStatus status, string error) => new(status, null, error);

    private static void WriteEntry(BinaryWriter writer, HandbookShardEntry item)
    {
        HandbookEntry entry = item.Entry;
        writer.Write(entry.Key);
        writer.Write(entry.Title ?? "");
        writer.Write(entry.Body ?? "");
        writer.Write((int)entry.Kind);
        writer.Write(entry.CategoryCode is not null);
        if (entry.CategoryCode is not null)
        {
            writer.Write(entry.CategoryCode);
        }
        writer.Write(entry.Domain ?? "");
        IReadOnlyList<string> tabs = entry.CreativeTabs ?? Array.Empty<string>();
        int tabCount = 0;
        foreach (string tab in tabs)
        {
            if (tab is not null)
            {
                tabCount++;
            }
        }
        writer.Write(tabCount);
        foreach (string tab in tabs)
        {
            if (tab is not null)
            {
                writer.Write(tab);
            }
        }
        writer.Write(entry.IsDuplicate);
        writer.Write(entry.Order);
        writer.Write(entry.SearchWeight);
        writer.Write(entry.Visible);
        writer.Write(entry.IsItemPage);
        writer.Write(entry.Components ?? "");
        writer.Write(entry.Keywords ?? "");
        writer.Write(entry.ExcludedFromSearch);
        writer.Write(entry.CustomCategories ?? "");
        IReadOnlyList<(string Code, string Text)> scopes = (entry.ScopeTexts ?? HandbookScopeTexts.Empty).Items;
        writer.Write(scopes.Count);
        foreach ((string code, string text) in scopes)
        {
            writer.Write(code);
            writer.Write(text);
        }
        writer.Write(entry.Boost);
        writer.Write(item.Fingerprint.HasValue);
        if (item.Fingerprint.HasValue)
        {
            writer.Write(item.Fingerprint.Value);
        }
        writer.Write(EntryState(item.Inactive, item.Hidden));
        writer.Write(ToUtc(item.LastSeenUtc).Ticks);
    }

    private static HandbookShardEntry? ReadEntry(BinaryReader reader, out string? error)
    {
        error = null;
        string key = reader.ReadString();
        string title = reader.ReadString();
        string body = reader.ReadString();
        int kind = reader.ReadInt32();
        string? category = reader.ReadBoolean() ? reader.ReadString() : null;
        string domain = reader.ReadString();
        int tabCount = reader.ReadInt32();
        if (tabCount < 0 || tabCount > MaxListCount)
        {
            error = "bad creative tab count";
            return null;
        }
        string[] tabs = tabCount == 0 ? Array.Empty<string>() : new string[tabCount];
        for (int t = 0; t < tabCount; t++)
        {
            tabs[t] = reader.ReadString();
        }
        bool duplicate = reader.ReadBoolean();
        int order = reader.ReadInt32();
        float weight = reader.ReadSingle();
        bool visible = reader.ReadBoolean();
        bool itemPage = reader.ReadBoolean();
        string components = reader.ReadString();
        string keywords = reader.ReadString();
        bool excluded = reader.ReadBoolean();
        string customCategories = reader.ReadString();
        int scopeCount = reader.ReadInt32();
        if (scopeCount < 0 || scopeCount > MaxListCount)
        {
            error = "bad scope text count";
            return null;
        }
        var scopeItems = new (string Code, string Text)[scopeCount];
        for (int s = 0; s < scopeCount; s++)
        {
            string code = reader.ReadString();
            string text = reader.ReadString();
            scopeItems[s] = (code, text);
        }
        float boost = reader.ReadSingle();
        ulong? fingerprint = reader.ReadBoolean() ? reader.ReadUInt64() : null;
        byte state = reader.ReadByte();
        long ticks = reader.ReadInt64();
        if (key.Length == 0)
        {
            error = "an entry without a page code";
            return null;
        }
        if (!Enum.IsDefined(typeof(HandbookKind), kind))
        {
            error = "bad page kind";
            return null;
        }
        if (state > MaxEntryState)
        {
            error = "bad entry state";
            return null;
        }
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            error = "bad last seen time";
            return null;
        }
        HandbookScopeTexts? scopes = HandbookScopeTexts.FromNormalized(scopeItems);
        if (scopes is null)
        {
            error = "bad scope texts";
            return null;
        }
        var entry = new HandbookEntry
        {
            Key = key,
            Title = title,
            Body = body,
            Kind = (HandbookKind)kind,
            CategoryCode = category,
            Domain = domain,
            CreativeTabs = tabs,
            IsDuplicate = duplicate,
            Order = order,
            SearchWeight = weight,
            Visible = visible,
            IsItemPage = itemPage,
            Components = components,
            Keywords = keywords,
            ExcludedFromSearch = excluded,
            CustomCategories = customCategories,
            ScopeTexts = scopes,
            Boost = boost,
        };
        bool inactive = (state & 1) != 0;
        return new HandbookShardEntry(entry, fingerprint, inactive, new DateTime(ticks, DateTimeKind.Utc), Hidden: !inactive && (state & 2) != 0);
    }

    /// <summary><paramref name="value"/> in UTC: local times converted, unspecified ones taken as UTC.</summary>
    internal static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    /// <summary>A read-only pass-through stream that sums up what is read from it: its CRC-32 (<see cref="HandbookCrc32"/>) and length.</summary>
    internal sealed class ChecksumReadStream(Stream inner) : Stream
    {
        private uint state = HandbookCrc32.Initial;
        private long length;

        /// <summary>The CRC-32 of the bytes read so far.</summary>
        public uint Crc32 => HandbookCrc32.Finish(state);

        /// <summary>The bytes read so far.</summary>
        public override long Length => length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Position { get => length; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            state = HandbookCrc32.Append(state, buffer[..read]);
            length += read;
            return read;
        }

        public override int ReadByte()
        {
            int value = inner.ReadByte();
            if (value >= 0)
            {
                state = HandbookCrc32.Append(state, (byte)value);
                length++;
            }
            return value;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// A read-only pass-through stream over the compressed part that keeps the last <see cref="TailSize"/> bytes read from it. Single reads
    /// are capped at <see cref="MaxRead"/> bytes, so the little GZipStream reads past the end of its member (its read-ahead, its look for
    /// a next member) stays well inside the kept tail and the gzip trailer can be found in it (<see cref="HasTrailer"/>).
    /// </summary>
    internal sealed class TrailerTrackingStream(Stream inner) : Stream
    {
        private const int MaxRead = 16 * 1024;
        private const int TailSize = 64 * 1024;
        private const int TrailerSize = 8;

        private readonly byte[] tail = new byte[TailSize];
        private int tailLength;

        /// <summary>
        /// Whether the kept tail holds the gzip trailer of decompressed data with CRC-32 <paramref name="crc32"/> and length
        /// <paramref name="length"/>: CRC-32 then size mod 2^32, both little endian. GZipStream already rejects a trailer that is there
        /// but wrong; this finds one that is missing or cut short.
        /// </summary>
        public bool HasTrailer(uint crc32, long length)
        {
            Span<byte> trailer = stackalloc byte[TrailerSize];
            BinaryPrimitives.WriteUInt32LittleEndian(trailer, crc32);
            BinaryPrimitives.WriteUInt32LittleEndian(trailer[4..], unchecked((uint)length));
            return tail.AsSpan(0, tailLength).LastIndexOf(trailer) >= 0;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length > MaxRead)
            {
                buffer = buffer[..MaxRead];
            }
            int read = inner.Read(buffer);
            Keep(buffer[..read]);
            return read;
        }

        public override int ReadByte()
        {
            int value = inner.ReadByte();
            if (value >= 0)
            {
                Span<byte> one = stackalloc byte[1];
                one[0] = (byte)value;
                Keep(one);
            }
            return value;
        }

        private void Keep(ReadOnlySpan<byte> data)
        {
            if (data.Length >= TailSize)
            {
                data[^TailSize..].CopyTo(tail);
                tailLength = TailSize;
                return;
            }
            int keep = Math.Min(tailLength, TailSize - data.Length);
            if (keep < tailLength)
            {
                tail.AsSpan(tailLength - keep, keep).CopyTo(tail);
            }
            data.CopyTo(tail.AsSpan(keep));
            tailLength = keep + data.Length;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
