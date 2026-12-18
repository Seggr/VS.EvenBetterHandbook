using System;
using System.Collections.Generic;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>What the build does with one page.</summary>
public enum HandbookReuseAction
{
    /// <summary>Build the page for real (no cached entry, a different fingerprint, or no fingerprint).</summary>
    Rebuild = 0,

    /// <summary>Make the page from its cached entry (<see cref="HandbookPageDecision.Cached"/>).</summary>
    Reuse,
}

/// <summary>A page of this session as the reuse planner sees it.</summary>
/// <param name="PageCode">The page code.</param>
/// <param name="Owner">The page's owner (shard): the domain of its collectible, or the resolved owner of another page. Null counts as "".</param>
/// <param name="Fingerprint">The fingerprint of the page's inputs; null when fingerprinting is unavailable or disabled (always rebuilt).</param>
/// <param name="Hidden">Whether the page exists this session but another mod's page list patch removed it from the list (kept active as a
/// hidden entry: <see cref="HandbookShardEntry.Hidden"/>); null when not known yet (the plan made before the build: a reused entry keeps
/// its cached flag).</param>
public readonly record struct HandbookCurrentPage(string PageCode, string Owner, ulong? Fingerprint, bool? Hidden = null);

/// <summary>The planner's decision for one page.</summary>
/// <param name="PageCode">The page code.</param>
/// <param name="Owner">The page's owner (the shard its entry belongs to from now on).</param>
/// <param name="Fingerprint">The page's current fingerprint (null: none).</param>
/// <param name="Action">Reuse or rebuild.</param>
/// <param name="Cached">For <see cref="HandbookReuseAction.Reuse"/>: the cached entry, active and seen now; else null.</param>
public readonly record struct HandbookPageDecision(string PageCode, string Owner, ulong? Fingerprint, HandbookReuseAction Action,
    HandbookShardEntry? Cached);

/// <summary>The planned contents of one owner's shard.</summary>
public sealed class HandbookShardPlan
{
    internal HandbookShardPlan(string owner, bool loaded, bool ownerPresent, IReadOnlyList<HandbookShardEntry> entries,
        IReadOnlyList<string> pendingPageCodes, bool changed)
    {
        Owner = owner;
        Loaded = loaded;
        OwnerPresent = ownerPresent;
        Entries = entries;
        PendingPageCodes = pendingPageCodes;
        Changed = changed;
    }

    /// <summary>The owner.</summary>
    public string Owner { get; }

    /// <summary>Whether a shard of this owner was among the loaded ones.</summary>
    public bool Loaded { get; }

    /// <summary>Whether the owner is present this session (in the present owners, or owning a current page).</summary>
    public bool OwnerPresent { get; }

    /// <summary>
    /// The entries known now: the reused pages (active, last seen now; in page order), then the kept inactive entries (in their shard's
    /// order). The rebuilt pages are not in it (<see cref="PendingPageCodes"/>; add them with <see cref="Complete"/>).
    /// </summary>
    public IReadOnlyList<HandbookShardEntry> Entries { get; }

    /// <summary>The page codes of this owner's pages to rebuild, in page order: their new entries belong in this shard.</summary>
    public IReadOnlyList<string> PendingPageCodes { get; }

    /// <summary>
    /// Whether <see cref="Entries"/> differs from the loaded shard (an entry added, moved, removed, pruned, deactivated or reactivated,
    /// or a reused entry's last seen time moved by at least <see cref="HandbookReusePlanner.LastSeenRefresh"/>). Write the shard when this
    /// is true or <see cref="PendingPageCodes"/> is not empty; delete it when <see cref="IsEmpty"/>.
    /// </summary>
    public bool Changed { get; }

    /// <summary>Whether the shard holds nothing (no entries, nothing pending).</summary>
    public bool IsEmpty => Entries.Count == 0 && PendingPageCodes.Count == 0;

    /// <summary>
    /// The shard's final entries once the pending pages are built: <see cref="Entries"/> without the page codes of
    /// <paramref name="rebuilt"/>, then <paramref name="rebuilt"/> (a page code given twice: the last wins; null entries skipped).
    /// A pending page missing from <paramref name="rebuilt"/> is simply left out.
    /// </summary>
    public List<HandbookShardEntry> Complete(IEnumerable<HandbookShardEntry> rebuilt)
    {
        ArgumentNullException.ThrowIfNull(rebuilt);
        var fresh = new List<HandbookShardEntry>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (HandbookShardEntry entry in rebuilt)
        {
            if (entry?.Entry is null || string.IsNullOrEmpty(entry.PageCode))
            {
                continue;
            }
            if (index.TryGetValue(entry.PageCode, out int at))
            {
                fresh[at] = entry;
            }
            else
            {
                index[entry.PageCode] = fresh.Count;
                fresh.Add(entry);
            }
        }
        var result = new List<HandbookShardEntry>(Entries.Count + fresh.Count);
        foreach (HandbookShardEntry entry in Entries)
        {
            if (!index.ContainsKey(entry.PageCode))
            {
                result.Add(entry);
            }
        }
        result.AddRange(fresh);
        return result;
    }
}

