using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using EvenBetterHandbook.Core;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What became of reading a page index file.</summary>
internal enum PageIndexReadStatus
{
    /// <summary>Read.</summary>
    Ok = 0,

    /// <summary>Not one of our files, of another format version, key or owner, or damaged: delete it.</summary>
    Unusable,

    /// <summary>A passing disk problem: keep the file.</summary>
    IoError,
}

/// <summary>The outcome of <see cref="PageIndexFile.Read{T}"/>.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Content">The content when <paramref name="Status"/> is <see cref="PageIndexReadStatus.Ok"/>, else null.</param>
/// <param name="Error">A short reason when it failed (for the log), else null.</param>
internal sealed record PageIndexReadResult<T>(PageIndexReadStatus Status, T? Content, string? Error) where T : class;

/// <summary>
/// The envelope of the page index's files (pure; the rules of <see cref="HandbookShardFormat"/>): the magic <c>EBHP</c>, the format version
/// (int32), the key of the folder (uint64), then a gzip stream with the owner, the content and an end marker. A file that is cut anywhere,
/// changed or belongs to another version, key or owner is never read as content.
/// </summary>
internal static class PageIndexFile
{
    /// <summary>The version of the envelope and of every content in it. Bump on any change of the layout.</summary>
    public const int FormatVersion = 2;

    /// <summary>The header size in bytes: magic, format version, key.</summary>
    public const int HeaderSize = 16;

    private const int EndMarker = 0x21444E45; // "END!"
    private static readonly byte[] Magic = "EBHP"u8.ToArray();

    /// <summary>The file name of <paramref name="owner"/> with <paramref name="extension"/> (safe for any owner).</summary>
    public static string FileName(string owner, string extension)
        => Path.ChangeExtension(HandbookShardFormat.FileName(owner), null) + extension;

    /// <summary>Writes a file to <paramref name="output"/> (left open); <paramref name="write"/> writes the content.</summary>
    public static void Write(Stream output, ulong key, string owner, Action<BinaryWriter> write)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(write);
        Span<byte> header = stackalloc byte[HeaderSize];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], FormatVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], key);
        output.Write(header);
        using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
        using var buffered = new BufferedStream(gzip, 1 << 16);
        using var writer = new BinaryWriter(buffered, new UTF8Encoding(false, true), leaveOpen: true);
        writer.Write(owner);
        write(writer);
        writer.Write(EndMarker);
    }

    /// <summary>
    /// Reads a file written by <see cref="Write"/> with the same <paramref name="key"/> and <paramref name="owner"/>;
    /// <paramref name="read"/> reads the content and throws <see cref="InvalidDataException"/> for values it does not accept. Never throws for
    /// anything the stream or its bytes do. Without an <paramref name="owner"/> (null) it reads the file of any.
    /// </summary>
    public static PageIndexReadResult<T> Read<T>(Stream input, ulong key, string? owner, Func<BinaryReader, T> read) where T : class
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(read);
        static PageIndexReadResult<T> Fail(string error) => new(PageIndexReadStatus.Unusable, null, error);
        try
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            if (input.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) < HeaderSize || !header[..4].SequenceEqual(Magic))
            {
                return Fail("not a page index file");
            }
            int version = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            if (version != FormatVersion)
            {
                return Fail("format " + version.ToString(CultureInfo.InvariantCulture) + ", expected " + FormatVersion.ToString(CultureInfo.InvariantCulture));
            }
            if (BinaryPrimitives.ReadUInt64LittleEndian(header[8..]) != key)
            {
                return Fail("it was made for another game or logic version");
            }
            // GZipStream accepts a stream that ends before its trailer: the checksum streams tell.
            var compressed = new HandbookShardFormat.TrailerTrackingStream(input);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            var content = new HandbookShardFormat.ChecksumReadStream(gzip);
            using var body = new MemoryStream();
            content.CopyTo(body);
            if (!compressed.HasTrailer(content.Crc32, content.Length))
            {
                return Fail("it is cut short");
            }
            body.Position = 0;
            using var reader = new BinaryReader(body, new UTF8Encoding(false, true));
            string actual = reader.ReadString();
            if (owner is not null && !string.Equals(actual, owner, StringComparison.Ordinal))
            {
                return Fail("it belongs to another owner");
            }
            T value = read(reader);
            return reader.ReadInt32() == EndMarker && body.Position == body.Length
                ? new PageIndexReadResult<T>(PageIndexReadStatus.Ok, value, null)
                : Fail("its end is not where it should be");
        }
        catch (Exception ex)
        {
            return new PageIndexReadResult<T>(HandbookShardFormat.IsPassingIoError(ex) ? PageIndexReadStatus.IoError : PageIndexReadStatus.Unusable, null,
                ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>Reads a count and checks that at least <paramref name="minBytes"/> per entry can still follow (damage guard).</summary>
    public static int ReadCount(BinaryReader reader, int minBytes = 1)
    {
        int count = reader.Read7BitEncodedInt();
        if (count < 0 || (long)count * minBytes > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException("bad count " + count.ToString(CultureInfo.InvariantCulture));
        }
        return count;
    }

    /// <summary>Collects the strings of a content, each written once.</summary>
    public sealed class StringTable
    {
        private readonly Dictionary<string, int> numbers = new(StringComparer.Ordinal);
        private readonly List<string> list = new();

        /// <summary>The number of <paramref name="value"/>.</summary>
        public int this[string value]
        {
            get
            {
                if (!numbers.TryGetValue(value, out int number))
                {
                    numbers[value] = number = list.Count;
                    list.Add(value);
                }
                return number;
            }
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write7BitEncodedInt(list.Count);
            foreach (string value in list)
            {
                writer.Write(value);
            }
        }

        /// <summary>The strings a <see cref="StringTable"/> wrote.</summary>
        public static string[] Read(BinaryReader reader)
        {
            var strings = new string[ReadCount(reader)];
            for (int i = 0; i < strings.Length; i++)
            {
                strings[i] = reader.ReadString();
            }
            return strings;
        }

        /// <summary>The string the next number stands for.</summary>
        public static string Next(BinaryReader reader, string[] strings)
        {
            int number = reader.Read7BitEncodedInt();
            return (uint)number < (uint)strings.Length ? strings[number] : throw new InvalidDataException("bad string number");
        }
    }
}
