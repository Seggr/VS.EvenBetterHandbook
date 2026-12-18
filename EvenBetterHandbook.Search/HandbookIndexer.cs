using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EvenBetterHandbook.Search;

/// <summary>
/// The single background writer of a <see cref="HandbookIndex"/>: the main thread ingests pages in chunks and hands each batch
/// to <see cref="Enqueue"/>; ONE dedicated background thread (below-normal priority) owns every IndexWriter call and refresh, in
/// order. Searches go straight to <see cref="Index"/> from any thread. Poll <see cref="Status"/> for the UI.
/// <para>
/// Typical session: title batches (generation 1) → <see cref="EnqueueMilestone"/>(TitlesReady) → full-text batches (generation 2)
/// → <see cref="EnqueueDeleteStale"/>(2) → <see cref="EnqueueMilestone"/>(FullTextReady) → <see cref="Complete"/>.
/// </para>
/// <para>
/// A failure stops the worker: the status turns <see cref="HandbookSearchPhase.Failed"/> (with the message) and later work is
/// dropped; <see cref="Completion"/> still completes normally, so nothing goes unobserved. Enqueue methods return false once the
/// indexer is completed, failed or disposed.
/// </para>
/// </summary>
public sealed class HandbookIndexer : IDisposable
{
    private enum WorkKind
    {
        Upsert,
        DeleteStale,
        Clear,
        Milestone,
        PatchComponents,
        Patch,
    }

    private sealed record Work(WorkKind Kind, HandbookEntry[]? Entries, long Generation, HandbookSearchPhase Phase,
        Func<string, string?>? Components = null, Func<HandbookEntry, HandbookEntry?>? Patcher = null, string[]? Keys = null);

    private readonly BlockingCollection<Work> queue = new(new ConcurrentQueue<Work>());
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource disposedTask = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread worker;
    private readonly bool ownsIndex;
    private int pending;
    private int phase = (int)HandbookSearchPhase.NotStarted;
    private volatile string? error;
    private int disposed;

    /// <summary>Starts the worker thread over <paramref name="index"/> (a new one when null).</summary>
    /// <param name="index">The index to write; null creates one.</param>
    /// <param name="ownsIndex">Dispose the index with the indexer.</param>
    public HandbookIndexer(HandbookIndex? index = null, bool ownsIndex = true)
    {
        Index = index ?? new HandbookIndex();
        this.ownsIndex = index is null || ownsIndex;
        worker = new Thread(Run)
        {
            IsBackground = true,
            Name = "EvenBetterHandbook indexer",
            Priority = ThreadPriority.BelowNormal,
        };
        worker.Start();
    }

    /// <summary>The index: search it from any thread.</summary>
    public HandbookIndex Index { get; }

    /// <summary>Completes once <see cref="Complete"/> was called and the queue drained (or the worker failed or was disposed).</summary>
    public Task Completion => completion.Task;

    /// <summary>A snapshot for the UI.</summary>
    public HandbookSearchStatus Status
    {
        get
        {
            var current = (HandbookSearchPhase)Volatile.Read(ref phase);
            int count = 0;
            try
            {
                count = Index.Count;
            }
            catch (ObjectDisposedException)
            {
            }
            return new HandbookSearchStatus(current, count, Math.Max(0, Volatile.Read(ref pending)), error);
        }
    }