/// <summary>The outcome of <see cref="HandbookReusePlanner.Plan"/>.</summary>
public sealed class HandbookReusePlan
{
    private readonly Dictionary<string, int> pageIndex;

    internal HandbookReusePlan(List<HandbookPageDecision> pages, Dictionary<string, HandbookShardPlan> shards, int reactivated,
        int deactivated, int pruned, int hidden)
    {
        Pages = pages;
        Shards = shards;
        pageIndex = new Dictionary<string, int>(pages.Count, StringComparer.Ordinal);
        for (int i = 0; i < pages.Count; i++)
        {
            pageIndex[pages[i].PageCode] = i;
            if (pages[i].Action == HandbookReuseAction.Reuse)
            {
                ReuseCount++;
            }
            else
            {
                RebuildCount++;
            }
        }
        ReactivatedCount = reactivated;
        DeactivatedCount = deactivated;
        PrunedCount = pruned;
        HiddenCount = hidden;
    }

    /// <summary>One decision per distinct page code, in the order of each code's last occurrence among the current pages.</summary>
    public IReadOnlyList<HandbookPageDecision> Pages { get; }

    /// <summary>The planned shards by owner (ordinal): every loaded shard's owner and every current page's owner.</summary>
    public IReadOnlyDictionary<string, HandbookShardPlan> Shards { get; }

    /// <summary>The pages reused.</summary>
    public int ReuseCount { get; }

    /// <summary>The pages rebuilt.</summary>
    public int RebuildCount { get; }

    /// <summary>The current pages whose cached entry was inactive (reused or rebuilt).</summary>
    public int ReactivatedCount { get; }

    /// <summary>The entries that became inactive.</summary>
    public int DeactivatedCount { get; }

    /// <summary>The inactive entries dropped for being older than the retention.</summary>
    public int PrunedCount { get; }

    /// <summary>The current pages planned as hidden (<see cref="HandbookCurrentPage.Hidden"/> true).</summary>
    public int HiddenCount { get; }

    /// <summary>The decision for <paramref name="pageCode"/> (ordinal), when it is a current page.</summary>
    public bool TryGetDecision(string pageCode, out HandbookPageDecision decision)
    {
        if (pageCode is not null && pageIndex.TryGetValue(pageCode, out int i))
        {
            decision = Pages[i];
            return true;
        }
        decision = default;
        return false;
    }
}

/// <summary>
/// Decides which pages of a build reuse their cached entries and what every shard holds afterwards (pure; DES-0002 sections 3 and 4).
/// <list type="bullet">
/// <item>A current page reuses the cached entry of its page code when both fingerprints are known and equal (an inactive entry is
/// reactivated); otherwise it is rebuilt. The entry is looked up in the page owner's shard first, then in the other loaded shards
/// (owners in ordinal order), so a page that changed owner can still reuse it; it moves to the page owner's shard.</item>
/// <item>Every other cached entry of a current page code is dropped (the page lives in its owner's shard).</item>
/// <item>A cached entry whose page code is not current (its owner absent, or the page gone) becomes inactive (no longer hidden), its last
/// seen time set to now; an inactive entry whose last seen time is more than the retention ago is pruned. A hidden page
/// (<see cref="HandbookCurrentPage.Hidden"/>) is current: never deactivated; a reused entry takes the page's hidden flag (the cached one
/// when the page's is not known).</item>
/// <item>Current pages sharing a page code: the last one wins.</item>
/// </list>
/// </summary>
public static class HandbookReusePlanner
{
    /// <summary>How long inactive entries are kept (30 days).</summary>
    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(30);

    /// <summary>The smallest move of a reused entry's last seen time that alone makes its shard <see cref="HandbookShardPlan.Changed"/>
    /// (1 day), so an unchanged setup does not rewrite every shard on every load.</summary>
    public static readonly TimeSpan LastSeenRefresh = TimeSpan.FromDays(1);

