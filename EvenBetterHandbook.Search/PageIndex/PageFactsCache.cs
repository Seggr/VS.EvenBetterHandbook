using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EvenBetterHandbook.PageIndex;

/// <summary>The saved facts of one item (pure).</summary>
/// <param name="Fingerprint">The hash of everything the facts were made from.</param>
/// <param name="Key">The item's <see cref="PageKey"/>.</param>
/// <param name="LastSeenDay">The last day it was used (days since 1970, refreshed once a week).</param>
/// <param name="Facts">The facts.</param>
internal sealed record PageFactsEntry(ulong Fingerprint, string Key, int LastSeenDay, PageFacts Facts);

/// <summary>The content of an <c>.ebhfacts</c> file: the saved facts of one asset domain (pure).</summary>
internal static class PageFactsFormat
{
    public const string Extension = ".ebhfacts";

    /// <summary>The highest <see cref="PageRelation"/>.</summary>
    private const byte LastRelation = (byte)PageRelation.Transitioned;

    public static void Write(BinaryWriter writer, IReadOnlyCollection<PageFactsEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(entries);
        var strings = new PageIndexFile.StringTable();
        using var body = new MemoryStream();
        using (var w = new BinaryWriter(body, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            void Strings(IReadOnlyList<string> list)
            {
                w.Write7BitEncodedInt(list.Count);
                foreach (string value in list)
                {
                    w.Write7BitEncodedInt(strings[value]);
                }
            }
            foreach (PageFactsEntry entry in entries)
            {
                PageFacts facts = entry.Facts;
                w.Write(entry.Fingerprint);
                w.Write(entry.LastSeenDay);
                w.Write7BitEncodedInt(strings[entry.Key]);
                w.Write((uint)facts.Traits);
                w.Write((uint)facts.Unknown);
                w.Write((uint)facts.Failed);
                w.Write((uint)facts.Fits);
                w.Write((uint)facts.Stores);
                w.Write(facts.BurnTemperature);
                w.Write7BitEncodedInt(facts.Outputs.Count);
                foreach (PageOutput output in facts.Outputs)
                {
                    w.Write((byte)output.Relation);
                    w.Write7BitEncodedInt(strings[output.Target]);
                }
                Strings(facts.Displays);
                Strings(facts.Surfaces);
                Strings(facts.DressTypes);
                Strings(facts.HoldsDress);
            }
        }
        strings.Write(writer);
        writer.Write7BitEncodedInt(entries.Count);
        writer.Write(body.GetBuffer(), 0, (int)body.Length);
    }

    public static List<PageFactsEntry> Read(BinaryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        string[] strings = PageIndexFile.StringTable.Read(reader);
        IReadOnlyList<string> Strings()
        {
            int length = PageIndexFile.ReadCount(reader);
            if (length == 0)
            {
                return Array.Empty<string>();
            }
            var list = new string[length];
            for (int i = 0; i < length; i++)
            {
                list[i] = PageIndexFile.StringTable.Next(reader, strings);
            }
            return list;
        }
        int count = PageIndexFile.ReadCount(reader, 34);
        var entries = new List<PageFactsEntry>(count);
        for (int e = 0; e < count; e++)
        {
            ulong fingerprint = reader.ReadUInt64();
            int day = reader.ReadInt32();
            string key = PageIndexFile.StringTable.Next(reader, strings);
            var traits = (PageTraits)reader.ReadUInt32();
            var unknown = (PageUnknown)reader.ReadUInt32();
            var failed = (PageUnknown)reader.ReadUInt32();
            if ((failed & ~unknown) != 0)
            {
                throw new InvalidDataException("a failed question with an answer");
            }
            var fits = (PageStorage)reader.ReadUInt32();
            var stores = (PageStorage)reader.ReadUInt32();
            int burn = reader.ReadInt32();
            int length = PageIndexFile.ReadCount(reader, 2);
            PageOutput[] outputs = length == 0 ? Array.Empty<PageOutput>() : new PageOutput[length];
            for (int i = 0; i < length; i++)
            {
                byte relation = reader.ReadByte();
                if (relation > LastRelation)
                {
                    throw new InvalidDataException("bad relation");
                }
                outputs[i] = new PageOutput((PageRelation)relation, PageIndexFile.StringTable.Next(reader, strings));
            }
            entries.Add(new PageFactsEntry(fingerprint, key, day, new PageFacts
            {
                Traits = traits,
                Unknown = unknown,
                Failed = failed,
                Fits = fits,
                Stores = stores,
                BurnTemperature = burn,
                Outputs = outputs,
                Displays = Strings(),
                Surfaces = Strings(),
                DressTypes = Strings(),
                HoldsDress = Strings(),
            }));
        }
        return entries;
    }
}

/// <summary>
/// The saved facts of every asset domain and what has to be written back (pure, not thread safe). Facts are found by their fingerprint, so
/// two worlds in which an item differs (another set of mods) keep one entry each and neither has to be read again. Entries nothing used for
/// <see cref="RetentionDays"/> go.
/// </summary>
internal sealed class PageFactsCache
{
    /// <summary>How long unused facts are kept (the time of the handbook cache's shards).</summary>
    public const int RetentionDays = 30;

