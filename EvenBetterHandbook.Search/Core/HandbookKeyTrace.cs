using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The hashes of consecutive parts of what is added to one fingerprint (pure; diagnostics, TODO-0035): <see cref="Part"/> starts a labelled
/// part, every byte added to the target until the next part (or <see cref="Close"/>) is hashed into it through the target's
/// <see cref="HandbookFingerprint.Mirror"/>. Bytes added before the first part are in no part. The target's own result never changes.
/// Takes over the target's mirror while a part is open. Not thread safe.
/// </summary>
internal sealed class HandbookFingerprintParts
{
    private readonly HandbookFingerprint target;
    private readonly HandbookFingerprint part = new();
    private readonly List<(string Label, ulong Hash)> done = new();
    private string? label;

    /// <summary>Hashes the parts of what is added to <paramref name="target"/>.</summary>
    public HandbookFingerprintParts(HandbookFingerprint target)
    {
        ArgumentNullException.ThrowIfNull(target);
        this.target = target;
    }

    /// <summary>The closed parts, in order.</summary>
    public IReadOnlyList<(string Label, ulong Hash)> Parts => done;

    /// <summary>Closes the open part, if any, and opens the part <paramref name="name"/>.</summary>
    public void Part(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Close();
        part.Reset();
        target.Mirror = part;
        label = name;
    }

    /// <summary>Closes the open part, if any (the target's bytes go to no part until the next <see cref="Part"/>).</summary>
    public void Close()
    {
        if (label is null)
        {
            return;
        }
        done.Add((label, part.GetHash()));
        target.Mirror = null;
        label = null;
    }

    /// <summary>Closes the open part and forgets every part.</summary>
    public void Clear()
    {
        Close();
        done.Clear();
    }

    /// <summary>The closed parts (the open one closed first) as <c>label=hex</c>, space-separated; "" when there is none.</summary>
    public string Format()
    {
        Close();
        var text = new StringBuilder();
        foreach ((string name, ulong hash) in done)
        {
            if (text.Length > 0)
            {
                text.Append(' ');
            }
            text.Append(name).Append('=').Append(HandbookFingerprint.ToHex(hash));
        }
        return text.ToString();
    }
}

/// <summary>
/// The per-section and per-entry breakdown of one fingerprint key (pure; diagnostics, TODO-0035): while a section is open every byte added
/// to the key's fingerprint is also hashed into the section's hash, and while an entry is open into the entry's hash (and its
/// <see cref="Part"/>s), through <see cref="HandbookFingerprint.Mirror"/>, so the key itself is exactly what it is without a trace. A section's
/// hash covers all of its bytes (counts and flags outside its entries too), so two keys are equal exactly when every section hash is
/// (barring collisions). <see cref="Write"/> makes the dump file: one line per section (hash, entry count, the order-independent content
/// hash of its entry hashes and the as-hashed order hash, so a content change and an order change tell apart), then one line per entry,
/// grouped by section, sorted by identity (ordinal; a repeated identity gets <c>#2</c>, <c>#3</c>... in hashed order), so two dumps diff line
/// by line. <see cref="ReadSummary"/> reads a dump's key and section lines back. Takes over the key fingerprint's mirror while a section is
/// open. Not thread safe.
/// </summary>
internal sealed class HandbookKeyTrace
{
    /// <summary>The first line of a dump (its format version).</summary>
    public const string HeaderLine = "# EvenBetterHandbook key dump v1";

    /// <summary>Longest detail text kept per detail (longer ones are cut and end in "...").</summary>
    public const int MaxDetailLength = 600;

    private readonly HandbookFingerprint root;
    private readonly HandbookFingerprint section = new();
    private readonly HandbookFingerprint entry = new();
    private readonly HandbookFingerprintParts parts;
    private readonly List<TraceSection> sections = new();
    private TraceSection? current;
    private string? entryIdentity;
    private List<string>? details;

    /// <summary>A traced entry: its identity (as given), hash, part hashes (<see cref="HandbookFingerprintParts.Format"/>) and details.</summary>
    public sealed record TraceEntry(string Identity, ulong Hash, string Parts, IReadOnlyList<string> Details);

    /// <summary>A traced section: its name, the prefix of its entry lines, its hash and entries (in hashed order).</summary>
    public sealed record TraceSection(string Name, string EntryKind, List<TraceEntry> Entries)
    {
        /// <summary>The hash of every byte added while the section was open.</summary>
        public ulong Hash { get; set; }

        /// <summary>The entry hashes as a multiset (order-independent).</summary>
        public ulong ContentHash()
        {
            var hashes = new List<ulong>(Entries.Count);
            foreach (TraceEntry e in Entries)
            {
                hashes.Add(e.Hash);
            }
            return new HandbookFingerprint().AddUnordered(hashes).GetHash();
        }

