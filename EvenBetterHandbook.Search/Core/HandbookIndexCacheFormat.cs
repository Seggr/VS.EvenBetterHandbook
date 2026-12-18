using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>What a cache file depends on: when any of it differs, the cached pages may differ, so the fingerprint differs.</summary>
/// <param name="SchemaVersion">The cache file format (<see cref="HandbookIndexCacheFormat.SchemaVersion"/>).</param>
/// <param name="ModVersion">EvenBetterHandbook's mod version.</param>
/// <param name="ModBuild">EvenBetterHandbook's build identity (the assembly's module version id: every code change gives a new one).</param>
/// <param name="GameVersion">The game version (long form).</param>
/// <param name="Language">The current language code.</param>
/// <param name="Mods">The enabled mods (id, version); any order.</param>
/// <param name="StackCount">The number of handbook stacks (vanilla <c>handbookallstacks</c>).</param>
/// <param name="Hotkeys">The hash of the hotkey bindings (<see cref="HandbookCacheFingerprint.HotkeysHash"/>; item descriptions name
/// keys); empty = not part of the key.</param>
public sealed record HandbookCacheKey(int SchemaVersion, string ModVersion, string ModBuild, string GameVersion, string Language,
    IReadOnlyList<(string Id, string Version)> Mods, int StackCount, string Hotkeys = "");

/// <summary>The fingerprint of a mod setup (pure): names the cache file of that setup.</summary>
public static class HandbookCacheFingerprint
{
    /// <summary>Hex characters of a fingerprint.</summary>
    public const int Length = 32;

    /// <summary>
    /// The canonical text of <paramref name="key"/>: one line per field, mods sorted by id then version (ordinal), every value escaped
    /// (backslash, newline and the separator), so different keys never give the same text.
    /// </summary>
    public static string Canonical(HandbookCacheKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var mods = new List<(string Id, string Version)>(key.Mods?.Count ?? 0);
        if (key.Mods is not null)
        {
            foreach ((string id, string version) in key.Mods)
            {
                mods.Add((id ?? "", version ?? ""));
            }
        }
        mods.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.Id, b.Id);
            return c != 0 ? c : string.CompareOrdinal(a.Version, b.Version);
        });
        var sb = new StringBuilder(256 + mods.Count * 32);
        sb.Append("schema=").Append(key.SchemaVersion.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("mod=").Append(Escape(key.ModVersion)).Append('\n');
        sb.Append("build=").Append(Escape(key.ModBuild)).Append('\n');
        sb.Append("game=").Append(Escape(key.GameVersion)).Append('\n');
        sb.Append("lang=").Append(Escape(key.Language)).Append('\n');
        sb.Append("stacks=").Append(key.StackCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (!string.IsNullOrEmpty(key.Hotkeys))
        {
            // Only when set, so keys without hotkeys keep their earlier text (and fingerprint).
            sb.Append("keys=").Append(Escape(key.Hotkeys)).Append('\n');
        }
        foreach ((string id, string version) in mods)
        {
            sb.Append("m=").Append(Escape(id)).Append('@').Append(Escape(version)).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// The hash of the hotkey bindings (code, key combination text): bindings sorted by code (ordinal), escaped, one per line, the first
    /// <see cref="Length"/> lower-case hex characters of the SHA-256 (UTF-8). Order of <paramref name="bindings"/> does not matter;
    /// null codes / combinations count as empty. Empty input gives the hash of the empty text (never "").
    /// </summary>
    public static string HotkeysHash(IEnumerable<(string? Code, string? Combination)> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var list = new List<(string Code, string Combination)>();
        foreach ((string? code, string? combination) in bindings)
        {
            list.Add((code ?? "", combination ?? ""));
        }
        list.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.Code, b.Code);
            return c != 0 ? c : string.CompareOrdinal(a.Combination, b.Combination);
        });
        var sb = new StringBuilder(list.Count * 24);
        foreach ((string code, string combination) in list)
        {
            sb.Append(Escape(code)).Append('@').Append(Escape(combination)).Append('\n');
        }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant().Substring(0, Length);
    }

    /// <summary>The fingerprint of <paramref name="key"/>: the first <see cref="Length"/> lower-case hex characters of the SHA-256 of
    /// <see cref="Canonical"/> (UTF-8).</summary>
    public static string Compute(HandbookCacheKey key)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(key)));
        return Convert.ToHexString(hash).ToLowerInvariant().Substring(0, Length);
    }

    /// <summary>Whether <paramref name="fingerprint"/> looks like one (<see cref="Length"/> lower-case hex characters): safe as a file name.</summary>
    public static bool IsValid(string? fingerprint)
    {
        if (fingerprint is null || fingerprint.Length != Length)
        {
            return false;
        }
        foreach (char c in fingerprint)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }
        return true;
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal).Replace("@", "\\@", StringComparison.Ordinal);
    }
}

