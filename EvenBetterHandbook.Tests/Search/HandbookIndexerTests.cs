using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookIndexer"/>: the single background writer. Phase transitions (milestones, Failed sticky), pending work,
/// completion, enqueue after complete / dispose, and the full title → body → stale-delete session. Waits poll with a deadline
/// (<see cref="HandbookCorpus.WaitUntil"/>) or await <see cref="HandbookIndexer.Completion"/> with a timeout; no fixed sleeps.
/// </summary>
public sealed class HandbookIndexerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static HandbookEntry Page(string key, string title, string body = "", int order = 0) =>
        new() { Key = key, Title = title, Body = body, Order = order, CategoryCode = "stack", Kind = HandbookKind.Stack };

    private static void WaitIdle(HandbookIndexer indexer) =>
        Assert.True(HandbookCorpus.WaitUntil(() => indexer.Status.PendingWork == 0, Timeout), "the indexer did not drain its queue in time");

    private static async Task CompleteAndWait(HandbookIndexer indexer)
    {
        indexer.Complete();
        Task finished = await Task.WhenAny(indexer.Completion, Task.Delay(Timeout));
        Assert.Same(indexer.Completion, finished);
        await indexer.Completion;
    }

    private static string[] SearchKeys(HandbookIndex index, string text) =>
        index.Search(new HandbookQuery { Text = text }).Hits.Select(h => h.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();

    [Fact]
    public void StartsNotStarted()
    {
        using var indexer = new HandbookIndexer();
        HandbookSearchStatus status = indexer.Status;
        Assert.Equal(HandbookSearchPhase.NotStarted, status.Phase);
        Assert.Equal(0, status.IndexedCount);
        Assert.Equal(0, status.PendingWork);
        Assert.Null(status.Error);
        Assert.False(status.IsSearchable);
        Assert.False(status.IsSettled);
    }

    [Fact]
    public void ABatchMovesToIndexingAndMilestonesSetThePhase()
    {
        using var indexer = new HandbookIndexer();
        Assert.True(indexer.Enqueue(new[] { Page("a", "Iron ingot") }, generation: 1));
        WaitIdle(indexer);
        Assert.Equal(HandbookSearchPhase.Indexing, indexer.Status.Phase);

        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady));
        WaitIdle(indexer);
        Assert.Equal(HandbookSearchPhase.TitlesReady, indexer.Status.Phase);
        Assert.True(indexer.Status.IsSearchable);
        Assert.False(indexer.Status.IsFullText);

        // A later batch keeps the reached phase.
        Assert.True(indexer.Enqueue(new[] { Page("b", "Copper ingot") }, generation: 1));
        WaitIdle(indexer);
        Assert.Equal(HandbookSearchPhase.TitlesReady, indexer.Status.Phase);

        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady));
        WaitIdle(indexer);
        Assert.Equal(HandbookSearchPhase.FullTextReady, indexer.Status.Phase);
        Assert.True(indexer.Status.IsSettled);

        // A re-index may go back to titles.
        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady));
        WaitIdle(indexer);
        Assert.Equal(HandbookSearchPhase.TitlesReady, indexer.Status.Phase);
        Assert.Equal(2, indexer.Status.IndexedCount);
    }

    [Fact]
    public async Task FailureIsStickyAndStopsFurtherWork()
    {
        using var indexer = new HandbookIndexer();
        Assert.True(indexer.Enqueue(new[] { Page("a", "Iron") }, generation: 1));
        // An empty key makes HandbookIndex.Upsert throw on the worker.
        Assert.True(indexer.Enqueue(new[] { new HandbookEntry { Key = "", Title = "broken" } }, generation: 1));
        Assert.True(HandbookCorpus.WaitUntil(() => indexer.Status.Phase == HandbookSearchPhase.Failed, Timeout), "never failed");

        HandbookSearchStatus failed = indexer.Status;
        Assert.NotNull(failed.Error);
        Assert.StartsWith("ArgumentException", failed.Error);
        Assert.False(failed.IsSearchable);

        Assert.False(indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady));
        Assert.False(indexer.Enqueue(new[] { Page("b", "Copper") }));
        Assert.False(indexer.EnqueueDeleteStale(2));
        Assert.False(indexer.EnqueueClear());

        await CompleteAndWait(indexer);
        Assert.Equal(HandbookSearchPhase.Failed, indexer.Status.Phase);
        Assert.Equal(0, indexer.Status.PendingWork);
        Assert.True(indexer.Status.IsSettled);
    }

    [Fact]
    public void FailedDropsWorkQueuedBeforeTheFailure()
    {
        using var indexer = new HandbookIndexer();
        // Queue everything at once: the milestone and the batch after the failing one are dropped, not processed.
        var batches = new List<HandbookEntry[]>
        {
            new[] { new HandbookEntry { Key = "", Title = "broken" } },
            new[] { Page("late", "Late page") },
        };
        Assert.True(indexer.Enqueue(batches[0]));
        indexer.Enqueue(batches[1]);
        indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady);
        WaitIdle(indexer);
        Assert.Equal(HandbookSearchPhase.Failed, indexer.Status.Phase);
        Assert.False(indexer.Index.TryGet("late", out _));
    }

    [Fact]
    public async Task CompletionCompletesAfterTheQueueDrains()
    {
        using var indexer = new HandbookIndexer();
        for (int i = 0; i < 20; i++)
        {
            Assert.True(indexer.Enqueue(Enumerable.Range(0, 50).Select(j => Page($"p{i}-{j}", $"Page {i} {j}"))));
        }
        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady));
        Assert.False(indexer.Completion.IsCompleted); // not before Complete()

        await CompleteAndWait(indexer);
        HandbookSearchStatus status = indexer.Status;
        Assert.Equal(0, status.PendingWork);
        Assert.Equal(1000, status.IndexedCount);
        Assert.Equal(HandbookSearchPhase.TitlesReady, status.Phase);
        Assert.Equal(1000, indexer.Index.Search(new HandbookQuery { Text = "page" }).TotalHits);

        indexer.Complete(); // idempotent
    }

    [Fact]
    public async Task EnqueueReturnsFalseAfterComplete()
    {
        using var indexer = new HandbookIndexer();
        indexer.Complete();
        Assert.False(indexer.Enqueue(new[] { Page("a", "Iron") }));
        Assert.False(indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady));
        Assert.False(indexer.EnqueueDeleteStale(1));
        Assert.False(indexer.EnqueueClear());
        Assert.False(indexer.EnqueuePatchComponents(_ => "x"));
        await CompleteAndWait(indexer);
        Assert.Equal(0, indexer.Status.PendingWork);
        Assert.Equal(HandbookSearchPhase.NotStarted, indexer.Status.Phase);
    }

    [Fact]
    public void PatchComponentsRunsAfterTheEarlierUpsertsAndBeforeTheLaterOnes()
    {
        using var indexer = new HandbookIndexer();
        var seen = new List<string>();
        Assert.True(indexer.Enqueue(Enumerable.Range(0, 500).Select(i => Page("early" + i, "Early page " + i)), generation: 1));
        Assert.True(indexer.Enqueue(new[] { Page("replaced", "First version") }, generation: 1));
        Assert.True(indexer.EnqueuePatchComponents(key =>
        {
            lock (seen)
            {
                seen.Add(key);
            }
            return "gear " + key;
        }));
        Assert.True(indexer.Enqueue(new[] { Page("late", "Late page") }, generation: 1));
        Assert.True(indexer.Enqueue(new[] { Page("replaced", "Second version") }, generation: 1));
        WaitIdle(indexer);

        // Every page queued before the patch was there when it ran; the pages queued after it were not.
        Assert.Equal(501, seen.Count);
        Assert.Contains("early0", seen);
        Assert.Contains("early499", seen);
        Assert.Contains("replaced", seen);
        Assert.DoesNotContain("late", seen);

        Assert.True(indexer.Index.TryGet("early7", out HandbookEntry? early));
        Assert.Equal("gear early7", early!.Components);
        // Later upserts carry their own components (none here), also for a page the patch had reached.
        Assert.True(indexer.Index.TryGet("late", out HandbookEntry? late));
        Assert.Equal("", late!.Components);
        Assert.True(indexer.Index.TryGet("replaced", out HandbookEntry? replaced));
        Assert.Equal("Second version", replaced!.Title);
        Assert.Equal("", replaced.Components);

        // The patched components are searchable once the worker reached them (the patch refreshes).
        List<HandbookTierGroup> tiers = indexer.Index.SearchTiers(new HandbookQuery { Text = "early499" }, HandbookSearchScope.Components);
        Assert.Equal(new[] { "early499" }, tiers.SelectMany(g => g.Hits).Select(h => h.Key));
        List<HandbookHit> gear = indexer.Index.SearchTiers(new HandbookQuery { Text = "gear late" }, HandbookSearchScope.Components)
            .SelectMany(g => g.Hits).ToList();
        Assert.Equal(500, gear.Count); // the early pages ("replaced" lost its patched components to the later upsert)
        Assert.DoesNotContain(gear, h => h.Key is "late" or "replaced");
        Assert.Equal(HandbookSearchPhase.Indexing, indexer.Status.Phase);
    }

    [Fact]
    public void EnqueuePatchComponentsNullThrows()
    {
        using var indexer = new HandbookIndexer();
        Assert.Throws<ArgumentNullException>(() => indexer.EnqueuePatchComponents(null!));
        Assert.Equal(0, indexer.Status.PendingWork);
    }

    [Fact]
    public async Task DisposeStopsCompletesAndDisposesTheOwnedIndex()
    {
        var indexer = new HandbookIndexer();
        Assert.True(indexer.Enqueue(new[] { Page("a", "Iron") }));
        indexer.Dispose();
        indexer.Dispose(); // idempotent

        Assert.False(indexer.Enqueue(new[] { Page("b", "Copper") }));
        Assert.False(indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady));
        indexer.Complete(); // no throw after dispose
        // Dispose only starts the cleanup: the owned index is disposed in the background (Disposed), not by the time Dispose returns.
        Task finished = await Task.WhenAny(indexer.Disposed, Task.Delay(Timeout));
        Assert.Same(indexer.Disposed, finished);
        Assert.True(indexer.Completion.IsCompleted, "Completion must be complete once Disposed is");

        Assert.Throws<ObjectDisposedException>(() => indexer.Index.Upsert(new[] { Page("c", "Tin") }));
        Assert.Equal(0, indexer.Status.IndexedCount);
        Assert.Empty(indexer.Index.Search(new HandbookQuery { Text = "iron" }).Hits);
    }

    [Fact]
    public async Task DisposeDoesNotWaitForABatchInFlight()
    {
        // The game's main thread calls Dispose (leaving the world): it must not block on the worker's current batch.
        List<HandbookEntry> pages = HandbookCorpus.Generate(20_000, seed: 31);
        var indexer = new HandbookIndexer();
        Assert.True(indexer.Enqueue(pages, generation: 1));
        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady));
        // The batch is in flight once its first entries are in (the entry map is updated per entry, Lucene behind it).
        Assert.True(HandbookCorpus.WaitUntil(() => indexer.Index.Count > 0, Timeout), "the worker never started the batch");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        indexer.Dispose();
        TimeSpan disposeTook = watch.Elapsed;
        int countAtReturn = indexer.Index.Count;
        bool disposedAtReturn = indexer.Disposed.IsCompleted;

        // A blocking Dispose would have waited for the batch and cleared the index: entries still there and Disposed pending
        // mean it returned while the worker was busy.
        Assert.False(disposedAtReturn, $"Disposed completed before Dispose returned (count {countAtReturn} / {pages.Count})");
        Assert.InRange(countAtReturn, 1, pages.Count);
        Assert.True(disposeTook < TimeSpan.FromSeconds(2), $"Dispose took {disposeTook.TotalMilliseconds:F0} ms");
        Assert.False(indexer.Enqueue(new[] { Page("late", "Late") }), "queued work is dropped at once");

        Task finished = await Task.WhenAny(indexer.Disposed, Task.Delay(Timeout));
        Assert.Same(indexer.Disposed, finished);
        await indexer.Disposed;
        Assert.True(indexer.Completion.IsCompleted);
        Assert.Equal(0, indexer.Index.Count);
        Assert.Throws<ObjectDisposedException>(() => indexer.Index.Refresh());
        // The milestone queued behind the batch was dropped: the phase never reached TitlesReady.
        Assert.NotEqual(HandbookSearchPhase.TitlesReady, indexer.Status.Phase);
    }

    [Fact]
    public async Task DisposedCompletesForAnIdleIndexerAndDisposeIsIdempotent()
    {
        var indexer = new HandbookIndexer();
        indexer.Dispose();
        indexer.Dispose();
        Task finished = await Task.WhenAny(indexer.Disposed, Task.Delay(Timeout));
        Assert.Same(indexer.Disposed, finished);
        Assert.True(indexer.Completion.IsCompleted);
        Assert.Throws<ObjectDisposedException>(() => indexer.Index.Clear());
    }

    [Fact]
    public void StopTimeoutsAreBounded()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), HandbookIndexer.WorkerStopTimeout);
        Assert.Equal(TimeSpan.FromSeconds(10), HandbookIndex.DisposeTimeout);
    }

    [Fact]
    public async Task DisposeLeavesAnIndexItDoesNotOwn()
    {
        using var index = new HandbookIndex();
        var indexer = new HandbookIndexer(index, ownsIndex: false);
        Assert.Same(index, indexer.Index);
        Assert.True(indexer.Enqueue(new[] { Page("a", "Iron") }));
        WaitIdle(indexer);
        indexer.Dispose();
        Assert.Same(indexer.Disposed, await Task.WhenAny(indexer.Disposed, Task.Delay(Timeout)));

        Assert.Equal(1, index.Count);
        index.Upsert(new[] { Page("b", "Copper") });
        Assert.Equal(new[] { "b" }, SearchKeys(index, "copper"));
    }

    [Fact]
    public void EnqueueCopiesTheBatch()
    {
        using var indexer = new HandbookIndexer();
        var batch = new List<HandbookEntry> { Page("a", "Iron"), Page("b", "Copper") };
        Assert.True(indexer.Enqueue(batch));
        batch.Clear();
        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady));
        WaitIdle(indexer);
        Assert.Equal(2, indexer.Index.Count);
    }

    [Fact]
    public async Task FullSessionTitlesThenBodiesThenStaleDelete()
    {
        List<HandbookEntry> pages = HandbookCorpus.Generate(600, seed: 42);
        using var indexer = new HandbookIndexer();

        // Phase 1: titles only (generation 1), in chunks.
        foreach (HandbookEntry[] chunk in pages.Select(p => p with { Body = "" }).Chunk(64))
        {
            Assert.True(indexer.Enqueue(chunk, generation: 1));
        }
        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady));
        Assert.True(HandbookCorpus.WaitUntil(() => indexer.Status.Phase == HandbookSearchPhase.TitlesReady, Timeout));

        HandbookSearchStatus titles = indexer.Status;
        Assert.Equal(pages.Count, titles.IndexedCount);
        Assert.True(titles.IsSearchable);
        Assert.False(titles.IsFullText);
        HandbookEntry[] titleOnly = pages.Select(p => p with { Body = "" }).ToArray();
        foreach (string text in new[] { "smelted", "ingot", "ore" })
        {
            var query = new HandbookQuery { Text = text };
            HandbookCorpus.AssertSameResults(HandbookLinearSearch.Search(titleOnly, query), indexer.Index.Search(query), $"titles '{text}'");
        }
        int smeltedInTitles = indexer.Index.Search(new HandbookQuery { Text = "smelted" }).TotalHits;
        Assert.NotEmpty(SearchKeys(indexer.Index, "ingot"));

        // Phase 2: bodies (generation 2) for all but 25 pages (removed from the handbook meanwhile), then the stale delete.
        HandbookEntry[] kept = pages.Skip(25).ToArray();
        string[] removed = pages.Take(25).Select(p => p.Key).ToArray();
        foreach (HandbookEntry[] chunk in kept.Chunk(64))
        {
            Assert.True(indexer.Enqueue(chunk, generation: 2));
        }
        Assert.True(indexer.EnqueueDeleteStale(2));
        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady));
        await CompleteAndWait(indexer);

        HandbookSearchStatus full = indexer.Status;
        Assert.Equal(HandbookSearchPhase.FullTextReady, full.Phase);
        Assert.Equal(kept.Length, full.IndexedCount);
        Assert.Equal(0, full.PendingWork);
        Assert.Null(full.Error);
        Assert.True(full.IsSettled);
        Assert.True(full.IsFullText);

        Assert.True(indexer.Index.Search(new HandbookQuery { Text = "smelted" }).TotalHits > smeltedInTitles, "bodies not searchable");

        foreach (string key in removed)
        {
            Assert.False(indexer.Index.TryGet(key, out _), key + " survived DeleteStale");
        }

        // The final index searches exactly like the linear reference over the kept pages.
        foreach (string text in new[] { "smelted", "ingot", "ore", "saw-blade", "(", " " })
        {
            foreach (bool duplicates in new[] { false, true })
            {
                var query = new HandbookQuery { Text = text, IncludeDuplicates = duplicates };
                HandbookCorpus.AssertSameResults(HandbookLinearSearch.Search(kept, query), indexer.Index.Search(query), $"session '{text}' dups={duplicates}");
            }
        }
    }

    [Fact]
    public async Task SearchesFromOtherThreadsWhileIndexingDoNotThrow()
    {
        List<HandbookEntry> pages = HandbookCorpus.Generate(1500, seed: 5);
        using var indexer = new HandbookIndexer();
        using var stop = new CancellationTokenSource();
        Task[] readers = Enumerable.Range(0, 3).Select(r => Task.Run(() =>
        {
            string[] texts = { "iron", "ore", "(", "saw-blade", "", "pickaxw" };
            int n = 0;
            while (!stop.IsCancellationRequested)
            {
                string text = texts[(n++ + r) % texts.Length];
                indexer.Index.Search(new HandbookQuery { Text = text }, max: 50);
                indexer.Index.Suggest(new HandbookQuery { Text = text });
                _ = indexer.Status;
            }
        })).ToArray();

        foreach (HandbookEntry[] chunk in pages.Chunk(100))
        {
            Assert.True(indexer.Enqueue(chunk, generation: 1));
        }
        Assert.True(indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady));
        await CompleteAndWait(indexer);
        stop.Cancel();
        Task all = Task.WhenAll(readers);
        Assert.Same(all, await Task.WhenAny(all, Task.Delay(Timeout)));
        await all; // rethrows a reader exception

        Assert.Equal(HandbookSearchPhase.FullTextReady, indexer.Status.Phase);
        HandbookCorpus.AssertSameResults(HandbookLinearSearch.Search(pages, new HandbookQuery { Text = "iron" }),
            indexer.Index.Search(new HandbookQuery { Text = "iron" }), "after concurrent indexing");
    }
}