        /// <summary>The entry hashes in hashed order.</summary>
        public ulong OrderHash()
        {
            var fp = new HandbookFingerprint().Add(Entries.Count);
            foreach (TraceEntry e in Entries)
            {
                fp.Add(e.Hash);
            }
            return fp.GetHash();
        }
    }

    /// <summary>A dump's key and section hashes, in file order (<see cref="ReadSummary"/>).</summary>
    public sealed record Summary(ulong Key, IReadOnlyList<(string Name, ulong Hash)> Sections);

    /// <summary>Traces what is added to <paramref name="key"/> (the fingerprint whose hash is the key).</summary>
    public HandbookKeyTrace(HandbookFingerprint key)
    {
        ArgumentNullException.ThrowIfNull(key);
        root = key;
        parts = new HandbookFingerprintParts(entry);
    }

    /// <summary>The closed sections, in order.</summary>
    public IReadOnlyList<TraceSection> Sections => sections;

    /// <summary>Closes the open section (and entry), if any, and opens the section <paramref name="name"/>.</summary>
    /// <param name="name">The section's name (one word; spaces become '_').</param>
    /// <param name="entryKind">The start of its entry lines, e.g. "collectible" or "recipe grid".</param>
    public void BeginSection(string name, string entryKind)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(entryKind);
        EndSection();
        section.Reset();
        section.Mirror = null;
        root.Mirror = section;
        current = new TraceSection(Word(name), entryKind, new List<TraceEntry>());
    }

    /// <summary>Closes the open section (and entry), if any: bytes added now are in no section.</summary>
    public void EndSection()
    {
        if (current is null)
        {
            return;
        }
        EndEntry();
        current.Hash = section.GetHash();
        root.Mirror = null;
        sections.Add(current);
        current = null;
    }

    /// <summary>Closes the open entry, if any, and opens the entry <paramref name="identity"/> of the open section (none: ignored).</summary>
    public void BeginEntry(string? identity)
    {
        if (current is null)
        {
            return;
        }
        EndEntry();
        entry.Reset();
        parts.Clear();
        section.Mirror = entry;
        entryIdentity = identity ?? "";
        details = null;
    }

    /// <summary>Opens the part <paramref name="label"/> of the open entry (closing the previous part); none open: ignored.</summary>
    public void Part(string label)
    {
        if (entryIdentity is not null)
        {
            parts.Part(label);
        }
    }

    /// <summary>Adds a free text to the open entry's line (line breaks and tabs become spaces); none open: ignored.</summary>
    public void Detail(string? text)
    {
        if (entryIdentity is not null && text is not null)
        {
            (details ??= new List<string>()).Add(Clean(text));
        }
    }

    /// <summary>Closes the open entry, if any.</summary>
    public void EndEntry()
    {
        if (current is null || entryIdentity is null)
        {
            return;
        }
        string partText = parts.Format();
        current.Entries.Add(new TraceEntry(entryIdentity, entry.GetHash(), partText, (IReadOnlyList<string>?)details ?? Array.Empty<string>()));
        section.Mirror = null;
        entryIdentity = null;
        details = null;
    }

    /// <summary>
    /// Writes the dump of the closed sections (the open one is closed first) for the key <paramref name="key"/>: <see cref="HeaderLine"/>,
    /// the <paramref name="comments"/> as <c># </c> lines, <c>key &lt;hex&gt;</c>, one
    /// <c>section &lt;name&gt; &lt;hash&gt; entries=&lt;n&gt; content=&lt;hash&gt; order=&lt;hash&gt;</c> line per section, an empty line,
    /// then per section its entry lines <c>&lt;kind&gt; &lt;identity&gt; &lt;hash&gt;[ &lt;part&gt;=&lt;hash&gt;...][ | &lt;detail&gt;...]</c>
    /// sorted by identity. Lines end in '\n'.
    /// </summary>
    public void Write(TextWriter writer, ulong key, IEnumerable<string>? comments = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        EndSection();
        writer.Write(HeaderLine);
        writer.Write('\n');
        foreach (string comment in comments ?? Array.Empty<string>())
        {
            writer.Write("# ");
            writer.Write(Clean(comment));
            writer.Write('\n');
        }
        writer.Write("key ");
        writer.Write(HandbookFingerprint.ToHex(key));
        writer.Write('\n');
        foreach (TraceSection s in sections)
        {
            writer.Write("section ");
            writer.Write(s.Name);
            writer.Write(' ');
            writer.Write(HandbookFingerprint.ToHex(s.Hash));
            writer.Write(" entries=");
            writer.Write(s.Entries.Count.ToString(CultureInfo.InvariantCulture));
            writer.Write(" content=");
            writer.Write(HandbookFingerprint.ToHex(s.ContentHash()));
            writer.Write(" order=");
            writer.Write(HandbookFingerprint.ToHex(s.OrderHash()));
            writer.Write('\n');
        }
        foreach (TraceSection s in sections)
        {
            if (s.Entries.Count == 0)
            {
                continue;
            }
            writer.Write('\n');
            foreach ((string identity, TraceEntry e) in SortedEntries(s.Entries))
            {
                writer.Write(s.EntryKind);
                writer.Write(' ');
                writer.Write(identity);
                writer.Write(' ');
                writer.Write(HandbookFingerprint.ToHex(e.Hash));
                if (e.Parts.Length > 0)
                {
                    writer.Write(' ');
                    writer.Write(e.Parts);
                }
                foreach (string detail in e.Details)
                {
                    writer.Write(" | ");
                    writer.Write(detail);
                }
                writer.Write('\n');
            }
        }
    }

    /// <summary>
    /// The entries with their line identities (<see cref="Word"/>; a repeated identity numbered <c>#2</c>, <c>#3</c>... in hashed order),
    /// sorted by line identity (ordinal; stable).
    /// </summary>
    public static List<(string Identity, TraceEntry Entry)> SortedEntries(IReadOnlyList<TraceEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var list = new List<(string Identity, TraceEntry Entry)>(entries.Count);
        foreach (TraceEntry e in entries)
        {
            string word = Word(e.Identity);
            int n = seen.TryGetValue(word, out int count) ? count + 1 : 1;
            seen[word] = n;
            list.Add((n == 1 ? word : word + "#" + n.ToString(CultureInfo.InvariantCulture), e));
        }
        // List.Sort is not stable: the numbered identities are unique, so ordinal order alone is total.
        list.Sort(static (a, b) => string.CompareOrdinal(a.Identity, b.Identity));
        return list;
    }

    /// <summary>
    /// The key and section lines of a dump (<see cref="Write"/>), read up to the first other line; null when the text is not such a dump
    /// (wrong header, no key line, a malformed section line).
    /// </summary>
    public static Summary? ReadSummary(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.ReadLine() != HeaderLine)
        {
            return null;
        }
        string? line;
        while ((line = reader.ReadLine()) is not null && line.StartsWith('#'))
        {
        }
        if (line is null || !line.StartsWith("key ", StringComparison.Ordinal) || !TryHex(line.AsSpan(4), out ulong key))
        {
            return null;
        }
        var list = new List<(string, ulong)>();
        while ((line = reader.ReadLine()) is not null && line.StartsWith("section ", StringComparison.Ordinal))
        {
            string[] fields = line.Split(' ');
            if (fields.Length < 3 || fields[1].Length == 0 || !TryHex(fields[2], out ulong hash))
            {
                return null;
            }
            list.Add((fields[1], hash));
        }
        return new Summary(key, list);
    }

    /// <summary>
    /// The names of the sections whose hash differs between <paramref name="before"/> and <paramref name="now"/>, or that only one has: in
    /// <paramref name="now"/>'s order, then those only <paramref name="before"/> has, in its order. A repeated name compares its first
    /// occurrence.
    /// </summary>
    public static List<string> DifferingSections(IReadOnlyList<(string Name, ulong Hash)> before, IReadOnlyList<(string Name, ulong Hash)> now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        var old = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach ((string name, ulong hash) in before)
        {
            old.TryAdd(name, hash);
        }
        var differ = new List<string>();
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string name, ulong hash) in now)
        {
            if (named.Add(name) && (!old.TryGetValue(name, out ulong was) || was != hash))
            {
                differ.Add(name);
            }
        }
        foreach ((string name, _) in before)
        {
            if (named.Add(name))
            {
                differ.Add(name);
            }
        }
        return differ;
    }

    /// <summary>The closed sections' names and hashes (the open one closed first).</summary>
    public List<(string Name, ulong Hash)> SectionHashes()
    {
        EndSection();
        var list = new List<(string, ulong)>(sections.Count);
        foreach (TraceSection s in sections)
        {
            list.Add((s.Name, s.Hash));
        }
        return list;
    }

    /// <summary><paramref name="text"/> as one word of a dump line: whitespace and control characters become '_'; empty: "(none)".</summary>
    public static string Word(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "(none)";
        }
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (char.IsWhiteSpace(chars[i]) || char.IsControl(chars[i]))
            {
                chars[i] = '_';
            }
        }
        return new string(chars);
    }

    /// <summary>
    /// <paramref name="text"/> on one line: line breaks, tabs and other control characters become spaces; cut to
    /// <see cref="MaxDetailLength"/> (then ending in "...").
    /// </summary>
    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool cut = text.Length > MaxDetailLength;
        var chars = (cut ? text[..MaxDetailLength] : text).ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (char.IsControl(chars[i]))
            {
                chars[i] = ' ';
            }
        }
        return cut ? new string(chars) + "..." : new string(chars);
    }

    private static bool TryHex(ReadOnlySpan<char> text, out ulong value)
    {
        value = 0;
        return HandbookFingerprint.IsHex(text)
            && ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}