    /// <summary>How old <see cref="PageFactsEntry.LastSeenDay"/> may get before a file is written only to refresh it.</summary>
    public const int RefreshDays = 7;

    private readonly int today;
    private readonly Dictionary<string, Domain> domains = new(StringComparer.Ordinal);

    private sealed class Domain
    {
        public readonly Dictionary<ulong, PageFactsEntry> Entries = new();
        public bool Changed;
    }

    /// <param name="today">Today (days since 1970).</param>
    public PageFactsCache(int today) => this.today = today;

    /// <summary>The day number of <paramref name="utc"/>.</summary>
    public static int Day(DateTime utc) => (int)(utc - DateTime.UnixEpoch).TotalDays;

    /// <summary>Adds what the file of <paramref name="owner"/> held.</summary>
    public void Load(string owner, IEnumerable<PageFactsEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Domain domain = Of(owner);
        foreach (PageFactsEntry entry in entries)
        {
            // A clock that was set back must not keep an entry forever.
            if (entry.LastSeenDay < today - RetentionDays || entry.LastSeenDay > today + RetentionDays)
            {
                domain.Changed = true;
                continue;
            }
            domain.Entries[entry.Fingerprint] = entry;
        }
    }

    /// <summary>The saved facts of <paramref name="key"/> made from exactly <paramref name="fingerprint"/>, or null. Facts with a question
    /// that failed (then unknown) hold for <see cref="RefreshDays"/>: one item that always fails must not make every load wait for it.</summary>
    public PageFacts? Find(string key, ulong fingerprint)
    {
        Domain domain = Of(PageKey.Owner(key));
        if (!domain.Entries.TryGetValue(fingerprint, out PageFactsEntry? entry) || !string.Equals(entry.Key, key, StringComparison.Ordinal))
        {
            return null;
        }
        if (Math.Abs(today - entry.LastSeenDay) >= RefreshDays)
        {
            if (entry.Facts.Failed != 0)
            {
                // What failed may work by now.
                return null;
            }
            domain.Changed = true;
            domain.Entries[fingerprint] = entry with { LastSeenDay = today };
        }
        return entry.Facts;
    }

    /// <summary>Keeps facts read from the game.</summary>
    public void Add(string key, ulong fingerprint, PageFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if ((facts.Failed & ~facts.Unknown) != 0)
        {
            throw new ArgumentException("a failed question must be unknown", nameof(facts));
        }
        Domain domain = Of(PageKey.Owner(key));
        domain.Changed = true;
        domain.Entries[fingerprint] = new PageFactsEntry(fingerprint, key, today, facts);
    }

    /// <summary>
    /// The domains whose file has to be written, with everything that belongs into it (in a stable order; empty: delete the file). Every
    /// change is returned once.
    /// </summary>
    public List<(string Owner, List<PageFactsEntry> Entries)> TakeChanges()
    {
        var changes = new List<(string Owner, List<PageFactsEntry> Entries)>();
        foreach ((string owner, Domain domain) in domains.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            if (!domain.Changed)
            {
                continue;
            }
            domain.Changed = false;
            // Entries used this session but not refreshed keep their day: it is less than a week old.
            changes.Add((owner, domain.Entries.Values.OrderBy(e => e.Key, StringComparer.Ordinal).ThenBy(e => e.Fingerprint).ToList()));
        }
        return changes;
    }

    private Domain Of(string owner)
    {
        if (!domains.TryGetValue(owner, out Domain? domain))
        {
            domains[owner] = domain = new Domain();
        }
        return domain;
    }
}
