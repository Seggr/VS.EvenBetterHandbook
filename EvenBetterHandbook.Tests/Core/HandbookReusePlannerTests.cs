using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookReusePlanner.Plan"/>: reuse vs rebuild, owner moves, reactivation / deactivation / pruning, duplicates, merged
/// shards, <see cref="HandbookShardPlan.Changed"/>, <see cref="HandbookShardPlan.Complete"/>, <see cref="HandbookReusePlan.TryGetDecision"/>
/// and the counts, hidden pages included (<see cref="HandbookCurrentPage.Hidden"/>, <see cref="HandbookReusePlan.HiddenCount"/>).
/// </summary>
public sealed class HandbookReusePlannerTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private static HandbookShardEntry E(string code, ulong? fingerprint, bool inactive = false, DateTime? lastSeen = null, string? title = null,
        bool hidden = false)
        => new(new HandbookEntry { Key = code, Title = title ?? code }, fingerprint, inactive, lastSeen ?? Now.AddHours(-1), hidden);

    private static HandbookShard S(string owner, params HandbookShardEntry[] entries) => new(owner, entries);

    private static HandbookCurrentPage P(string code, string owner, ulong? fingerprint, bool? hidden = null) => new(code, owner, fingerprint, hidden);

    private static HandbookReusePlan Plan(HandbookShard[] shards, HandbookCurrentPage[] pages, string[]? present = null, DateTime? now = null,
        TimeSpan? retention = null)
        => HandbookReusePlanner.Plan(shards, present ?? Array.Empty<string>(), pages, now ?? Now, retention);

    private static string[] Codes(IEnumerable<HandbookShardEntry> entries) => entries.Select(e => e.PageCode).ToArray();

    // ---- Reuse / rebuild ----

    [Fact]
    public void EqualFingerprintsReuse()
    {
        HandbookShardEntry cached = E("p", 1);
        HandbookReusePlan plan = Plan(new[] { S("game", cached) }, new[] { P("p", "game", 1) });

        HandbookPageDecision decision = Assert.Single(plan.Pages);
        Assert.Equal(HandbookReuseAction.Reuse, decision.Action);
        Assert.Equal("p", decision.PageCode);
        Assert.Equal("game", decision.Owner);
        Assert.Equal(1UL, decision.Fingerprint);
        Assert.NotNull(decision.Cached);
        Assert.Same(cached.Entry, decision.Cached!.Entry);
        Assert.False(decision.Cached.Inactive);
        Assert.Equal(Now, decision.Cached.LastSeenUtc);
        Assert.Equal(1UL, decision.Cached.Fingerprint);

        HandbookShardPlan shard = plan.Shards["game"];
        Assert.Equal(new[] { "p" }, Codes(shard.Entries));
        Assert.Same(decision.Cached, shard.Entries[0]);
        Assert.Empty(shard.PendingPageCodes);
        Assert.False(shard.Changed);
        Assert.True(shard.Loaded);
        Assert.True(shard.OwnerPresent);
        Assert.Equal(1, plan.ReuseCount);
        Assert.Equal(0, plan.RebuildCount);
    }

    [Fact]
    public void DifferentFingerprintsRebuild()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1)) }, new[] { P("p", "game", 2) });

        HandbookPageDecision decision = Assert.Single(plan.Pages);
        Assert.Equal(HandbookReuseAction.Rebuild, decision.Action);
        Assert.Null(decision.Cached);
        Assert.Equal(2UL, decision.Fingerprint);
        HandbookShardPlan shard = plan.Shards["game"];
        Assert.Empty(shard.Entries);
        Assert.Equal(new[] { "p" }, shard.PendingPageCodes);
        Assert.True(shard.Changed);
        Assert.False(shard.IsEmpty);
        Assert.Equal(0, plan.ReuseCount);
        Assert.Equal(1, plan.RebuildCount);
    }

    [Fact]
    public void NoPageFingerprintRebuilds()
    {
        Assert.Equal(HandbookReuseAction.Rebuild, Plan(new[] { S("game", E("p", 1)) }, new[] { P("p", "game", null) }).Pages[0].Action);
        Assert.Equal(HandbookReuseAction.Rebuild, Plan(new[] { S("game", E("p", null)) }, new[] { P("p", "game", null) }).Pages[0].Action);
    }

    [Fact]
    public void NoCachedFingerprintRebuilds()
        => Assert.Equal(HandbookReuseAction.Rebuild, Plan(new[] { S("game", E("p", null)) }, new[] { P("p", "game", 1) }).Pages[0].Action);

    [Fact]
    public void NoCachedEntryRebuildsInANewShard()
    {
        HandbookReusePlan plan = Plan(Array.Empty<HandbookShard>(), new[] { P("p", "mod", 1) });
        Assert.Equal(HandbookReuseAction.Rebuild, plan.Pages[0].Action);
        HandbookShardPlan shard = plan.Shards["mod"];
        Assert.False(shard.Loaded);
        Assert.True(shard.OwnerPresent);
        Assert.Empty(shard.Entries);
        Assert.Equal(new[] { "p" }, shard.PendingPageCodes);
        Assert.False(shard.Changed); // never loaded: changed only when it has entries; the pending page alone makes it written
    }

    // ---- Owner moves and copies ----

    [Fact]
    public void ReuseMovesTheEntryToThePageOwner()
    {
        HandbookShardEntry cached = E("p", 1);
        HandbookReusePlan plan = Plan(new[] { S("old", cached, E("q", 5)) }, new[] { P("p", "new", 1), P("q", "old", 5) });

        Assert.Equal(HandbookReuseAction.Reuse, plan.Pages[0].Action);
        HandbookShardPlan moved = plan.Shards["new"];
        Assert.Equal(new[] { "p" }, Codes(moved.Entries));
        Assert.Same(cached.Entry, moved.Entries[0].Entry);
        Assert.False(moved.Loaded);
        Assert.True(moved.Changed);
        HandbookShardPlan old = plan.Shards["old"];
        Assert.Equal(new[] { "q" }, Codes(old.Entries));
        Assert.True(old.Changed);
    }

    [Fact]
    public void ReuseDropsCopiesInOtherShards()
    {
        HandbookShardEntry own = E("p", 1, title: "own");
        HandbookReusePlan plan = Plan(new[] { S("a", E("p", 1, title: "a")), S("b", own), S("c", E("p", 1, title: "c")) },
            new[] { P("p", "b", 1) });

        Assert.Same(own.Entry, plan.Pages[0].Cached!.Entry);
        Assert.Equal(new[] { "p" }, Codes(plan.Shards["b"].Entries));
        Assert.Empty(plan.Shards["a"].Entries);
        Assert.Empty(plan.Shards["c"].Entries);
        Assert.True(plan.Shards["a"].Changed);
        Assert.True(plan.Shards["c"].Changed);
        Assert.False(plan.Shards["b"].Changed);
        Assert.True(plan.Shards["a"].IsEmpty);
        Assert.Equal(0, plan.DeactivatedCount);
    }

    [Fact]
    public void RebuildDropsEveryCachedCopy()
    {
        HandbookReusePlan plan = Plan(new[] { S("a", E("p", 1)), S("b", E("p", 1)) }, new[] { P("p", "b", 2) });
        Assert.Empty(plan.Shards["a"].Entries);
        Assert.Empty(plan.Shards["b"].Entries);
        Assert.Equal(new[] { "p" }, plan.Shards["b"].PendingPageCodes);
        Assert.Empty(plan.Shards["a"].PendingPageCodes);
        Assert.True(plan.Shards["a"].Changed);
        Assert.True(plan.Shards["b"].Changed);
    }

    [Fact]
    public void WithoutAnOwnEntryTheFirstHolderInOrdinalOrderIsUsed()
    {
        HandbookShardEntry m = E("p", 1, title: "m");
        HandbookReusePlan plan = Plan(new[] { S("z", E("p", 1, title: "z")), S("m", m), S("Z", E("p", 9, title: "Z")) },
            new[] { P("p", "new", 9) });
        // Ordinal order: "Z" < "m" < "z": the "Z" entry (fingerprint 9) is the candidate.
        Assert.Equal(HandbookReuseAction.Reuse, plan.Pages[0].Action);
        Assert.Equal("Z", plan.Pages[0].Cached!.Entry.Title);

        HandbookReusePlan plan2 = Plan(new[] { S("z", E("p", 1, title: "z")), S("m", m) }, new[] { P("p", "new", 1) });
        Assert.Same(m.Entry, plan2.Pages[0].Cached!.Entry);
    }

    // ---- Reactivation, deactivation, pruning ----

    [Fact]
    public void ReusingAnInactiveEntryReactivatesIt()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1, inactive: true, lastSeen: Now.AddDays(-10))) }, new[] { P("p", "game", 1) });
        Assert.Equal(1, plan.ReactivatedCount);
        Assert.False(plan.Pages[0].Cached!.Inactive);
        Assert.Equal(Now, plan.Pages[0].Cached!.LastSeenUtc);
        Assert.True(plan.Shards["game"].Changed);
    }

    [Fact]
    public void RebuildingAnInactiveEntryCountsAsReactivated()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1, inactive: true)) }, new[] { P("p", "game", 2) });
        Assert.Equal(1, plan.ReactivatedCount);
        Assert.Equal(HandbookReuseAction.Rebuild, plan.Pages[0].Action);
    }

    [Fact]
    public void ActiveEntriesOfAbsentPagesAreDeactivated()
    {
        HandbookShardEntry gone = E("gone", 1, lastSeen: Now.AddDays(-3));
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1), gone) }, new[] { P("p", "game", 1) }, new[] { "game" });

        HandbookShardEntry kept = plan.Shards["game"].Entries.Single(e => e.PageCode == "gone");
        Assert.True(kept.Inactive);
        Assert.Equal(Now, kept.LastSeenUtc);
        Assert.Same(gone.Entry, kept.Entry);
        Assert.Equal(1UL, kept.Fingerprint);
        Assert.Equal(1, plan.DeactivatedCount);
        Assert.True(plan.Shards["game"].Changed);
        Assert.False(plan.TryGetDecision("gone", out _));
    }

    [Fact]
    public void AnAbsentOwnersShardEndsAllInactive()
    {
        HandbookReusePlan plan = Plan(new[] { S("gone", E("a", 1), E("b", 2), E("c", 3, inactive: true)) }, new[] { P("p", "game", 1) },
            new[] { "game" });
        HandbookShardPlan shard = plan.Shards["gone"];
        Assert.False(shard.OwnerPresent);
        Assert.True(shard.Loaded);
        Assert.Equal(new[] { "a", "b", "c" }, Codes(shard.Entries));
        Assert.All(shard.Entries, e => Assert.True(e.Inactive));
        Assert.Equal(2, plan.DeactivatedCount);
        Assert.True(shard.Changed);
    }

    [Fact]
    public void OwnerPresentComesFromPresentOwnersOrCurrentPages()
    {
        HandbookReusePlan plan = Plan(new[] { S("listed"), S("paged"), S("absent") }, new[] { P("p", "paged", 1) }, new[] { "listed", null! });
        Assert.True(plan.Shards["listed"].OwnerPresent);
        Assert.True(plan.Shards["paged"].OwnerPresent);
        Assert.False(plan.Shards["absent"].OwnerPresent);
    }

    [Fact]
    public void OldInactiveEntriesArePruned()
    {
        HandbookShardEntry atRetention = E("edge", 1, inactive: true, lastSeen: Now - HandbookReusePlanner.DefaultRetention);
        HandbookShardEntry older = E("old", 1, inactive: true, lastSeen: Now - HandbookReusePlanner.DefaultRetention - TimeSpan.FromTicks(1));
        HandbookShardEntry recent = E("recent", 1, inactive: true, lastSeen: Now.AddDays(-1));
        HandbookReusePlan plan = Plan(new[] { S("game", atRetention, older, recent) }, Array.Empty<HandbookCurrentPage>());

        Assert.Equal(new[] { "edge", "recent" }, Codes(plan.Shards["game"].Entries));
        Assert.Same(atRetention, plan.Shards["game"].Entries[0]);
        Assert.Equal(1, plan.PrunedCount);
        Assert.Equal(0, plan.DeactivatedCount);
        Assert.True(plan.Shards["game"].Changed);
    }

    [Fact]
    public void DefaultRetentionIsThirtyDays() => Assert.Equal(TimeSpan.FromDays(30), HandbookReusePlanner.DefaultRetention);

    [Fact]
    public void CustomRetentionIsUsed()
    {
        HandbookShardEntry edge = E("edge", 1, inactive: true, lastSeen: Now.AddHours(-1));
        HandbookShardEntry past = E("past", 1, inactive: true, lastSeen: Now.AddHours(-1).AddTicks(-1));
        HandbookReusePlan plan = Plan(new[] { S("game", edge, past) }, Array.Empty<HandbookCurrentPage>(), retention: TimeSpan.FromHours(1));
        Assert.Equal(new[] { "edge" }, Codes(plan.Shards["game"].Entries));
        Assert.Equal(1, plan.PrunedCount);
    }

    [Fact]
    public void NegativeRetentionCountsAsZero()
    {
        HandbookShardEntry now = E("now", 1, inactive: true, lastSeen: Now);
        HandbookShardEntry before = E("before", 1, inactive: true, lastSeen: Now.AddTicks(-1));
        HandbookReusePlan plan = Plan(new[] { S("game", now, before) }, Array.Empty<HandbookCurrentPage>(), retention: TimeSpan.FromDays(-5));
        Assert.Equal(new[] { "now" }, Codes(plan.Shards["game"].Entries));
        Assert.Equal(1, plan.PrunedCount);
    }

    [Fact]
    public void FreshlyDeactivatedEntriesAreNeverPruned()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1, lastSeen: Now.AddDays(-400))) }, Array.Empty<HandbookCurrentPage>());
        Assert.Equal(new[] { "p" }, Codes(plan.Shards["game"].Entries));
        Assert.Equal(1, plan.DeactivatedCount);
        Assert.Equal(0, plan.PrunedCount);
    }

    [Fact]
    public void KeptInactiveEntriesAloneDoNotChangeTheShard()
    {
        HandbookShardEntry inactive = E("p", 1, inactive: true, lastSeen: Now.AddDays(-2));
        HandbookReusePlan plan = Plan(new[] { S("gone", inactive) }, Array.Empty<HandbookCurrentPage>());
        Assert.Same(inactive, plan.Shards["gone"].Entries[0]);
        Assert.False(plan.Shards["gone"].Changed);
    }

    // ---- Duplicates and merges ----

    [Fact]
    public void DuplicatePageCodesInTheInputLastWins()
    {
        HandbookReusePlan plan = Plan(new[] { S("b", E("p", 2)) }, new[] { P("p", "a", 1), P("q", "a", 3), P("p", "b", 2) });
        Assert.Equal(new[] { "q", "p" }, plan.Pages.Select(d => d.PageCode).ToArray());
        HandbookPageDecision p = plan.Pages[1];
        Assert.Equal("b", p.Owner);
        Assert.Equal(2UL, p.Fingerprint);
        Assert.Equal(HandbookReuseAction.Reuse, p.Action);
        Assert.Equal(new[] { "q" }, plan.Shards["a"].PendingPageCodes);
        Assert.Equal(1, plan.ReuseCount);
        Assert.Equal(1, plan.RebuildCount);
    }

    [Fact]
    public void PagesAreOrderedByLastOccurrence()
    {
        HandbookReusePlan plan = Plan(Array.Empty<HandbookShard>(),
            new[] { P("a", "m", 1), P("b", "m", 1), P("c", "m", 1), P("a", "m", 1), P("b", "m", 1) });
        Assert.Equal(new[] { "c", "a", "b" }, plan.Pages.Select(d => d.PageCode).ToArray());
        Assert.Equal(new[] { "c", "a", "b" }, plan.Shards["m"].PendingPageCodes);
    }

    [Fact]
    public void NullAndEmptyPageCodesAreSkipped()
    {
        HandbookReusePlan plan = Plan(Array.Empty<HandbookShard>(), new[] { P(null!, "m", 1), P("", "m", 1), P("a", "m", 1) });
        Assert.Equal(new[] { "a" }, plan.Pages.Select(d => d.PageCode).ToArray());
    }

    [Fact]
    public void NullPageOwnerCountsAsEmpty()
    {
        HandbookReusePlan plan = Plan(new[] { S("", E("a", 1)) }, new[] { P("a", null!, 1) });
        Assert.Equal("", plan.Pages[0].Owner);
        Assert.Equal(HandbookReuseAction.Reuse, plan.Pages[0].Action);
        Assert.True(plan.Shards.ContainsKey(""));
    }

    [Fact]
    public void DuplicateCodesWithinAShardKeepTheLast()
    {
        HandbookShardEntry first = E("p", 1, title: "first");
        HandbookShardEntry last = E("p", 2, title: "last");
        HandbookReusePlan plan = Plan(new[] { S("game", first, E("q", 3), last) }, new[] { P("p", "game", 2) });
        Assert.Equal(HandbookReuseAction.Reuse, plan.Pages[0].Action);
        Assert.Same(last.Entry, plan.Pages[0].Cached!.Entry);

        HandbookReusePlan idle = Plan(new[] { S("game", first, E("q", 3), last) }, Array.Empty<HandbookCurrentPage>());
        Assert.Equal(new[] { "q", "p" }, Codes(idle.Shards["game"].Entries));
        Assert.Same(last.Entry, idle.Shards["game"].Entries[1].Entry);
        Assert.Equal(2, idle.DeactivatedCount);
    }

    [Fact]
    public void ShardsOfOneOwnerAreMerged()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1)), S("game", E("q", 2), E("p", 5, title: "second")) },
            new[] { P("p", "game", 5), P("q", "game", 2) });
        Assert.Single(plan.Shards);
        Assert.Equal(2, plan.ReuseCount);
        Assert.Equal("second", plan.Pages[0].Cached!.Entry.Title);
        Assert.Equal(new[] { "p", "q" }, Codes(plan.Shards["game"].Entries));
    }

    [Fact]
    public void NullShardsAndEntriesAreSkipped()
    {
        HandbookReusePlan plan = Plan(new[] { null!, S("game", null!, E("p", 1)), new HandbookShard("x", null!) }, new[] { P("p", "game", 1) });
        Assert.Equal(HandbookReuseAction.Reuse, plan.Pages[0].Action);
        Assert.False(plan.Shards.ContainsKey("x"));
    }

    // ---- Changed ----

    [Theory]
    [InlineData(0, false)]
    [InlineData(23, false)]
    [InlineData(24, true)]
    [InlineData(25, true)]
    [InlineData(-25, true)]
    public void ReuseChangesTheShardOnlyWhenLastSeenMovesADay(int hoursAgo, bool changed)
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1, lastSeen: Now.AddHours(-hoursAgo)), E("q", 2, lastSeen: Now)) },
            new[] { P("p", "game", 1), P("q", "game", 2) });
        Assert.Equal(changed, plan.Shards["game"].Changed);
        Assert.Equal(TimeSpan.FromDays(1), HandbookReusePlanner.LastSeenRefresh);
    }

    [Fact]
    public void AnUnchangedSetupChangesNothing()
    {
        HandbookShard[] shards =
        {
            S("game", E("a", 1), E("b", 2), E("old", 3, inactive: true, lastSeen: Now.AddDays(-5))),
            S("mod", E("c", 4)),
        };
        HandbookReusePlan plan = Plan(shards, new[] { P("a", "game", 1), P("b", "game", 2), P("c", "mod", 4) }, new[] { "game", "mod" });
        Assert.All(plan.Shards.Values, s => Assert.False(s.Changed, s.Owner));
        Assert.All(plan.Shards.Values, s => Assert.Empty(s.PendingPageCodes));
        Assert.Equal(3, plan.ReuseCount);
        Assert.Equal(0, plan.ReactivatedCount + plan.DeactivatedCount + plan.PrunedCount);
    }

    [Fact]
    public void LocalNowIsConvertedToUtc()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1)) }, new[] { P("p", "game", 1) }, now: Now.ToLocalTime());
        Assert.Equal(Now, plan.Pages[0].Cached!.LastSeenUtc);
        Assert.Equal(DateTimeKind.Utc, plan.Pages[0].Cached!.LastSeenUtc.Kind);
    }

    [Fact]
    public void UnspecifiedNowIsTakenAsUtc()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1)) }, new[] { P("p", "game", 1) },
            now: DateTime.SpecifyKind(Now, DateTimeKind.Unspecified));
        Assert.Equal(Now, plan.Pages[0].Cached!.LastSeenUtc);
        Assert.Equal(DateTimeKind.Utc, plan.Pages[0].Cached!.LastSeenUtc.Kind);
    }

    // ---- Hidden pages ----

    [Fact]
    public void CurrentPageHiddenIsUnknownByDefault() => Assert.Null(new HandbookCurrentPage("p", "game", 1).Hidden);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnknownHiddenKeepsTheCachedFlagOnReuse(bool cachedHidden)
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1, hidden: cachedHidden)) }, new[] { P("p", "game", 1) });
        HandbookPageDecision decision = Assert.Single(plan.Pages);
        Assert.Equal(HandbookReuseAction.Reuse, decision.Action);
        Assert.Equal(cachedHidden, decision.Cached!.Hidden);
        Assert.False(decision.Cached.Inactive);
        Assert.False(plan.Shards["game"].Changed);
        Assert.Equal(0, plan.HiddenCount);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void KnownHiddenOverridesTheCachedFlagOnReuse(bool cachedHidden, bool pageHidden, bool changed)
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1, hidden: cachedHidden)) }, new[] { P("p", "game", 1, pageHidden) });
        HandbookPageDecision decision = Assert.Single(plan.Pages);
        Assert.Equal(HandbookReuseAction.Reuse, decision.Action);
        Assert.Equal(pageHidden, decision.Cached!.Hidden);
        Assert.Same(decision.Cached, plan.Shards["game"].Entries[0]);
        Assert.Equal(changed, plan.Shards["game"].Changed);
    }

    [Fact]
    public void ReactivatedEntryWithUnknownHiddenIsNotHidden()
    {
        // An inactive entry never carries the hidden flag (the format drops it); a stale one in memory is not revived.
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1, inactive: true, hidden: true)) }, new[] { P("p", "game", 1) });
        HandbookShardEntry reused = plan.Pages[0].Cached!;
        Assert.False(reused.Inactive);
        Assert.False(reused.Hidden);
        Assert.Equal(1, plan.ReactivatedCount);
    }

    [Fact]
    public void ReactivatedEntryTakesAKnownHiddenFlag()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1, inactive: true)) }, new[] { P("p", "game", 1, true) });
        HandbookShardEntry reused = plan.Pages[0].Cached!;
        Assert.False(reused.Inactive);
        Assert.True(reused.Hidden);
        Assert.True(plan.Shards["game"].Changed);
    }

    [Fact]
    public void HiddenCurrentPagesAreNeverDeactivated()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("same", 1), E("changed", 1)) },
            new[] { P("same", "game", 1, true), P("changed", "game", 2, true) });
        Assert.Equal(0, plan.DeactivatedCount);
        HandbookShardPlan shard = plan.Shards["game"];
        HandbookShardEntry same = Assert.Single(shard.Entries);
        Assert.Equal("same", same.PageCode);
        Assert.False(same.Inactive);
        Assert.True(same.Hidden);
        Assert.Equal(new[] { "changed" }, shard.PendingPageCodes);
        Assert.Equal(HandbookReuseAction.Rebuild, plan.Pages[1].Action);
        Assert.Equal(2, plan.HiddenCount);
    }

    [Fact]
    public void DeactivationClearsHidden()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("gone", 1, hidden: true), E("p", 2)) }, new[] { P("p", "game", 2) });
        Assert.Equal(1, plan.DeactivatedCount);
        HandbookShardEntry gone = plan.Shards["game"].Entries.Single(e => e.PageCode == "gone");
        Assert.True(gone.Inactive);
        Assert.False(gone.Hidden);
        Assert.Equal(Now, gone.LastSeenUtc);
        Assert.True(plan.Shards["game"].Changed);
    }

    [Fact]
    public void HiddenCountCountsKnownHiddenPagesOnce()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("a", 1, hidden: true)) },
            new[]
            {
                P("a", "game", 1), // unknown: not counted, though the cached entry is hidden
                P("b", "game", 1, true),
                P("c", "game", null, true), // rebuilt hidden pages count too
                P("d", "game", 1, false),
                P("e", "game", 1, true),
                P("e", "game", 1, true), // duplicate: the last wins, counted once
                P("f", "game", 1, true),
                P("f", "game", 1, false), // the last one is not hidden
            });
        Assert.Equal(3, plan.HiddenCount);
    }

    [Fact]
    public void HiddenFlagChangeAloneChangesTheShard()
    {
        HandbookShard[] shards = { S("game", E("a", 1), E("b", 2, hidden: true)) };
        Assert.False(Plan(shards, new[] { P("a", "game", 1, false), P("b", "game", 2, true) }).Shards["game"].Changed);
        Assert.True(Plan(shards, new[] { P("a", "game", 1, true), P("b", "game", 2, true) }).Shards["game"].Changed);
        Assert.True(Plan(shards, new[] { P("a", "game", 1, false), P("b", "game", 2, false) }).Shards["game"].Changed);
    }

    [Fact]
    public void KeptInactiveEntriesWithAStaleHiddenFlagDoNotChangeTheShard()
    {
        // Hidden on an inactive entry is not kept by the format (HandbookShardDiff.IsHidden), so it is no change.
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1), E("old", 2, inactive: true, lastSeen: Now.AddDays(-2), hidden: true)) },
            new[] { P("p", "game", 1) });
        Assert.False(plan.Shards["game"].Changed);
        Assert.Equal(0, plan.DeactivatedCount);
    }

    // ---- Shards, Complete, TryGetDecision, counts ----

    [Fact]
    public void ShardsCoverEveryLoadedOwnerAndEveryPageOwner()
    {
        HandbookReusePlan plan = Plan(new[] { S("a", E("x", 1)), S("b") }, new[] { P("p", "c", 1), P("x", "d", 1) });
        Assert.Equal(new[] { "a", "b", "c", "d" }, plan.Shards.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.True(plan.Shards["b"].Loaded);
        Assert.True(plan.Shards["b"].IsEmpty);
        Assert.False(plan.Shards["b"].Changed);
        Assert.Equal("c", plan.Shards["c"].Owner);
    }

    [Fact]
    public void CompleteReplacesAndAppendsRebuiltEntries()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("r", 1), E("k", 2, inactive: true, lastSeen: Now.AddDays(-1)), E("p", 3)) },
            new[] { P("r", "game", 1), P("p", "game", 4) });
        HandbookShardPlan shard = plan.Shards["game"];
        Assert.Equal(new[] { "r", "k" }, Codes(shard.Entries));
        Assert.Equal(new[] { "p" }, shard.PendingPageCodes);

        HandbookShardEntry p1 = E("p", 4, title: "p1");
        HandbookShardEntry p2 = E("p", 4, title: "p2");
        HandbookShardEntry r = E("r", 9, title: "r-rebuilt");
        List<HandbookShardEntry> complete = shard.Complete(new[] { p1, null!, E("", 1), r, p2 });
        Assert.Equal(new[] { "k", "p", "r" }, Codes(complete));
        Assert.Same(p2, complete[1]);
        Assert.Same(r, complete[2]);
    }

    [Fact]
    public void CompleteLeavesOutMissingPendingPages()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("r", 1)) }, new[] { P("r", "game", 1), P("p", "game", 4) });
        List<HandbookShardEntry> complete = plan.Shards["game"].Complete(Array.Empty<HandbookShardEntry>());
        Assert.Equal(new[] { "r" }, Codes(complete));
    }

    [Fact]
    public void CompleteRejectsNull()
    {
        HandbookReusePlan plan = Plan(Array.Empty<HandbookShard>(), new[] { P("p", "game", 1) });
        Assert.Throws<ArgumentNullException>(() => plan.Shards["game"].Complete(null!));
    }

    [Fact]
    public void TryGetDecisionFindsCurrentPagesOnly()
    {
        HandbookReusePlan plan = Plan(new[] { S("game", E("p", 1), E("old", 1)) }, new[] { P("p", "game", 1), P("q", "game", 2) });
        Assert.True(plan.TryGetDecision("p", out HandbookPageDecision p));
        Assert.Equal(HandbookReuseAction.Reuse, p.Action);
        Assert.True(plan.TryGetDecision("q", out HandbookPageDecision q));
        Assert.Equal(HandbookReuseAction.Rebuild, q.Action);
        Assert.False(plan.TryGetDecision("old", out HandbookPageDecision none));
        Assert.Equal(default, none);
        Assert.False(plan.TryGetDecision("P", out _));
        Assert.False(plan.TryGetDecision(null!, out _));
    }

    [Fact]
    public void CountsAddUp()
    {
        HandbookShard[] shards =
        {
            S("game", E("reuse", 1), E("rebuild", 1), E("react", 1, inactive: true), E("deact", 1),
                E("prune", 1, inactive: true, lastSeen: Now.AddDays(-31)), E("keep", 1, inactive: true, lastSeen: Now.AddDays(-2))),
        };
        HandbookReusePlan plan = Plan(shards, new[] { P("reuse", "game", 1), P("rebuild", "game", 2), P("react", "game", 1), P("new", "game", 1) });
        Assert.Equal(2, plan.ReuseCount);
        Assert.Equal(2, plan.RebuildCount);
        Assert.Equal(1, plan.ReactivatedCount);
        Assert.Equal(1, plan.DeactivatedCount);
        Assert.Equal(1, plan.PrunedCount);
        Assert.Equal(4, plan.Pages.Count);
        HandbookShardPlan shard = plan.Shards["game"];
        Assert.Equal(new[] { "reuse", "react", "deact", "keep" }, Codes(shard.Entries));
        Assert.Equal(new[] { "rebuild", "new" }, shard.PendingPageCodes);
        Assert.True(shard.Changed);
    }

    [Fact]
    public void PlanRejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookReusePlanner.Plan(null!, Array.Empty<string>(), Array.Empty<HandbookCurrentPage>(), Now));
        Assert.Throws<ArgumentNullException>(() => HandbookReusePlanner.Plan(Array.Empty<HandbookShard>(), null!, Array.Empty<HandbookCurrentPage>(), Now));
        Assert.Throws<ArgumentNullException>(() => HandbookReusePlanner.Plan(Array.Empty<HandbookShard>(), Array.Empty<string>(), null!, Now));
    }

    [Fact]
    public void NothingInNothingOut()
    {
        HandbookReusePlan plan = Plan(Array.Empty<HandbookShard>(), Array.Empty<HandbookCurrentPage>());
        Assert.Empty(plan.Pages);
        Assert.Empty(plan.Shards);
        Assert.Equal(0, plan.ReuseCount + plan.RebuildCount + plan.ReactivatedCount + plan.DeactivatedCount + plan.PrunedCount
            + plan.HiddenCount);
    }
}
