using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EvenBetterHandbook.Core;

/// <summary>The page codes of one owner that churned at a cache write (<see cref="HandbookShardChurn.Compute"/>).</summary>
/// <param name="Owner">The owner (shard).</param>
/// <param name="Deactivated">Page codes whose active cached entry is not a current page any more (deactivated by this write), in shard
/// order.</param>
/// <param name="Added">Current page codes no loaded shard held (new entries of this write), in page order.</param>
public sealed record HandbookOwnerChurn(string Owner, IReadOnlyList<string> Deactivated, IReadOnlyList<string> Added);

/// <summary>How the rebuilt pages of a cache write split (<see cref="HandbookShardChurn.CountRebuilds"/>).</summary>
/// <param name="FingerprintMiss">Pages with a fingerprint whose cached entry exists but did not match (different fingerprint, or none).</param>
/// <param name="New">Pages with a fingerprint and no cached entry at all.</param>
/// <param name="WithoutFingerprint">Pages without a fingerprint (recipes, guides, other mods' pages): stored for the preview only.</param>
public readonly record struct HandbookRebuildCounts(int FingerprintMiss, int New, int WithoutFingerprint)
{
    /// <summary>The item pages rebuilt: <see cref="FingerprintMiss"/> + <see cref="New"/>.</summary>
    public int ItemPages => FingerprintMiss + New;
}

/// <summary>
/// Cache write diagnostics (pure; DES-0002 P3b): which page codes come and go between the loaded shards and this session's pages
/// (a page code that changes every load forces a shard rewrite every load), and how the rebuilt pages split.
/// </summary>
public static class HandbookShardChurn
{
    /// <summary>
    /// Per owner (ordinal order; owners with nothing to report left out): the page codes whose active entry in <paramref name="loaded"/>
    /// is not among <paramref name="pages"/> (deactivated, under the owner of the shard holding it), and the page codes of
    /// <paramref name="pages"/> no loaded shard holds, active or inactive (new, under the page's owner). Each code once per owner and
    /// list; null shards, null entries and empty page codes are skipped; a null owner counts as "".
    /// </summary>
    public static IReadOnlyList<HandbookOwnerChurn> Compute(IEnumerable<HandbookShard> loaded, IEnumerable<HandbookCurrentPage> pages)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(pages);
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        var currentOrder = new List<string>();
        foreach (HandbookCurrentPage page in pages)
        {
            if (string.IsNullOrEmpty(page.PageCode))
            {
                continue;
            }
            if (!current.ContainsKey(page.PageCode))
            {
                currentOrder.Add(page.PageCode);
            }
            // The last page of a code wins (like the planner).
            current[page.PageCode] = page.Owner ?? "";
        }
        var known = new HashSet<string>(StringComparer.Ordinal);
        var deactivated = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        var seenDeactivated = new HashSet<(string, string)>();
        foreach (HandbookShard shard in loaded)
        {
            if (shard?.Entries is null)
            {
                continue;
            }
            string owner = shard.Owner ?? "";
            foreach (HandbookShardEntry entry in shard.Entries)
            {
                if (entry?.Entry is null || string.IsNullOrEmpty(entry.PageCode))
                {
                    continue;
                }
                known.Add(entry.PageCode);
                if (!entry.Inactive && !current.ContainsKey(entry.PageCode) && seenDeactivated.Add((owner, entry.PageCode)))
                {
                    GetList(deactivated, owner).Add(entry.PageCode);
                }
            }
        }
        var added = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string code in currentOrder)
        {
            if (!known.Contains(code))
            {
                GetList(added, current[code]).Add(code);
            }
        }
        var owners = new SortedSet<string>(deactivated.Keys, StringComparer.Ordinal);
        owners.UnionWith(added.Keys);
        var result = new List<HandbookOwnerChurn>(owners.Count);
        foreach (string owner in owners)
        {
            result.Add(new HandbookOwnerChurn(owner,
                deactivated.TryGetValue(owner, out List<string>? gone) ? gone : Array.Empty<string>(),
                added.TryGetValue(owner, out List<string>? fresh) ? fresh : Array.Empty<string>()));
        }
        return result;
    }

    /// <summary>
    /// <paramref name="codes"/> for one log line: the first <paramref name="cap"/> joined with ", ", then <c>" (+n more)"</c> when some were
    /// left out (<paramref name="cap"/> 0 or less: only that count). Empty for no codes.
    /// </summary>
    public static string Summarize(IReadOnlyList<string> codes, int cap)
    {
        ArgumentNullException.ThrowIfNull(codes);
        if (codes.Count == 0)
        {
            return "";
        }
        int shown = Math.Clamp(cap, 0, codes.Count);
        string list = string.Join(", ", codes.Take(shown));
        int more = codes.Count - shown;
        if (more == 0)
        {
            return list;
        }
        string tail = "+" + more.ToString(CultureInfo.InvariantCulture) + " more";
        return shown == 0 ? "(" + tail + ")" : list + " (" + tail + ")";
    }

    /// <summary>
    /// How the Rebuild decisions of <paramref name="plan"/> split: a decision with a fingerprint whose page code one of
    /// <paramref name="loaded"/> holds (any owner, active or inactive) is a fingerprint miss, one with a fingerprint and no cached entry is
    /// new, one without a fingerprint is counted apart.
    /// </summary>
    public static HandbookRebuildCounts CountRebuilds(HandbookReusePlan plan, IEnumerable<HandbookShard> loaded)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(loaded);
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (HandbookShard shard in loaded)
        {
            if (shard?.Entries is null)
            {
                continue;
            }
            foreach (HandbookShardEntry entry in shard.Entries)
            {
                if (entry?.Entry is not null && !string.IsNullOrEmpty(entry.PageCode))
                {
                    known.Add(entry.PageCode);
                }
            }
        }
        int miss = 0;
        int fresh = 0;
        int without = 0;
        foreach (HandbookPageDecision decision in plan.Pages)
        {
            if (decision.Action != HandbookReuseAction.Rebuild)
            {
                continue;
            }
            if (!decision.Fingerprint.HasValue)
            {
                without++;
            }
            else if (known.Contains(decision.PageCode))
            {
                miss++;
            }
            else
            {
                fresh++;
            }
        }
        return new HandbookRebuildCounts(miss, fresh, without);
    }

    private static List<string> GetList(SortedDictionary<string, List<string>> map, string key)
    {
        if (!map.TryGetValue(key, out List<string>? list))
        {
            list = new List<string>();
            map[key] = list;
        }
        return list;
    }
}