    /// <summary>
    /// Plans a build. <paramref name="shards"/>: the loaded shards (null ones skipped; two shards of one owner are merged; within an owner
    /// a page code given twice keeps the last entry). <paramref name="presentOwners"/>: the owners present this session (only reported,
    /// <see cref="HandbookShardPlan.OwnerPresent"/>: an entry's fate depends on its page code being current). <paramref name="pages"/>:
    /// this session's pages (null or empty page codes skipped). <paramref name="nowUtc"/>: the current time (local converted, unspecified
    /// taken as UTC). <paramref name="retention"/>: how long inactive entries are kept (<see cref="DefaultRetention"/> when null; negative
    /// counts as zero).
    /// </summary>
    public static HandbookReusePlan Plan(IEnumerable<HandbookShard> shards, IEnumerable<string> presentOwners,
        IEnumerable<HandbookCurrentPage> pages, DateTime nowUtc, TimeSpan? retention = null)
    {
        ArgumentNullException.ThrowIfNull(shards);
        ArgumentNullException.ThrowIfNull(presentOwners);
        ArgumentNullException.ThrowIfNull(pages);
        DateTime now = HandbookShardFormat.ToUtc(nowUtc);
        TimeSpan keep = retention ?? DefaultRetention;
        if (keep < TimeSpan.Zero)
        {
            keep = TimeSpan.Zero;
        }

        // Loaded entries by owner, deduplicated by page code (last wins, at its last position).
        var loaded = new Dictionary<string, List<HandbookShardEntry>>(StringComparer.Ordinal);
        foreach (HandbookShard shard in shards)
        {
            if (shard?.Entries is null)
            {
                continue;
            }
            string owner = shard.Owner ?? "";
            if (!loaded.TryGetValue(owner, out List<HandbookShardEntry>? list))
            {
                list = new List<HandbookShardEntry>();
                loaded[owner] = list;
            }
            foreach (HandbookShardEntry entry in shard.Entries)
            {
                if (entry?.Entry is not null && !string.IsNullOrEmpty(entry.PageCode))
                {
                    list.Add(entry);
                }
            }
        }
        var byOwner = new Dictionary<string, Dictionary<string, HandbookShardEntry>>(StringComparer.Ordinal);
        var ownersOfCode = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach ((string owner, List<HandbookShardEntry> list) in loaded)
        {
            var codes = new Dictionary<string, HandbookShardEntry>(StringComparer.Ordinal);
            var deduped = new List<HandbookShardEntry>(list.Count);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (codes.TryAdd(list[i].PageCode, list[i]))
                {
                    deduped.Add(list[i]);
                }
            }
            deduped.Reverse();
            list.Clear();
            list.AddRange(deduped);
            byOwner[owner] = codes;
            foreach (string code in codes.Keys)
            {
                if (!ownersOfCode.TryGetValue(code, out List<string>? owners))
                {
                    owners = new List<string>();
                    ownersOfCode[code] = owners;
                }
                owners.Add(owner);
            }
        }
        foreach (List<string> owners in ownersOfCode.Values)
        {
            owners.Sort(StringComparer.Ordinal);
        }