/// <summary>
/// The index cache file format (pure): the handbook's indexed entries (<see cref="HandbookEntry"/>: page code, title, body, kind,
/// category, domain, creative tabs, duplicate flag, order, search weight, visible, item page flag, component names) of one mod setup, so the next world load with the
/// same setup can search the full text at once. Layout: the magic <c>EBHC</c> and the schema version (int32, little endian)
/// uncompressed, then a gzip stream of: the fingerprint, the entry count, the entries, the end marker. Strings are length-prefixed
/// UTF-8 (<see cref="BinaryWriter"/>). Any mismatch or damage throws <see cref="InvalidDataException"/>.
/// </summary>
public static class HandbookIndexCacheFormat
{
    /// <summary>
    /// The current format. Bump on any change of the layout or of what an entry means. 2: every entry also holds
    /// <see cref="HandbookEntry.IsItemPage"/> and <see cref="HandbookEntry.Components"/> (files of schema 1 are discarded).
    /// </summary>
    public const int SchemaVersion = 2;

    /// <summary>The cache file extension.</summary>
    public const string Extension = ".ebhcache";

    /// <summary>Largest entry count accepted when reading (damage guard).</summary>
    public const int MaxEntries = 4_000_000;

    private static readonly byte[] Magic = "EBHC"u8.ToArray();
    private const int EndMarker = 0x21444E45; // "END!"

    /// <summary>The cache file name of <paramref name="fingerprint"/>.</summary>
    public static string FileName(string fingerprint) => fingerprint + Extension;

    /// <summary>
    /// Whether <paramref name="error"/> (thrown while opening or reading a cache file) means the file itself is unusable (damaged, not a
    /// cache file, another schema or setup: delete it), as opposed to a passing I/O problem (sharing violation, access denied, a disk
    /// error: keep it). Corruption: <see cref="InvalidDataException"/> (unless it only wraps a plain <see cref="IOException"/>),
    /// <see cref="EndOfStreamException"/>, <see cref="DecoderFallbackException"/>, <see cref="FormatException"/>. Everything else
    /// (other <see cref="IOException"/>s, <see cref="UnauthorizedAccessException"/>, ...) is not.
    /// </summary>
    public static bool IsCorruption(Exception? error) => error switch
    {
        null => false,
        InvalidDataException { InnerException: IOException inner } => inner is EndOfStreamException,
        InvalidDataException => true,
        EndOfStreamException => true,
        DecoderFallbackException => true,
        FormatException => true,
        _ => false,
    };

    /// <summary>Writes <paramref name="entries"/> of the setup <paramref name="fingerprint"/> to <paramref name="output"/> (left open).</summary>
    public static void Write(Stream output, string fingerprint, IReadOnlyCollection<HandbookEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(entries);
        output.Write(Magic);
        Span<byte> schema = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(schema, SchemaVersion);
        output.Write(schema);
        using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
        using var writer = new BinaryWriter(gzip, new UTF8Encoding(false, true), leaveOpen: true);
        writer.Write(fingerprint);
        int count = 0;
        foreach (HandbookEntry entry in entries)
        {
            if (entry is not null)
            {
                count++;
            }
        }
        writer.Write(count);
        foreach (HandbookEntry entry in entries)
        {
            if (entry is null)
            {
                continue;
            }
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
        }
        writer.Write(EndMarker);
        writer.Flush();
    }

