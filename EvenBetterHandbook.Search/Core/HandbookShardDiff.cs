using System;
using System.Collections.Generic;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Compares cached pages (pure): whether a page's indexed values changed (<see cref="SameContent"/>) and whether a shard's final entries
/// differ from what its file holds (<see cref="SameShard"/>), so the store rewrites only shards that really changed.
/// </summary>
public static class HandbookShardDiff
{
    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> hold the same indexed values: page code, title, body, kind, category, domain,
    /// creative tabs (in order, null tabs skipped), duplicate flag, search weight, visibility, item page flag, components, keywords, exclusion, custom
    /// categories, scope texts and boost (strings ordinal, floats exactly; null strings count as "", except the category code, which is
    /// compared exactly: null and "" differ, as the shard format keeps them apart and the index treats them differently).
    /// <see cref="HandbookEntry.Order"/>
    /// is left out: it is this session's list position and is given again whenever a cached entry is used. Two nulls are the same.
    /// </summary>
    public static bool SameContent(HandbookEntry? a, HandbookEntry? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }
        if (a is null || b is null)
        {
            return false;
        }
        return Same(a.Key, b.Key)
            && Same(a.Title, b.Title)
            && Same(a.Body, b.Body)
            && a.Kind == b.Kind
            && string.Equals(a.CategoryCode, b.CategoryCode, StringComparison.Ordinal)
            && Same(a.Domain, b.Domain)
            && SameTabs(a.CreativeTabs, b.CreativeTabs)
            && a.IsDuplicate == b.IsDuplicate
            && a.SearchWeight.Equals(b.SearchWeight)
            && a.Visible == b.Visible
            && a.IsItemPage == b.IsItemPage
            && Same(a.Components, b.Components)
            && Same(a.Keywords, b.Keywords)
            && a.ExcludedFromSearch == b.ExcludedFromSearch
            && Same(a.CustomCategories, b.CustomCategories)
            && (a.ScopeTexts ?? HandbookScopeTexts.Empty).Equals(b.ScopeTexts ?? HandbookScopeTexts.Empty)
            && a.Boost.Equals(b.Boost);
    }

    /// <summary>
    /// Whether the shard entries <paramref name="after"/> (what would be written) hold nothing new compared with <paramref name="before"/>
    /// (what the file holds; null: no file): the same page codes (ordinal; order ignored), and per page the same fingerprint, inactive
    /// flag, hidden flag (<see cref="IsHidden"/>) and indexed values (<see cref="SameContent"/>), and a last seen time that moved by less than
    /// <see cref="HandbookReusePlanner.LastSeenRefresh"/>. <paramref name="before"/> holding a page code twice is never the same (the file
    /// must be rewritten deduplicated), nor is <paramref name="after"/> holding one twice. No file and nothing to write are the same; null
    /// entries are skipped. Pass the entries exactly as read from the file (<see cref="HandbookShard.Entries"/>), not a deduplicated view.
    /// </summary>
    public static bool SameShard(IReadOnlyList<HandbookShardEntry>? before, IReadOnlyList<HandbookShardEntry> after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var old = new Dictionary<string, HandbookShardEntry>(StringComparer.Ordinal);
        if (before is not null)
        {
            foreach (HandbookShardEntry entry in before)
            {
                // A file holding a page twice (or the entries of two files of one owner holding the same page) must be rewritten deduped.
                if (entry?.Entry is not null && !string.IsNullOrEmpty(entry.PageCode) && !old.TryAdd(entry.PageCode, entry))
                {
                    return false;
                }
            }
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (HandbookShardEntry entry in after)
        {
            if (entry?.Entry is null || string.IsNullOrEmpty(entry.PageCode))
            {
                continue;
            }
            if (!seen.Add(entry.PageCode) || !old.TryGetValue(entry.PageCode, out HandbookShardEntry? was))
            {
                return false;
            }
            if (was.Fingerprint != entry.Fingerprint
                || was.Inactive != entry.Inactive
                || IsHidden(was) != IsHidden(entry)
                || (HandbookShardFormat.ToUtc(entry.LastSeenUtc) - HandbookShardFormat.ToUtc(was.LastSeenUtc)).Duration() >= HandbookReusePlanner.LastSeenRefresh
                || !SameContent(was.Entry, entry.Entry))
            {
                return false;
            }
        }
        return seen.Count == old.Count;
    }

    /// <summary>The hidden flag as the shard format keeps it: only on an active entry (<see cref="HandbookShardFormat.EntryState"/>).</summary>
    public static bool IsHidden(HandbookShardEntry entry) => entry is { Hidden: true, Inactive: false };

    private static bool Same(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.Ordinal);

    private static bool SameTabs(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        int countA = a?.Count ?? 0;
        int countB = b?.Count ?? 0;
        int i = 0;
        int j = 0;
        while (true)
        {
            while (i < countA && a![i] is null)
            {
                i++;
            }
            while (j < countB && b![j] is null)
            {
                j++;
            }
            if (i == countA || j == countB)
            {
                return i == countA && j == countB;
            }
            if (!string.Equals(a![i], b![j], StringComparison.Ordinal))
            {
                return false;
            }
            i++;
            j++;
        }
    }
}
