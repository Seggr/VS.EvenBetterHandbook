using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// An item page made from the cache whose live search texts, computed when it was opened, differ from the cached ones (DES-0002 section 6,
/// heal on open): the shard entry it was made from gets the live texts, its fingerprint kept.
/// </summary>
/// <param name="Owner">The owner (shard) of the page.</param>
/// <param name="PageCode">The page code.</param>
/// <param name="Fingerprint">The fingerprint the page was made under: only an entry with this fingerprint is healed (a later build may
/// have replaced the entry).</param>
/// <param name="Title">The live title (vanilla's <c>TextCacheTitle</c>).</param>
/// <param name="Body">The live full text (vanilla's <c>TextCacheAll</c>).</param>
public sealed record HandbookPageHeal(string Owner, string PageCode, ulong Fingerprint, string Title, string Body);

/// <summary>Applies heals (<see cref="HandbookPageHeal"/>) to a shard's entries (pure).</summary>
public static class HandbookShardHeal
{
    /// <summary>
    /// <paramref name="entries"/> with <paramref name="heals"/> applied: an active entry (hidden ones included) whose page code and
    /// fingerprint equal a heal's gets the heal's title and body; every other value (fingerprint, flags, last seen time, the other indexed
    /// values) is kept, and so is the order. A page code healed twice: the last heal wins. Returns null when no entry changed (nothing to
    /// write); <paramref name="applied"/> counts the entries whose texts changed. Null entries and heals are skipped (a null entry is
    /// dropped from a returned list).
    /// </summary>
    public static List<HandbookShardEntry>? Apply(IReadOnlyList<HandbookShardEntry> entries, IEnumerable<HandbookPageHeal> heals, out int applied)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(heals);
        applied = 0;
        var byCode = new Dictionary<string, HandbookPageHeal>(StringComparer.Ordinal);
        foreach (HandbookPageHeal heal in heals)
        {
            if (heal is not null && !string.IsNullOrEmpty(heal.PageCode))
            {
                byCode[heal.PageCode] = heal;
            }
        }
        if (byCode.Count == 0)
        {
            return null;
        }
        var result = new List<HandbookShardEntry>(entries.Count);
        foreach (HandbookShardEntry entry in entries)
        {
            if (entry?.Entry is null)
            {
                continue;
            }
            if (!entry.Inactive && byCode.TryGetValue(entry.PageCode, out HandbookPageHeal? heal) && entry.Fingerprint == heal.Fingerprint
                && (!string.Equals(entry.Entry.Title ?? "", heal.Title ?? "", StringComparison.Ordinal)
                    || !string.Equals(entry.Entry.Body ?? "", heal.Body ?? "", StringComparison.Ordinal)))
            {
                result.Add(entry with { Entry = entry.Entry with { Title = heal.Title ?? "", Body = heal.Body ?? "" } });
                applied++;
            }
            else
            {
                result.Add(entry);
            }
        }
        return applied > 0 ? result : null;
    }
}