    /// <summary>
    /// Reads the entries of a cache file written by <see cref="Write"/> for <paramref name="expectedFingerprint"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">Not a cache file, another schema version, another fingerprint, or damaged.</exception>
    public static List<HandbookEntry> Read(Stream input, string expectedFingerprint)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(expectedFingerprint);
        Span<byte> header = stackalloc byte[8];
        if (input.ReadAtLeast(header, 8, throwOnEndOfStream: false) != 8 || !header[..4].SequenceEqual(Magic))
        {
            throw new InvalidDataException("not an EvenBetterHandbook index cache file");
        }
        int schema = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        if (schema != SchemaVersion)
        {
            throw new InvalidDataException("cache schema " + schema.ToString(CultureInfo.InvariantCulture) + ", expected "
                + SchemaVersion.ToString(CultureInfo.InvariantCulture));
        }
        try
        {
            using var gzip = new GZipStream(input, CompressionMode.Decompress, leaveOpen: true);
            using var reader = new BinaryReader(gzip, new UTF8Encoding(false, true), leaveOpen: true);
            string fingerprint = reader.ReadString();
            if (!string.Equals(fingerprint, expectedFingerprint, StringComparison.Ordinal))
            {
                throw new InvalidDataException("the cache belongs to another setup");
            }
            int count = reader.ReadInt32();
            if (count < 0 || count > MaxEntries)
            {
                throw new InvalidDataException("bad entry count " + count.ToString(CultureInfo.InvariantCulture));
            }
            var entries = new List<HandbookEntry>(Math.Min(count, 65536));
            for (int i = 0; i < count; i++)
            {
                string key = reader.ReadString();
                string title = reader.ReadString();
                string body = reader.ReadString();
                int kind = reader.ReadInt32();
                string? category = reader.ReadBoolean() ? reader.ReadString() : null;
                string domain = reader.ReadString();
                int tabCount = reader.ReadInt32();
                if (tabCount < 0 || tabCount > 4096)
                {
                    throw new InvalidDataException("bad creative tab count");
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
                if (key.Length == 0)
                {
                    throw new InvalidDataException("an entry without a page code");
                }
                if (!Enum.IsDefined(typeof(HandbookKind), kind))
                {
                    throw new InvalidDataException("bad page kind");
                }
                entries.Add(new HandbookEntry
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
                });
            }
            if (reader.ReadInt32() != EndMarker)
            {
                throw new InvalidDataException("the cache file is damaged (no end marker)");
            }
            return entries;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or DecoderFallbackException or FormatException)
        {
            throw new InvalidDataException("the cache file is damaged: " + ex.Message, ex);
        }
    }
}

/// <summary>Which cache files to keep (pure).</summary>
public static class HandbookIndexCacheEviction
{
    /// <summary>Cache files kept by default (the most recently used ones).</summary>
    public const int DefaultKeep = 3;

    /// <summary>
    /// The files to delete so that only the <paramref name="keep"/> most recently used (<c>LastUsedUtc</c>, newest first; ties by
    /// path, ordinal) remain. <paramref name="keep"/> below 0 counts as 0.
    /// </summary>
    public static List<string> SelectEvictions(IEnumerable<(string Path, DateTime LastUsedUtc)> files, int keep = DefaultKeep)
    {
        ArgumentNullException.ThrowIfNull(files);
        var list = new List<(string Path, DateTime LastUsedUtc)>(files);
        list.Sort((a, b) =>
        {
            int c = b.LastUsedUtc.CompareTo(a.LastUsedUtc);
            return c != 0 ? c : string.CompareOrdinal(a.Path, b.Path);
        });
        var result = new List<string>();
        for (int i = Math.Max(0, keep); i < list.Count; i++)
        {
            result.Add(list[i].Path);
        }
        return result;
    }
}
