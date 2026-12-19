using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace EvenBetterHandbook.Core;

/// <summary>
/// An incremental 64-bit fingerprint (pure; XXH64 with seed 0 over a canonical byte encoding, <see cref="HandbookXxHash64"/>): the
/// values added, in order, decide the result, and the result is the same in every process, run, culture and platform (no
/// <see cref="string.GetHashCode()"/>, no random seed). Every value is written as a type tag followed by a fixed-size or
/// length-prefixed encoding, so values of different types or different splits never encode alike (<c>Add("ab").Add("c")</c> differs
/// from <c>Add("a").Add("bc")</c>, <c>Add((string?)null)</c> from <c>Add("")</c>, <c>Add(0)</c> from <c>Add(0L)</c> and
/// <c>Add(false)</c>). Not thread safe.
/// </summary>
public sealed class HandbookFingerprint
{
    private const byte TagNull = 0x01;
    private const byte TagString = 0x02;
    private const byte TagBool = 0x03;
    private const byte TagInt = 0x04;
    private const byte TagLong = 0x05;
    private const byte TagDouble = 0x06;
    private const byte TagFloat = 0x07;
    private const byte TagHash = 0x08;
    private const byte TagUnordered = 0x09;
    private const byte TagPairs = 0x0A;
    private const byte TagBytes = 0x0B;

    /// <summary>The bits every NaN double is written as.</summary>
    private const ulong CanonicalDoubleNaN = 0x7FF8000000000000UL;

    /// <summary>The bits every NaN float is written as.</summary>
    private const uint CanonicalFloatNaN = 0x7FC00000U;

    private readonly HandbookXxHash64 hasher = new();

    /// <summary>
    /// A fingerprint that receives every byte added to this one from now on (diagnostics: the per-section and per-entry hashes of one key,
    /// <see cref="HandbookKeyTrace"/>); its own mirror receives them too. Null: none. Never changes this fingerprint's result;
    /// <see cref="Reset"/> does not touch it.
    /// </summary>
    internal HandbookFingerprint? Mirror { get; set; }

    /// <summary>Hex characters of <see cref="ToHex"/>.</summary>
    public const int HexLength = 16;

    /// <summary>
    /// Adds a string: the tag, the length in UTF-16 code units (int32) and the code units (little endian), so any string, lone surrogates
    /// included, is kept exactly. Null is a value of its own, distinct from "".
    /// </summary>
    public HandbookFingerprint Add(string? value)
    {
        if (value is null)
        {
            WriteTag(TagNull);
            return this;
        }
        Span<byte> head = stackalloc byte[5];
        head[0] = TagString;
        BinaryPrimitives.WriteInt32LittleEndian(head[1..], value.Length);
        Append(head);
        AppendChars(value.AsSpan());
        return this;
    }

    /// <summary>Adds a boolean (one byte, 0 or 1).</summary>
    public HandbookFingerprint Add(bool value)
    {
        Span<byte> bytes = stackalloc byte[2];
        bytes[0] = TagBool;
        bytes[1] = value ? (byte)1 : (byte)0;
        Append(bytes);
        return this;
    }

    /// <summary>Adds an int (little endian).</summary>
    public HandbookFingerprint Add(int value)
    {
        Span<byte> bytes = stackalloc byte[5];
        bytes[0] = TagInt;
        BinaryPrimitives.WriteInt32LittleEndian(bytes[1..], value);
        Append(bytes);
        return this;
    }

    /// <summary>Adds a long (little endian).</summary>
    public HandbookFingerprint Add(long value)
    {
        Span<byte> bytes = stackalloc byte[9];
        bytes[0] = TagLong;
        BinaryPrimitives.WriteInt64LittleEndian(bytes[1..], value);
        Append(bytes);
        return this;
    }