/// <summary>The pure phase rules and status flags of <see cref="HandbookSearchStatus"/>.</summary>
public sealed class HandbookSearchStatusTests
{
    [Theory]
    [InlineData(HandbookSearchPhase.NotStarted, HandbookSearchPhase.Indexing)]
    [InlineData(HandbookSearchPhase.Indexing, HandbookSearchPhase.Indexing)]
    [InlineData(HandbookSearchPhase.TitlesReady, HandbookSearchPhase.TitlesReady)]
    [InlineData(HandbookSearchPhase.FullTextReady, HandbookSearchPhase.FullTextReady)]
    [InlineData(HandbookSearchPhase.Failed, HandbookSearchPhase.Failed)]
    public void AfterBatchOnlyLeavesNotStarted(HandbookSearchPhase phase, HandbookSearchPhase expected)
    {
        Assert.Equal(expected, HandbookSearchStatus.AfterBatch(phase));
    }

    [Theory]
    [InlineData(HandbookSearchPhase.NotStarted, HandbookSearchPhase.TitlesReady, HandbookSearchPhase.TitlesReady)]
    [InlineData(HandbookSearchPhase.Indexing, HandbookSearchPhase.FullTextReady, HandbookSearchPhase.FullTextReady)]
    [InlineData(HandbookSearchPhase.FullTextReady, HandbookSearchPhase.TitlesReady, HandbookSearchPhase.TitlesReady)]
    [InlineData(HandbookSearchPhase.Failed, HandbookSearchPhase.FullTextReady, HandbookSearchPhase.Failed)]
    [InlineData(HandbookSearchPhase.Failed, HandbookSearchPhase.TitlesReady, HandbookSearchPhase.Failed)]
    public void AfterMilestoneAppliesUnlessFailed(HandbookSearchPhase phase, HandbookSearchPhase milestone, HandbookSearchPhase expected)
    {
        Assert.Equal(expected, HandbookSearchStatus.AfterMilestone(phase, milestone));
    }

    [Theory]
    [InlineData(HandbookSearchPhase.NotStarted, 0, false, false, false)]
    [InlineData(HandbookSearchPhase.Indexing, 0, false, false, false)]
    [InlineData(HandbookSearchPhase.TitlesReady, 0, true, false, false)]
    [InlineData(HandbookSearchPhase.FullTextReady, 0, true, true, true)]
    [InlineData(HandbookSearchPhase.FullTextReady, 2, true, true, false)]
    [InlineData(HandbookSearchPhase.Failed, 0, false, false, true)]
    [InlineData(HandbookSearchPhase.Failed, 1, false, false, false)]
    public void Flags(HandbookSearchPhase phase, int pending, bool searchable, bool fullText, bool settled)
    {
        var status = new HandbookSearchStatus(phase, 10, pending);
        Assert.Equal(searchable, status.IsSearchable);
        Assert.Equal(fullText, status.IsFullText);
        Assert.Equal(settled, status.IsSettled);
    }

    [Fact]
    public void NotStartedIsTheEmptyInitialState()
    {
        Assert.Equal(new HandbookSearchStatus(HandbookSearchPhase.NotStarted, 0, 0), HandbookSearchStatus.NotStarted);
    }
}
