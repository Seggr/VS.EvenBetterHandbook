using System;

namespace EvenBetterHandbook.Core;

/// <summary>
/// When to copy a changing list somewhere else (pure; e.g. EvenBetterHandbook's page list into the vanilla stand-in dialog's fields): on
/// every change while the source is settled, at most once per interval while it is busy (a build swaps thousands of pages), and at
/// once when it becomes busy or settled. Not thread-safe (one caller, the main thread).
/// </summary>
public sealed class HandbookSyncThrottle
{
    private readonly long intervalMs;
    private long revision;
    private bool busy;
    private long lastMs;
    private bool synced;

    /// <summary>A throttle syncing at most every <paramref name="intervalMs"/> ms (negative counts as 0) while busy.</summary>
    public HandbookSyncThrottle(long intervalMs)
    {
        this.intervalMs = Math.Max(0, intervalMs);
    }

    /// <summary>
    /// Whether to sync now, for the source's current <paramref name="currentRevision"/> and <paramref name="currentlyBusy"/> state at
    /// <paramref name="nowMs"/>: true the first time, when the busy state flipped, or when the revision moved (while busy only once
    /// <c>intervalMs</c> passed since the last sync). A true answer records the sync.
    /// </summary>
    public bool ShouldSync(long currentRevision, bool currentlyBusy, long nowMs)
    {
        if (synced && currentRevision == revision && currentlyBusy == busy)
        {
            return false;
        }
        if (synced && currentlyBusy && busy && nowMs - lastMs < intervalMs)
        {
            return false;
        }
        synced = true;
        revision = currentRevision;
        busy = currentlyBusy;
        lastMs = nowMs;
        return true;
    }

    /// <summary>Forgets the last sync (the next <see cref="ShouldSync"/> is true).</summary>
    public void Reset() => synced = false;
}