    /// <summary>
    /// Adds a double by its IEEE bits (little endian), canonical: -0 counts as 0 and every NaN as one NaN, so equal-looking values add
    /// alike. Infinities keep their sign.
    /// </summary>
    public HandbookFingerprint Add(double value)
    {
        Span<byte> bytes = stackalloc byte[9];
        bytes[0] = TagDouble;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[1..], CanonicalBits(value));
        Append(bytes);
        return this;
    }

    /// <summary>
    /// Adds a float by its IEEE bits (little endian), canonical like <see cref="Add(double)"/>. A float and the same value as a double add
    /// differently (different tags): add a property always as the same type.
    /// </summary>
    public HandbookFingerprint Add(float value)
    {
        Span<byte> bytes = stackalloc byte[5];
        bytes[0] = TagFloat;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[1..], CanonicalBits(value));
        Append(bytes);
        return this;
    }

    /// <summary>Adds a 64-bit value (little endian), typically a nested fingerprint or another hash.</summary>
    public HandbookFingerprint Add(ulong value)
    {
        Span<byte> bytes = stackalloc byte[9];
        bytes[0] = TagHash;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[1..], value);
        Append(bytes);
        return this;
    }

    /// <summary>Adds raw bytes (length-prefixed), e.g. the contents or hash of a file.</summary>
    public HandbookFingerprint AddBytes(ReadOnlySpan<byte> value)
    {
        Span<byte> head = stackalloc byte[5];
        head[0] = TagBytes;
        BinaryPrimitives.WriteInt32LittleEndian(head[1..], value.Length);
        Append(head);
        Append(value);
        return this;
    }

    /// <summary>
    /// Adds a multiset of 64-bit values whose order does not matter: sorted, then written with their count. Duplicates count (two equal
    /// values differ from one). Null counts as none.
    /// </summary>
    public HandbookFingerprint AddUnordered(IEnumerable<ulong>? values)
    {
        var list = values is null ? new List<ulong>() : new List<ulong>(values);
        list.Sort();
        Span<byte> bytes = stackalloc byte[8];
        bytes[0] = TagUnordered;
        BinaryPrimitives.WriteInt32LittleEndian(bytes[1..5], list.Count);
        Append(bytes[..5]);
        foreach (ulong value in list)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
            Append(bytes);
        }
        return this;
    }

    /// <summary>
    /// Adds key/value pairs whose order does not matter: sorted by key, then by value (ordinal; a null value before any string), then
    /// written with their count, each key and value like <see cref="Add(string)"/>. Duplicate keys are kept. Null counts as none.
    /// </summary>
    public HandbookFingerprint AddSortedPairs(IEnumerable<KeyValuePair<string, string?>>? pairs)
    {
        var list = pairs is null ? new List<KeyValuePair<string, string?>>() : new List<KeyValuePair<string, string?>>(pairs);
        list.Sort(static (a, b) =>
        {
            int c = string.CompareOrdinal(a.Key, b.Key);
            return c != 0 ? c : string.CompareOrdinal(a.Value, b.Value);
        });
        Span<byte> head = stackalloc byte[5];
        head[0] = TagPairs;
        BinaryPrimitives.WriteInt32LittleEndian(head[1..], list.Count);
        Append(head);
        foreach (KeyValuePair<string, string?> pair in list)
        {
            Add(pair.Key);
            Add(pair.Value);
        }
        return this;
    }

    /// <summary>The fingerprint of everything added so far (no input: the XXH64 of nothing). More values may still be added.</summary>
    public ulong GetHash() => hasher.GetCurrentHash();

    /// <summary>Forgets everything added.</summary>
    public void Reset() => hasher.Reset();

    /// <summary>The fingerprint of the single string <paramref name="value"/> (<c>new HandbookFingerprint().Add(value).GetHash()</c>).</summary>
    public static ulong Of(string? value) => new HandbookFingerprint().Add(value).GetHash();

    /// <summary><paramref name="hash"/> as <see cref="HexLength"/> lower-case hex characters (safe in file names).</summary>
    public static string ToHex(ulong hash) => hash.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>Whether <paramref name="text"/> is <see cref="HexLength"/> lower-case hex characters (as <see cref="ToHex"/> writes).</summary>
    public static bool IsHex(ReadOnlySpan<char> text)
    {
        if (text.Length != HexLength)
        {
            return false;
        }
        foreach (char c in text)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The canonical bits of <paramref name="value"/>: -0 as 0, every NaN as one quiet NaN.</summary>
    internal static ulong CanonicalBits(double value)
    {
        if (double.IsNaN(value))
        {
            return CanonicalDoubleNaN;
        }
        return value == 0d ? 0UL : BitConverter.DoubleToUInt64Bits(value);
    }

    /// <summary>The canonical bits of <paramref name="value"/>: -0 as 0, every NaN as one quiet NaN.</summary>
    internal static uint CanonicalBits(float value)
    {
        if (float.IsNaN(value))
        {
            return CanonicalFloatNaN;
        }
        return value == 0f ? 0U : BitConverter.SingleToUInt32Bits(value);
    }

    /// <summary>Hashes <paramref name="bytes"/>, and passes them on to the <see cref="Mirror"/> chain.</summary>
    private void Append(ReadOnlySpan<byte> bytes)
    {
        hasher.Append(bytes);
        for (HandbookFingerprint? mirror = Mirror; mirror is not null; mirror = mirror.Mirror)
        {
            mirror.hasher.Append(bytes);
        }
    }

    private void WriteTag(byte tag)
    {
        Span<byte> bytes = stackalloc byte[1];
        bytes[0] = tag;
        Append(bytes);
    }

    private void AppendChars(ReadOnlySpan<char> chars)
    {
        if (BitConverter.IsLittleEndian)
        {
            Append(MemoryMarshal.AsBytes(chars));
            return;
        }
        Span<byte> unit = stackalloc byte[2];
        foreach (char c in chars)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(unit, c);
            Append(unit);
        }
    }
}

