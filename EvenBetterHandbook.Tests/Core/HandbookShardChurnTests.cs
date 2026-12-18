using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookShardChurn"/>: <see cref="HandbookShardChurn.Compute"/> (deactivated codes only from active entries, under the
/// shard owner; new codes only when no loaded entry holds them, inactive ones included; once each; owners in ordinal order, empty ones
/// left out; the last page of a code decides its owner), <see cref="HandbookShardChurn.Summarize"/> (cap and "(+n more)") and
/// <see cref="HandbookShardChurn.CountRebuilds"/> (fingerprint miss / new / without fingerprint; reuse ignored).
/// </summary>
public sealed class HandbookShardChurnTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private static HandbookShardEntry E(string code, ulong? fingerprint = 1UL, bool inactive = false, bool hidden = false)
        => new(new HandbookEntry { Key = code, Title = code }, fingerprint, inactive, Now.AddHours(-1), hidden);

    private static HandbookShard S(string owner, params HandbookShardEntry[] entries) => new(owner, entries);

    private static HandbookCurrentPage P(string code, string owner, ulong? fingerprint = 1UL, bool? hidden = null)
        => new(code, owner, fingerprint, hidden);

    private static IReadOnlyList<HandbookOwnerChurn> Compute(HandbookShard[] loaded, params HandbookCurrentPage[] pages)
        => HandbookShardChurn.Compute(loaded, pages);

    private static HandbookOwnerChurn Owner(IReadOnlyList<HandbookOwnerChurn> churn, string owner)
        => Assert.Single(churn, c => c.Owner == owner);

    // ---- Compute ----

    [Fact]
    public void ActiveEntriesOfAbsentCodesAreDeactivated()
    {
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(new[] { S("game", E("keep"), E("gone1"), E("gone2")) }, P("keep", "game"));
        HandbookOwnerChurn game = Assert.Single(churn);
        Assert.Equal("game", game.Owner);
        Assert.Equal(new[] { "gone1", "gone2" }, game.Deactivated);
        Assert.Empty(game.Added);
    }

    [Fact]
    public void InactiveEntriesAreNeverDeactivatedAgain()
        => Assert.Empty(Compute(new[] { S("game", E("p"), E("old", inactive: true)) }, P("p", "game")));

    [Fact]
    public void HiddenCurrentPagesAreNotDeactivated()
        => Assert.Empty(Compute(new[] { S("game", E("p", hidden: true)) }, P("p", "game", hidden: true)));

    [Fact]
    public void DeactivatedCodesStayUnderTheShardOwner()
    {
        // The page moved owner (current under "b"): not deactivated anywhere. The absent code is listed under the shard holding it.
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(new[] { S("a", E("moved"), E("gone")) }, P("moved", "b"));
        HandbookOwnerChurn a = Assert.Single(churn);
        Assert.Equal("a", a.Owner);
        Assert.Equal(new[] { "gone" }, a.Deactivated);
        Assert.Empty(a.Added);
    }

    [Fact]
    public void DeactivatedCodeHeldByTwoOwnersIsListedUnderEach()
    {
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(new[] { S("a", E("gone")), S("b", E("gone")) });
        Assert.Equal(new[] { "a", "b" }, churn.Select(c => c.Owner));
        Assert.Equal(new[] { "gone" }, Owner(churn, "a").Deactivated);
        Assert.Equal(new[] { "gone" }, Owner(churn, "b").Deactivated);
    }

    [Fact]
    public void DeactivatedCodesAreListedOncePerOwner()
    {
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(new[] { S("a", E("x"), E("y"), E("x")), S("a", E("x"), E("y")) });
        Assert.Equal(new[] { "x", "y" }, Assert.Single(churn).Deactivated);
    }

    [Fact]
    public void CodesNoLoadedEntryHoldsAreNew()
    {
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(new[] { S("game", E("known")) },
            P("known", "game"), P("fresh1", "game"), P("fresh2", "mod"));
        Assert.Equal(new[] { "game", "mod" }, churn.Select(c => c.Owner));
        Assert.Equal(new[] { "fresh1" }, Owner(churn, "game").Added);
        Assert.Empty(Owner(churn, "game").Deactivated);
        Assert.Equal(new[] { "fresh2" }, Owner(churn, "mod").Added);
    }

    [Fact]
    public void InactiveEntriesMakeACodeKnown()
        => Assert.Empty(Compute(new[] { S("game", E("back", inactive: true)) }, P("back", "game")));

    [Fact]
    public void EntriesOfAnotherOwnerMakeACodeKnown()
        => Assert.Empty(Compute(new[] { S("a", E("p", inactive: true)) }, P("p", "b")));

    [Fact]
    public void NewCodesAreListedOnceInPageOrder()
    {
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(Array.Empty<HandbookShard>(),
            P("c", "game"), P("a", "game"), P("c", "game"), P("b", "game"));
        Assert.Equal(new[] { "c", "a", "b" }, Assert.Single(churn).Added);
    }

    [Fact]
    public void DuplicatePageCodeIsNewUnderTheLastPagesOwner()
    {
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(Array.Empty<HandbookShard>(), P("x", "a"), P("x", "b"));
        HandbookOwnerChurn b = Assert.Single(churn);
        Assert.Equal("b", b.Owner);
        Assert.Equal(new[] { "x" }, b.Added);
    }

    [Fact]
    public void OwnersAreInOrdinalOrder()
    {
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(new[] { S("b", E("gb")), S("_", E("g_")) },
            P("1", "a"), P("2", "B"), P("3", "é"), P("4", "A"));
        Assert.Equal(new[] { "A", "B", "_", "a", "b", "é" }, churn.Select(c => c.Owner));
    }

    [Fact]
    public void OwnersWithNothingToReportAreLeftOut()
    {
        IReadOnlyList<HandbookOwnerChurn> churn = Compute(new[] { S("quiet", E("p"), E("old", inactive: true)), S("empty"), S("loud", E("gone")) },
            P("p", "quiet"));
        HandbookOwnerChurn loud = Assert.Single(churn);
        Assert.Equal("loud", loud.Owner);
    }

    [Fact]
    public void NullsAndEmptyCodesAreSkipped()
    {
        var shards = new HandbookShard[]
        {
            null!,
            new("a", null!),
            S("b", null!, E(""), E("gone")),
            new(null!, new[] { E("nullowner") }),
        };
        IReadOnlyList<HandbookOwnerChurn> churn = HandbookShardChurn.Compute(shards,
            new[] { P(null!, "a"), P("", "a"), P("fresh", null!) });
        Assert.Equal(new[] { "", "b" }, churn.Select(c => c.Owner));
        Assert.Equal(new[] { "nullowner" }, Owner(churn, "").Deactivated);
        Assert.Equal(new[] { "fresh" }, Owner(churn, "").Added);
        Assert.Equal(new[] { "gone" }, Owner(churn, "b").Deactivated);
    }

    [Fact]
    public void NothingInNothingOut() => Assert.Empty(Compute(Array.Empty<HandbookShard>()));

    [Fact]
    public void ComputeRejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookShardChurn.Compute(null!, Array.Empty<HandbookCurrentPage>()));
        Assert.Throws<ArgumentNullException>(() => HandbookShardChurn.Compute(Array.Empty<HandbookShard>(), null!));
    }

    // ---- Summarize ----

    [Theory]
    [InlineData(5)]
    [InlineData(0)]
    [InlineData(-1)]
    public void SummarizeOfNoCodesIsEmpty(int cap) => Assert.Equal("", HandbookShardChurn.Summarize(Array.Empty<string>(), cap));

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(int.MaxValue)]
    public void SummarizeUnderOrAtTheCapListsEveryCode(int cap)
        => Assert.Equal("a, b", HandbookShardChurn.Summarize(new[] { "a", "b" }, cap));

    [Fact]
    public void SummarizeOfOneCode() => Assert.Equal("a", HandbookShardChurn.Summarize(new[] { "a" }, 1));

    [Theory]
    [InlineData(1, "a (+3 more)")]
    [InlineData(2, "a, b (+2 more)")]
    [InlineData(3, "a, b, c (+1 more)")]
    public void SummarizeOverTheCapCountsTheRest(int cap, string expected)
        => Assert.Equal(expected, HandbookShardChurn.Summarize(new[] { "a", "b", "c", "d" }, cap));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void SummarizeWithoutACapOnlyCounts(int cap)
        => Assert.Equal("(+3 more)", HandbookShardChurn.Summarize(new[] { "a", "b", "c" }, cap));

    [Fact]
    public void SummarizeRejectsNull() => Assert.Throws<ArgumentNullException>(() => HandbookShardChurn.Summarize(null!, 3));

    // ---- CountRebuilds ----

    [Fact]
    public void CountRebuildsSplitsTheRebuiltPages()
    {
        HandbookShard[] loaded =
        {
            S("game", E("reuse", 1), E("miss", 1), E("nofp-cached", null), E("old", 1, inactive: true), E("bare-without", 1)),
            S("other", E("moved", 1, inactive: true)),
        };
        HandbookReusePlan plan = HandbookReusePlanner.Plan(loaded, Array.Empty<string>(), new[]
        {
            P("reuse", "game", 1), // reused: ignored
            P("miss", "game", 2), // different fingerprint
            P("nofp-cached", "game", 3), // cached entry without fingerprint
            P("old", "game", 2), // inactive cached entry, different fingerprint
            P("moved", "game", 9), // cached under another owner
            P("new1", "game", 1),
            P("new2", "mod", 5),
            P("bare-without", "game", null), // cached, but no fingerprint now
            P("bare-new", "game", null),
        }, Now);

        HandbookRebuildCounts counts = HandbookShardChurn.CountRebuilds(plan, loaded);
        Assert.Equal(4, counts.FingerprintMiss);
        Assert.Equal(2, counts.New);
        Assert.Equal(2, counts.WithoutFingerprint);
        Assert.Equal(6, counts.ItemPages);
        Assert.Equal(plan.RebuildCount, counts.FingerprintMiss + counts.New + counts.WithoutFingerprint);
    }

    [Fact]
    public void CountRebuildsIgnoresReuse()
    {
        HandbookShard[] loaded = { S("game", E("a", 1), E("b", 2)) };
        HandbookReusePlan plan = HandbookReusePlanner.Plan(loaded, Array.Empty<string>(), new[] { P("a", "game", 1), P("b", "game", 2) }, Now);
        Assert.Equal(default, HandbookShardChurn.CountRebuilds(plan, loaded));
    }

    [Fact]
    public void CountRebuildsSkipsNullShardsAndEntries()
    {
        HandbookShard[] loaded = { null!, new("x", null!), S("game", null!, E(""), E("p", 1)) };
        HandbookReusePlan plan = HandbookReusePlanner.Plan(loaded, Array.Empty<string>(), new[] { P("p", "game", 2), P("q", "game", 2) }, Now);
        Assert.Equal(new HandbookRebuildCounts(1, 1, 0), HandbookShardChurn.CountRebuilds(plan, loaded));
    }

    [Fact]
    public void ItemPagesIsMissPlusNew() => Assert.Equal(5, new HandbookRebuildCounts(2, 3, 7).ItemPages);

    [Fact]
    public void CountRebuildsRejectsNullArguments()
    {
        HandbookReusePlan plan = HandbookReusePlanner.Plan(Array.Empty<HandbookShard>(), Array.Empty<string>(), Array.Empty<HandbookCurrentPage>(), Now);
        Assert.Throws<ArgumentNullException>(() => HandbookShardChurn.CountRebuilds(null!, Array.Empty<HandbookShard>()));
        Assert.Throws<ArgumentNullException>(() => HandbookShardChurn.CountRebuilds(plan, null!));
    }
}