    /// <summary>Queues an upsert of <paramref name="batch"/> (copied now) with <paramref name="generation"/>.</summary>
    public bool Enqueue(IEnumerable<HandbookEntry> batch, long generation = 0)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return Add(new Work(WorkKind.Upsert, batch.ToArray(), generation, default));
    }

    /// <summary>Queues <see cref="HandbookIndex.DeleteStale"/>(<paramref name="generation"/>).</summary>
    public bool EnqueueDeleteStale(long generation) => Add(new Work(WorkKind.DeleteStale, null, generation, default));

    /// <summary>
    /// Queues <see cref="HandbookIndex.PatchComponents"/>(<paramref name="componentsFor"/>): when the worker reaches it, every entry indexed
    /// so far gets its component names (later upserts carry their own).
    /// </summary>
    public bool EnqueuePatchComponents(Func<string, string?> componentsFor)
    {
        ArgumentNullException.ThrowIfNull(componentsFor);
        return Add(new Work(WorkKind.PatchComponents, null, 0, default, componentsFor));
    }

    /// <summary>
    /// Queues <see cref="HandbookIndex.Patch"/>(<paramref name="patch"/>, <paramref name="keys"/>, copied now; null: every entry): when the
    /// worker reaches it, each listed entry is replaced by the patched one (generation kept) where it changed. The patch runs on the
    /// worker thread, over the entry the index holds then (so an upsert queued before it is not undone).
    /// </summary>
    public bool EnqueuePatch(Func<HandbookEntry, HandbookEntry?> patch, IEnumerable<string>? keys)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return Add(new Work(WorkKind.Patch, null, 0, default, Patcher: patch, Keys: keys?.ToArray()));
    }

    /// <summary>Queues <see cref="HandbookIndex.Clear"/>.</summary>
    public bool EnqueueClear() => Add(new Work(WorkKind.Clear, null, 0, default));

    /// <summary>
    /// Queues a milestone: when the worker reaches it, everything before it is refreshed (searchable) and the status phase becomes
    /// <paramref name="milestone"/>.
    /// </summary>
    public bool EnqueueMilestone(HandbookSearchPhase milestone) => Add(new Work(WorkKind.Milestone, null, 0, milestone));

    /// <summary>No more work: <see cref="Completion"/> completes once the queue has drained. Idempotent.</summary>
    public void Complete()
    {
        try
        {
            queue.CompleteAdding();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private bool Add(Work work)
    {
        if (Volatile.Read(ref disposed) != 0 || error is not null)
        {
            return false;
        }
        Interlocked.Increment(ref pending);
        try
        {
            if (queue.TryAdd(work))
            {
                return true;
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
            // Completed for adding.
        }
        Interlocked.Decrement(ref pending);
        return false;
    }

    private void Run()
    {
        try
        {
            foreach (Work work in queue.GetConsumingEnumerable(stop.Token))
            {
                try
                {
                    if (error is null)
                    {
                        Process(work);
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref pending);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    private void Process(Work work)
    {
        try
        {
            switch (work.Kind)
            {
                case WorkKind.Upsert:
                    // Refresh only when nothing else is queued: one segment per burst of batches instead of one per batch.
                    Index.Upsert(work.Entries!, work.Generation, refresh: queue.Count == 0);
                    SetPhase(HandbookSearchStatus.AfterBatch((HandbookSearchPhase)Volatile.Read(ref phase)));
                    break;
                case WorkKind.DeleteStale:
                    Index.DeleteStale(work.Generation);
                    break;
                case WorkKind.Clear:
                    Index.Clear();
                    break;
                case WorkKind.PatchComponents:
                    Index.PatchComponents(work.Components!);
                    break;
                case WorkKind.Patch:
                    Index.Patch(work.Patcher!, work.Keys);
                    break;
                case WorkKind.Milestone:
                    Index.Refresh();
                    SetPhase(HandbookSearchStatus.AfterMilestone((HandbookSearchPhase)Volatile.Read(ref phase), work.Phase));
                    break;
            }
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref disposed) != 0)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private void Fail(Exception ex)
    {
        error ??= ex.GetType().Name + ": " + ex.Message;
        SetPhase(HandbookSearchPhase.Failed);
    }

    private void SetPhase(HandbookSearchPhase value) => Volatile.Write(ref phase, (int)value);

    /// <summary>
    /// Completes once <see cref="Dispose"/>'s background cleanup finished (worker stopped or given up on, owned index disposed).
    /// </summary>
    public Task Disposed => disposedTask.Task;

    /// <summary>How long the background cleanup waits for an operation in progress before giving up on the worker.</summary>
    public static readonly TimeSpan WorkerStopTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Stops the worker WITHOUT blocking the caller (the game's main thread): queued work is dropped at once (enqueues return false);
    /// waiting for an operation in progress (up to <see cref="WorkerStopTimeout"/>) and disposing the owned index run on a
    /// background task (<see cref="Disposed"/>). Idempotent.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }
        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        Complete();
        if (Thread.CurrentThread == worker)
        {
            Cleanup(joined: true);
            return;
        }
        Task.Run(() =>
        {
            bool joined = false;
            try
            {
                joined = worker.Join(WorkerStopTimeout);
            }
            catch (Exception)
            {
            }
            Cleanup(joined);
        });
    }

    private void Cleanup(bool joined)
    {
        try
        {
            if (ownsIndex)
            {
                // The index guards itself: it waits (bounded) for an operation in progress, else leaves it to the GC.
                Index.Dispose();
            }
            if (joined)
            {
                queue.Dispose();
                stop.Dispose();
            }
        }
        catch (Exception)
        {
            // Shutting down: nothing left to report to.
        }
        finally
        {
            completion.TrySetResult();
            disposedTask.TrySetResult();
        }
    }
}