/// <summary>The language entries of a setup hashed per asset domain (pure), so a page depends only on the domains it uses.</summary>
public static class HandbookLangHashes
{
    /// <summary>The domain of a key without a <c>':'</c> (or with nothing before it): vanilla's default domain.</summary>
    public const string DefaultDomain = "game";

    /// <summary>
    /// The domain of the language key <paramref name="key"/>: the text before the first <c>':'</c>, or <see cref="DefaultDomain"/> when
    /// there is no <c>':'</c> or nothing before it (null counts as ""). Ordinal and case-sensitive: no case folding.
    /// </summary>
    public static string DomainOf(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return DefaultDomain;
        }
        int colon = key.IndexOf(':', StringComparison.Ordinal);
        return colon <= 0 ? DefaultDomain : key[..colon];
    }

    /// <summary>
    /// The hash of every domain's entries in <paramref name="entries"/> (key, translated text), by domain (<see cref="DomainOf"/>; ordinal
    /// keys). Each entry is hashed as its full key and its text (<see cref="HandbookFingerprint.Add(string)"/>, a null text distinct from
    /// ""), and a domain's hash combines its entry hashes order-independently (<see cref="HandbookFingerprint.AddUnordered"/>), so the
    /// enumeration order never matters. Domains without entries are absent. Callers fold wildcard / regex entries into the same input
    /// (their keys carry a domain too).
    /// </summary>
    public static IReadOnlyDictionary<string, ulong> HashByDomain(IEnumerable<KeyValuePair<string, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var byDomain = new Dictionary<string, List<ulong>>(StringComparer.Ordinal);
        var entry = new HandbookFingerprint();
        foreach (KeyValuePair<string, string> pair in entries)
        {
            string domain = DomainOf(pair.Key);
            if (!byDomain.TryGetValue(domain, out List<ulong>? hashes))
            {
                hashes = new List<ulong>();
                byDomain[domain] = hashes;
            }
            entry.Reset();
            hashes.Add(entry.Add(pair.Key).Add(pair.Value).GetHash());
        }
        var result = new Dictionary<string, ulong>(byDomain.Count, StringComparer.Ordinal);
        foreach ((string domain, List<ulong> hashes) in byDomain)
        {
            result[domain] = new HandbookFingerprint().Add(domain).AddUnordered(hashes).GetHash();
        }
        return result;
    }
}
