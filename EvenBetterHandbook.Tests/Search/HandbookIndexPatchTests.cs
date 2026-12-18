using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookIndex.Patch"/> (replacing stored entries by computed values without re-reading the pages: only entries that changed,
/// generation kept, unknown / re-keyed / throwing entries skipped, null keys = every entry, the new values searchable) and
/// <see cref="HandbookIndexer.EnqueuePatch"/> (queued on the writer thread, after the earlier work).
/// </summary>
public sealed class HandbookIndexPatchTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static HandbookEntry Page(string key, string title, string body = "", int order = 0, bool item = false) => new()
    {
        Key = key,
        Title = title,
        Body = body,
        Order = order,
        CategoryCode = "stack",
        Kind = HandbookKind.Stack,
        IsItemPage = item,
    };

    private static HandbookEntry[] Pages() => new[]
    {
        Page("a", "Iron ingot", order: 0),
        Page("b", "Copper ingot", order: 1),
        Page("c", "Tin ingot", order: 2),
    };

    private static string[] SearchKeys(HandbookIndex index, string text, bool forceLinear = false)
        => index.Search(new HandbookQuery { Text = text }, forceLinear: forceLinear).Hits.Select(h => h.Key).ToArray();

    private static string[] TierKeys(IEnumerable<HandbookTierGroup> groups) => groups.SelectMany(g => g.Hits).Select(h => h.Key).ToArray();

    private static HandbookIndex Index(long generation = 5)
    {
        var index = new HandbookIndex();
        index.Upsert(Pages(), generation);
        return index;
    }

    // ---- which entries change ------------------------------------------------------------------------------------------------------

    [Fact]
    public void PatchesOnlyTheEntriesWhoseValueChanged()
    {
        using HandbookIndex index = Index();
        Assert.True(index.TryGet("c", out HandbookEntry? cBefore));
        int changed = index.Patch(e => e.Key switch
        {
            "a" => e with { Keywords = "fe" }, // changed
            "b" => e with { }, // an equal copy
            _ => e, // the same instance
        });
        Assert.Equal(1, changed);
        Assert.True(index.TryGet("a", out HandbookEntry? a));
        Assert.Equal("fe", a!.Keywords);
        Assert.True(index.TryGet("c", out HandbookEntry? cAfter));
        Assert.Same(cBefore, cAfter);
    }

    [Fact]
    public void NullFromThePatchLeavesTheEntryAlone()
    {
        using HandbookIndex index = Index();
        Assert.Equal(0, index.Patch(_ => null));
        Assert.Equal(new[] { "a" }, SearchKeys(index, "iron"));
    }

    [Fact]
    public void PatchKeepsTheGeneration()
    {
        using HandbookIndex index = Index(generation: 5);
        Assert.Equal(3, index.Patch(e => e with { Keywords = "metal" }));
        // Still generation 5: not stale for 5, stale for 6.
        Assert.Equal(0, index.DeleteStale(5));
        Assert.Equal(3, index.Count);
        Assert.Equal(3, index.DeleteStale(6));
        Assert.Equal(0, index.Count);
    }

    [Fact]
    public void UnknownAndNullKeysAreSkipped()
    {
        using HandbookIndex index = Index();
        var asked = new List<string>();
        int changed = index.Patch(e => { asked.Add(e.Key); return e with { Keywords = "x" }; }, new[] { "missing", null!, "b" });
        Assert.Equal(1, changed);
        Assert.Equal(new[] { "b" }, asked);
        Assert.Equal(3, index.Count);
    }

    [Fact]
    public void APatchedEntryWithAnotherKeyIsSkipped()
    {
        using HandbookIndex index = Index();
        Assert.Equal(0, index.Patch(e => e with { Key = e.Key + "-renamed", Keywords = "x" }));
        Assert.False(index.TryGet("a-renamed", out _));
        Assert.True(index.TryGet("a", out HandbookEntry? a));
        Assert.Equal("", a!.Keywords);
        Assert.Equal(3, index.Count);
    }

    [Fact]
    public void AThrowingPatchSkipsOnlyThatEntry()
    {
        using HandbookIndex index = Index();
        int changed = index.Patch(e => e.Key == "b" ? throw new InvalidOperationException("broken provider") : e with { Keywords = "metal" });
        Assert.Equal(2, changed);
        Assert.Equal(new[] { "c", "a" }, SearchKeys(index, "metal")); // shorter title first
        Assert.True(index.TryGet("b", out HandbookEntry? b));
        Assert.Equal("", b!.Keywords);
    }

    [Fact]
    public void NullKeysPatchEveryEntryAndListedKeysOnlyThose()
    {
        using HandbookIndex index = Index();
        var asked = new List<string>();
        index.Patch(e => { asked.Add(e.Key); return e; }, keys: null);
        Assert.Equal(new[] { "a", "b", "c" }, asked.OrderBy(k => k, StringComparer.Ordinal));
        asked.Clear();
        index.Patch(e => { asked.Add(e.Key); return e; }, new[] { "c", "a" });
        Assert.Equal(new[] { "c", "a" }, asked);
    }

    [Fact]
    public void PatchNullThrowsAndAfterDisposeThrows()
    {
        var index = Index();
        Assert.Throws<ArgumentNullException>(() => index.Patch(null!));
        index.Dispose();
        Assert.Throws<ObjectDisposedException>(() => index.Patch(e => e));
    }

    // ---- the new values are searchable ---------------------------------------------------------------------------------------------

    [Fact]
    public void PatchedKeywordsAndExclusionAreSearchable()
    {
        using HandbookIndex index = Index();
        Assert.Empty(SearchKeys(index, "cuprum"));
        index.Patch(e => e.Key == "b" ? e with { Keywords = "cuprum" } : e);
        Assert.Equal(new[] { "b" }, SearchKeys(index, "cuprum"));
        Assert.Equal(new[] { "b" }, SearchKeys(index, "cuprum", forceLinear: true));

        index.Patch(e => e with { ExcludedFromSearch = true }, new[] { "b" });
        Assert.Empty(SearchKeys(index, "cuprum"));
        Assert.Equal(new[] { "a", "c" }, index.Browse(new HandbookQuery()).Hits.Select(h => h.Key));
    }

    [Fact]
    public void PatchedScopeTextsAreSearchableInTheirScope()
    {
        const string scope = "custom:m:lore";
        using HandbookIndex index = Index();
        var texts = HandbookScopeTexts.From(new (string?, string?)[] { (scope, "forged by dwarves") });
        Assert.Equal(1, index.Patch(e => e with { ScopeTexts = texts }, new[] { "a" }));
        Assert.Equal(new[] { "a" }, TierKeys(index.SearchScope(new HandbookQuery { Text = "dwarves" }, scope)));
        Assert.Equal(new[] { "a" }, TierKeys(index.SearchScope(new HandbookQuery { Text = "dwarves" }, scope, forceLinear: true)));
        // Patched again to none: gone from the scope.
        Assert.Equal(1, index.Patch(e => e with { ScopeTexts = HandbookScopeTexts.Empty }, new[] { "a" }));
        Assert.Empty(index.SearchScope(new HandbookQuery { Text = "dwarves" }, scope));
    }

    [Fact]
    public void APatchedLongScopeRunBecomesAnAlwaysCandidate()
    {
        const string scope = "custom:m:lore";
        using HandbookIndex index = Index();
        string run = new string('x', 252) + "dwarves" + new string('y', 10);
        index.Patch(e => e with { ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { (scope, run) }) }, new[] { "c" });
        Assert.Equal(new[] { "c" }, TierKeys(index.SearchScope(new HandbookQuery { Text = "dwarves" }, scope)));
    }

    [Fact]
    public void PatchedCustomCategoriesFilter()
    {
        const string metals = "custom:m:metals";
        using HandbookIndex index = Index();
        Assert.Empty(index.Search(new HandbookQuery { Text = "ingot", ItemCategory = metals }).Hits);
        Assert.Equal(2, index.Patch(e => e with { CustomCategories = metals }, new[] { "a", "c" }));
        Assert.Equal(new[] { "c", "a" }, index.Search(new HandbookQuery { Text = "ingot", ItemCategory = metals }).Hits.Select(h => h.Key));
        Assert.Equal(new[] { "a", "c" }, index.Browse(new HandbookQuery { ItemCategory = metals }).Hits.Select(h => h.Key));
    }

    [Fact]
    public void PatchedBoostReordersEqualMatches()
    {
        using HandbookIndex index = Index();
        Assert.Equal(new[] { "c", "a", "b" }, SearchKeys(index, "ingot")); // shorter titles first
        index.Patch(e => e with { Boost = 1f }, new[] { "b" });
        Assert.Equal(new[] { "b", "c", "a" }, SearchKeys(index, "ingot"));
        Assert.Equal(new[] { "a", "b", "c" }, index.Browse(new HandbookQuery()).Hits.Select(h => h.Key)); // browse order unchanged
    }

    [Fact]
    public void UnchangedExtrasPatchNothing()
    {
        using HandbookIndex index = Index();
        var extras = new HandbookEntryExtras("", false, "", "", null, 0f);
        Assert.Equal(0, index.Patch(extras.ApplyTo));
        var changedExtras = extras with { Keywords = "metal", Boost = 0.5f };
        Assert.Equal(3, index.Patch(changedExtras.ApplyTo));
        Assert.Equal(0, index.Patch(changedExtras.ApplyTo));
        Assert.Equal(new[] { "c", "a", "b" }, SearchKeys(index, "metal"));
    }

    // ---- HandbookIndexer.EnqueuePatch ----------------------------------------------------------------------------------------------

    private static void WaitIdle(HandbookIndexer indexer) =>
        Assert.True(HandbookCorpus.WaitUntil(() => indexer.Status.PendingWork == 0, Timeout), "the indexer did not drain its queue in time");

    [Fact]
    public void EnqueuePatchRunsAfterTheEarlierWorkAndBeforeTheLater()
    {
        using var indexer = new HandbookIndexer();
        var seen = new List<string>();
        Assert.True(indexer.Enqueue(Enumerable.Range(0, 300).Select(i => Page("early" + i, "Early " + i)), generation: 1));
        Assert.True(indexer.Enqueue(new[] { Page("replaced", "First") }, generation: 1));
        Assert.True(indexer.EnqueuePatch(e =>
        {
            lock (seen)
            {
                seen.Add(e.Key);
            }
            return e with { Keywords = "patched" };
        }, keys: null));
        Assert.True(indexer.Enqueue(new[] { Page("late", "Late") }, generation: 1));
        Assert.True(indexer.Enqueue(new[] { Page("replaced", "Second") }, generation: 1));
        WaitIdle(indexer);

        Assert.Equal(301, seen.Count);
        Assert.DoesNotContain("late", seen);
        string[] patched = SearchKeys(indexer.Index, "patched");
        Assert.Equal(300, patched.Length); // "replaced" lost its keywords to the later upsert
        Assert.DoesNotContain("late", patched);
        Assert.DoesNotContain("replaced", patched);
        Assert.True(indexer.Index.TryGet("replaced", out HandbookEntry? replaced));
        Assert.Equal("Second", replaced!.Title);
    }

    [Fact]
    public void EnqueuePatchCopiesTheKeysNow()
    {
        using var indexer = new HandbookIndexer();
        Assert.True(indexer.Enqueue(Pages(), generation: 1));
        var keys = new List<string> { "a" };
        Assert.True(indexer.EnqueuePatch(e => e with { Keywords = "metal" }, keys));
        keys.Add("b");
        WaitIdle(indexer);
        Assert.Equal(new[] { "a" }, SearchKeys(indexer.Index, "metal"));
    }

    [Fact]
    public void EnqueuePatchNullThrows()
    {
        using var indexer = new HandbookIndexer();
        Assert.Throws<ArgumentNullException>(() => indexer.EnqueuePatch(null!, null));
        Assert.Equal(0, indexer.Status.PendingWork);
    }

    [Fact]
    public async Task EnqueuePatchReturnsFalseAfterComplete()
    {
        using var indexer = new HandbookIndexer();
        indexer.Complete();
        Assert.False(indexer.EnqueuePatch(e => e, null));
        Task finished = await Task.WhenAny(indexer.Completion, Task.Delay(Timeout));
        Assert.Same(indexer.Completion, finished);
    }

    [Fact]
    public void AThrowingQueuedPatchDoesNotFailTheWriter()
    {
        using var indexer = new HandbookIndexer();
        Assert.True(indexer.Enqueue(Pages(), generation: 1));
        Assert.True(indexer.EnqueuePatch(e => e.Key == "a" ? throw new InvalidOperationException() : e with { Keywords = "metal" }, null));
        Assert.True(indexer.Enqueue(new[] { Page("d", "Lead ingot", order: 3) }, generation: 1));
        WaitIdle(indexer);
        Assert.Equal(new[] { "c", "b" }, SearchKeys(indexer.Index, "metal"));
        Assert.Contains("d", SearchKeys(indexer.Index, "lead"));
        Assert.NotEqual(HandbookSearchPhase.Failed, indexer.Status.Phase);
    }
}