        // Current pages, the last of each page code winning.
        var pageList = new List<HandbookCurrentPage>();
        foreach (HandbookCurrentPage page in pages)
        {
            if (!string.IsNullOrEmpty(page.PageCode))
            {
                pageList.Add(page with { Owner = page.Owner ?? "" });
            }
        }
        var lastOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < pageList.Count; i++)
        {
            lastOf[pageList[i].PageCode] = i;
        }

        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (string owner in presentOwners)
        {
            if (owner is not null)
            {
                present.Add(owner);
            }
        }

        var reusedByOwner = new Dictionary<string, List<HandbookShardEntry>>(StringComparer.Ordinal);
        var pendingByOwner = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var decisions = new List<HandbookPageDecision>(lastOf.Count);
        int reactivated = 0;
        int hiddenPages = 0;
        for (int i = 0; i < pageList.Count; i++)
        {
            HandbookCurrentPage page = pageList[i];
            if (lastOf[page.PageCode] != i)
            {
                continue;
            }
            present.Add(page.Owner);
            if (page.Hidden == true)
            {
                hiddenPages++;
            }
            HandbookShardEntry? candidate = null;
            if (ownersOfCode.TryGetValue(page.PageCode, out List<string>? holders))
            {
                // The page owner's own entry first, else the first other holder (ordinal). Every other holder's entry of this code is
                // dropped below (the page lives in its owner's shard from now on).
                candidate = byOwner.TryGetValue(page.Owner, out Dictionary<string, HandbookShardEntry>? own)
                    && own.TryGetValue(page.PageCode, out HandbookShardEntry? ownEntry)
                    ? ownEntry
                    : byOwner[holders[0]][page.PageCode];
            }
            if (candidate is not null && candidate.Inactive)
            {
                reactivated++;
            }
            if (candidate is not null && page.Fingerprint.HasValue && candidate.Fingerprint == page.Fingerprint)
            {
                HandbookShardEntry reused = candidate with
                {
                    Inactive = false,
                    LastSeenUtc = now,
                    Hidden = page.Hidden ?? (!candidate.Inactive && candidate.Hidden),
                };
                GetList(reusedByOwner, page.Owner).Add(reused);
                decisions.Add(new HandbookPageDecision(page.PageCode, page.Owner, page.Fingerprint, HandbookReuseAction.Reuse, reused));
            }
            else
            {
                GetList(pendingByOwner, page.Owner).Add(page.PageCode);
                decisions.Add(new HandbookPageDecision(page.PageCode, page.Owner, page.Fingerprint, HandbookReuseAction.Rebuild, null));
            }
        }

        // Entries of codes that are not current: deactivate, prune or keep.
        var keptByOwner = new Dictionary<string, List<HandbookShardEntry>>(StringComparer.Ordinal);
        int deactivated = 0;
        int pruned = 0;
        foreach ((string owner, List<HandbookShardEntry> list) in loaded)
        {
            var kept = GetList(keptByOwner, owner);
            foreach (HandbookShardEntry entry in list)
            {
                if (lastOf.ContainsKey(entry.PageCode))
                {
                    continue;
                }
                if (!entry.Inactive)
                {
                    kept.Add(entry with { Inactive = true, LastSeenUtc = now, Hidden = false });
                    deactivated++;
                }
                else if (now - HandbookShardFormat.ToUtc(entry.LastSeenUtc) > keep)
                {
                    pruned++;
                }
                else
                {
                    kept.Add(entry);
                }
            }
        }

        var plans = new Dictionary<string, HandbookShardPlan>(StringComparer.Ordinal);
        var allOwners = new SortedSet<string>(StringComparer.Ordinal);
        allOwners.UnionWith(loaded.Keys);
        allOwners.UnionWith(reusedByOwner.Keys);
        allOwners.UnionWith(pendingByOwner.Keys);
        foreach (string owner in allOwners)
        {
            var entries = new List<HandbookShardEntry>();
            if (reusedByOwner.TryGetValue(owner, out List<HandbookShardEntry>? reused))
            {
                entries.AddRange(reused);
            }
            if (keptByOwner.TryGetValue(owner, out List<HandbookShardEntry>? kept))
            {
                entries.AddRange(kept);
            }
            IReadOnlyList<string> pending = pendingByOwner.TryGetValue(owner, out List<string>? codes)
                ? codes
                : Array.Empty<string>();
            bool isLoaded = byOwner.TryGetValue(owner, out Dictionary<string, HandbookShardEntry>? before);
            bool shardChanged = Differs(before, entries);
            plans[owner] = new HandbookShardPlan(owner, isLoaded, present.Contains(owner), entries, pending, shardChanged);
        }
        return new HandbookReusePlan(decisions, plans, reactivated, deactivated, pruned, hiddenPages);
    }

    private static List<T> GetList<T>(Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out List<T>? list))
        {
            list = new List<T>();
            map[key] = list;
        }
        return list;
    }

    /// <summary>
    /// Whether <paramref name="entries"/> differs from the loaded shard <paramref name="before"/> (null: none loaded): a page code added
    /// or removed, or an entry with another <see cref="HandbookEntry"/> instance, fingerprint, inactive or hidden flag, or a last seen time moved
    /// by at least <see cref="LastSeenRefresh"/>. Pending rebuilds do not count (their old entries are gone from
    /// <paramref name="entries"/>, which counts).
    /// </summary>
    private static bool Differs(Dictionary<string, HandbookShardEntry>? before, List<HandbookShardEntry> entries)
    {
        if (before is null)
        {
            return entries.Count > 0;
        }
        if (before.Count != entries.Count)
        {
            return true;
        }
        foreach (HandbookShardEntry entry in entries)
        {
            if (!before.TryGetValue(entry.PageCode, out HandbookShardEntry? old)
                || !ReferenceEquals(old.Entry, entry.Entry)
                || old.Fingerprint != entry.Fingerprint
                || old.Inactive != entry.Inactive
                || HandbookShardDiff.IsHidden(old) != HandbookShardDiff.IsHidden(entry)
                || (HandbookShardFormat.ToUtc(entry.LastSeenUtc) - HandbookShardFormat.ToUtc(old.LastSeenUtc)).Duration() >= LastSeenRefresh)
            {
                return true;
            }
        }
        return false;
    }
}
