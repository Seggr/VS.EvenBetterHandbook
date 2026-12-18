using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace EvenBetterHandbook.Runtime;

/// <summary>A cached item page whose stack is among the current build's handbook stacks.</summary>
/// <param name="Index">The index into the build's handbook stacks.</param>
/// <param name="Stack">That stack.</param>
/// <param name="Entry">The cached index entry (full text).</param>
internal readonly record struct HandbookCachedStack(int Index, ItemStack Stack, HandbookEntry Entry);

/// <summary>
/// What <see cref="HandbookShardStore.BeginLoad"/> produced for one build: the context, the loaded shards, the stacks' fingerprints and
/// the reuse plan over the stack pages (<see cref="Plan"/>; the preview and, from P3 on, the item page construction follow it).
/// </summary>
internal sealed class HandbookStoreLoad
{
    public required long BuildId { get; init; }

    /// <summary>The build number (<see cref="HandbookBuildPlan.Builds"/>), for the log and the load timings.</summary>
    public required int Build { get; init; }

    /// <summary>Whether the cached entries are shown while the build runs (the first build; a rebuild only records).</summary>
    public required bool Preview { get; init; }

    /// <summary>The build's stacks (the very array the build uses).</summary>
    public required ItemStack[] StackArray { get; init; }

    public required HandbookContextKey Context { get; init; }

    /// <summary>The context's directory.</summary>
    public required string Directory { get; init; }

    /// <summary>The context directories kept (this one included).</summary>
    public required int ContextCount { get; init; }

    /// <summary>The shards read from the context directory, each as its file holds it (duplicates included).</summary>
    public required List<HandbookShard> Shards { get; init; }

    /// <summary>Per owner (ordinal), the names of the files its shards in <see cref="Shards"/> were read from.</summary>
    public required Dictionary<string, List<string>> ShardFiles { get; init; }

    /// <summary>The entries in <see cref="Shards"/>.</summary>
    public required int ShardEntryCount { get; init; }

    public required HandbookStackFingerprints Stacks { get; init; }

    /// <summary>The owners present this session (the loaded mods' domains, "game", every stack page's owner).</summary>
    public required HashSet<string> PresentOwners { get; init; }

    /// <summary>The reuse plan over the stack pages (other pages are planned when the shards are written).</summary>
    public required HandbookReusePlan Plan { get; init; }

    /// <summary>Time spent reading the shards (background).</summary>
    public required long ReadMs { get; init; }
}

/// <summary>
/// The incremental handbook cache on disk (DES-0002 section 3), replacing the single-file index cache: per context
/// (<see cref="HandbookContextKey.DirectoryName"/>) a directory <c>Cache/evenbetterhandbook/ctx-&lt;hash&gt;</c> under the game's data
/// folder holding one shard per owner (<see cref="HandbookShardFormat"/>). Per build, <see cref="BeginLoad"/> computes the stacks'
/// fingerprints and reads every shard of the context on a background thread (picked up by the main thread with <see cref="TakeLoaded"/>);
/// after a build reached "ready", <see cref="BeginWrite"/> plans the shards again over every indexed page and writes, on a background
/// thread, only the shards whose contents changed (temp file, then replace). Loads and writes never overlap, process-wide. A shard that
/// is damaged or not of this context/owner is deleted; one that cannot be read now is kept. Only the
/// <see cref="HandbookContextRetention.DefaultKeep"/> most recently used contexts are kept; the old single-file caches (<c>*.ebhcache</c>)
/// are deleted. Everything here contains its failures.
/// </summary>
internal sealed class HandbookShardStore
{
    /// <summary>The extension of the single-file index cache this store replaced (deleted on sight).</summary>
    private const string LegacyExtension = ".ebhcache";

    /// <summary>How old a temp file of an interrupted write must be before it is deleted.</summary>
    private static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(1);

    /// <summary>Process-wide: a load or write of an ended session (still running in the background) must not overlap the next session's.</summary>
    private static readonly object Gate = new();

    private static int legacyCleaned;

    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly string root;
    private HandbookStoreLoad? loaded;
    private readonly object publishGate = new();
    private CancellationTokenSource? loadCancel; // under publishGate
    private long loadingBuild; // the build whose load runs (0: none)
    private long missedBuild; // the last build whose load ended without a result

    public HandbookShardStore(ILogger logger, HandbookOnceLog once, string? root = null)
    {
        this.logger = logger;
        this.once = once;
        this.root = root ?? DefaultRoot;
    }

    /// <summary><c>Cache/evenbetterhandbook</c> under the game's data folder.</summary>
    public static string DefaultRoot => Path.Combine(GamePaths.Cache, EvenBetterHandbookModSystem.ModId);

    // ---------- load ----------

    /// <summary>
    /// Starts the load of build <paramref name="buildId"/> (number <paramref name="build"/>) on a background thread: the fingerprints of
    /// <paramref name="stacks"/> (<paramref name="fingerprinter"/>, captured on the main thread), the shards of
    /// <paramref name="context"/> and the reuse plan over the stack pages. A load still running for an older build is cancelled. The
    /// result waits for <see cref="TakeLoaded"/>; a failure is logged once and marks the build missed (<see cref="LoadMissed"/>).
    /// </summary>
    public void BeginLoad(long buildId, int build, ItemStack[] stacks, HandbookFingerprinter fingerprinter, HandbookContextKey context,
        bool preview)
    {
        var cancel = new CancellationTokenSource();
        lock (publishGate)
        {
            CancelLoad();
            loadCancel = cancel;
        }
        Interlocked.Exchange(ref loadingBuild, buildId);
        long started = Stopwatch.GetTimestamp();
        Task.Run(() =>
        {
            try
            {
                HandbookStoreLoad? result = Load(buildId, build, stacks, fingerprinter, context, preview, started, cancel.Token);
                lock (publishGate)
                {
                    // A cancelled (older) load never publishes: it must not take the newer load's place.
                    if (result is not null && !cancel.IsCancellationRequested)
                    {
                        Volatile.Write(ref loaded, result);
                        return;
                    }
                }
                if (!cancel.IsCancellationRequested)
                {
                    Interlocked.Exchange(ref missedBuild, buildId);
                }
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref missedBuild, buildId);
                if (once.First("store-load-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] loading the handbook cache failed; the handbook builds without it: {0}", ex);
                }
            }
            finally
            {
                Interlocked.CompareExchange(ref loadingBuild, 0, buildId);
            }
        });
    }

    /// <summary>Cancels a running load (it publishes nothing). Writes are never cancelled. Any thread.</summary>
    public void CancelLoad()
    {
        lock (publishGate)
        {
            if (loadCancel is { } cancel)
            {
                loadCancel = null;
                try
                {
                    cancel.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    /// <summary>The finished load, once (main thread); null while loading, after it was taken, or when it failed.</summary>
    public HandbookStoreLoad? TakeLoaded() => Interlocked.Exchange(ref loaded, null);

    /// <summary>Whether the load of build <paramref name="buildId"/> ended without a result (nothing will arrive for it).</summary>
    public bool LoadMissed(long buildId) => buildId != 0 && Interlocked.Read(ref missedBuild) == buildId;

    /// <summary>Whether the load of build <paramref name="buildId"/> still runs or its result waits for <see cref="TakeLoaded"/>.</summary>
    public bool IsLoading(long buildId)
        // The running flag first: the background thread publishes the result before it clears the flag.
        => buildId != 0 && (Interlocked.Read(ref loadingBuild) == buildId || Volatile.Read(ref loaded)?.BuildId == buildId);

    private HandbookStoreLoad? Load(long buildId, int build, ItemStack[] stacks, HandbookFingerprinter fingerprinter, HandbookContextKey context,
        bool preview, long started, CancellationToken cancel)
    {
        HandbookStackFingerprints? prints = fingerprinter.Compute(stacks, cancel);
        if (prints is null || cancel.IsCancellationRequested)
        {
            return null;
        }
        long sinceStart = (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
        HandbookLoadTimings.Metric(build, "fingerprints", sinceStart, prints.Computed);

        var present = new HashSet<string>(fingerprinter.ModDomains, StringComparer.Ordinal);
        foreach (string? owner in prints.Owners)
        {
            if (owner is not null)
            {
                present.Add(owner);
            }
        }

        var readWatch = Stopwatch.StartNew();
        string directory = Path.Combine(root, context.DirectoryName);
        var shards = new List<HandbookShard>();
        var shardFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        int contexts;
        lock (Gate)
        {
            CleanLegacy();
            contexts = RetainContexts(context.DirectoryName);
            ReadShards(directory, context.Hash, shards, shardFiles);
        }
        int entries = 0;
        foreach (HandbookShard shard in shards)
        {
            entries += shard.Entries.Count;
        }
        if (cancel.IsCancellationRequested)
        {
            return null;
        }

        var pages = new List<HandbookCurrentPage>(prints.IndexByCode.Count);
        for (int i = 0; i < stacks.Length; i++)
        {
            if (prints.PageCodes[i] is { } code)
            {
                pages.Add(new HandbookCurrentPage(code, prints.Owners[i] ?? "", prints.Fingerprints[i]));
            }
        }
        HandbookReusePlan plan = HandbookReusePlanner.Plan(shards, present, pages, DateTime.UtcNow);
        sinceStart = (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
        HandbookLoadTimings.Metric(build, "reuse", sinceStart, plan.ReuseCount);
        HandbookLoadTimings.Metric(build, "rebuild", sinceStart, plan.RebuildCount);
        return new HandbookStoreLoad
        {
            BuildId = buildId,
            Build = build,
            Preview = preview,
            StackArray = stacks,
            Context = context,
            Directory = directory,
            ContextCount = contexts,
            Shards = shards,
            ShardFiles = shardFiles,
            ShardEntryCount = entries,
            Stacks = prints,
            PresentOwners = present,
            Plan = plan,
            ReadMs = readWatch.ElapsedMilliseconds,
        };
    }

    /// <summary>
    /// Reads every shard of <paramref name="directory"/> (under <see cref="Gate"/>) into <paramref name="shards"/>, and the file names per
    /// owner into <paramref name="files"/>. A file's owner is the one stored in it, which must be the owner whose file name it is
    /// (<see cref="HandbookShardFormat.ReadAnyOwner"/>), so shards of owners absent this session (hashed names included) are loaded too and
    /// their entries deactivated and in time pruned. Damaged shards and shards of another context/owner are deleted (logged once),
    /// unreadable ones kept (logged once); stale temp files are deleted.
    /// </summary>
    private void ReadShards(string directory, ulong contextHash, List<HandbookShard> shards, Dictionary<string, List<string>> files)
    {
        var dir = new DirectoryInfo(directory);
        if (!dir.Exists)
        {
            return;
        }
        foreach (FileInfo file in dir.GetFiles("*" + HandbookShardFormat.Extension))
        {
            HandbookShardReadResult result;
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                result = HandbookShardFormat.ReadAnyOwner(stream, contextHash, file.Name);
            }
            catch (Exception ex)
            {
                // Opening failed (in use by another game instance, access denied): keep it for the next load.
                if (once.First("shard-unavailable"))
                {
                    logger.Notification("[EvenBetterHandbook] the handbook cache shard {0} could not be read now and is kept ({1}).", file.Name, ex.Message);
                }
                continue;
            }
            if (result.Success)
            {
                HandbookShard shard = result.Shard!;
                shards.Add(shard);
                if (!files.TryGetValue(shard.Owner, out List<string>? names))
                {
                    names = new List<string>();
                    files[shard.Owner] = names;
                }
                names.Add(file.Name);
            }
            else if (result.ShouldDelete)
            {
                TryDelete(file.FullName);
                if (once.First("shard-unreadable"))
                {
                    logger.Notification("[EvenBetterHandbook] the handbook cache shard {0} could not be used and was deleted ({1}); its pages are rebuilt.",
                        file.Name, result.Error);
                }
            }
            else if (once.First("shard-unavailable"))
            {
                logger.Notification("[EvenBetterHandbook] the handbook cache shard {0} could not be read now and is kept ({1}).", file.Name, result.Error);
            }
        }
        DateTime cutoff = DateTime.UtcNow - StaleTempAge;
        foreach (FileInfo temp in dir.GetFiles("*.tmp"))
        {
            if (temp.LastWriteTimeUtc < cutoff)
            {
                TryDelete(temp.FullName);
            }
        }
    }

    /// <summary>
    /// Keeps the <see cref="HandbookContextRetention.DefaultKeep"/> most recently used context directories (the current one counts as used
    /// now and is touched when it exists) and deletes the others. Returns the number kept. Under <see cref="Gate"/>.
    /// </summary>
    private int RetainContexts(string current)
    {
        try
        {
            var dir = new DirectoryInfo(root);
            if (!dir.Exists)
            {
                return 1;
            }
            var contexts = new List<(string Name, DateTime LastUsedUtc)> { (current, DateTime.UtcNow) };
            foreach (DirectoryInfo sub in dir.GetDirectories(HandbookContextKey.DirectoryPrefix + "*"))
            {
                if (HandbookContextKey.IsDirectoryName(sub.Name) && !string.Equals(sub.Name, current, StringComparison.Ordinal))
                {
                    contexts.Add((sub.Name, sub.LastWriteTimeUtc));
                }
            }
            Touch(Path.Combine(root, current));
            List<string> evicted = HandbookContextRetention.SelectEvictions(contexts, current);
            foreach (string name in evicted)
            {
                try
                {
                    Directory.Delete(Path.Combine(root, name), recursive: true);
                }
                catch (Exception ex)
                {
                    logger.VerboseDebug("[EvenBetterHandbook] deleting the old handbook cache context {0} failed: {1}", name, ex.Message);
                }
            }
            return contexts.Count - evicted.Count;
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] cleaning up old handbook cache contexts failed: {0}", ex.Message);
            return 1;
        }
    }

    /// <summary>Deletes the single-file index caches of earlier versions (<c>*.ebhcache</c> and their temp files), once per process.</summary>
    private void CleanLegacy()
    {
        if (Interlocked.Exchange(ref legacyCleaned, 1) != 0)
        {
            return;
        }
        try
        {
            var dir = new DirectoryInfo(root);
            if (!dir.Exists)
            {
                return;
            }
            int deleted = 0;
            foreach (FileInfo file in dir.GetFiles("*" + LegacyExtension + "*"))
            {
                if (file.Name.EndsWith(LegacyExtension, StringComparison.OrdinalIgnoreCase)
                    || file.Name.EndsWith(LegacyExtension + ".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(file.FullName);
                    deleted++;
                }
            }
            if (deleted > 0)
            {
                logger.VerboseDebug("[EvenBetterHandbook] {0} old single-file index cache files deleted (replaced by the per-mod handbook cache).", deleted);
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] deleting the old index cache files failed: {0}", ex.Message);
        }
    }

    // ---------- write ----------

    /// <summary>
    /// Plans every shard of <paramref name="load"/>'s context over <paramref name="entries"/> (a snapshot of the index after a build reached
    /// "ready") and writes the changed ones on a background thread (temp file, then replace; empty shards are deleted). An item page gets
    /// its stack's fingerprint only when its real page was indexed this build (<paramref name="realItemPages"/>; a page reduced to its
    /// name must not be reused); every other page is stored without one (preview only). Logs one line with the counts.
    /// </summary>
    public void BeginWrite(HandbookStoreLoad load, IReadOnlyCollection<HandbookEntry> entries, IReadOnlySet<string> realItemPages)
    {
        Task.Run(() =>
        {
            try
            {
                lock (Gate)
                {
                    Write(load, entries, realItemPages);
                }
            }
            catch (Exception ex)
            {
                if (once.First("store-write-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] writing the handbook cache failed (the next world load rebuilds the changed pages again): {0}", ex);
                }
            }
        });
    }

    private void Write(HandbookStoreLoad load, IReadOnlyCollection<HandbookEntry> entries, IReadOnlySet<string> realItemPages)
    {
        var watch = Stopwatch.StartNew();
        DateTime now = DateTime.UtcNow;
        HandbookStackFingerprints prints = load.Stacks;
        var pages = new List<HandbookCurrentPage>(entries.Count);
        var live = new Dictionary<string, HandbookEntry>(entries.Count, StringComparer.Ordinal);
        foreach (HandbookEntry entry in entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.Key))
            {
                continue;
            }
            live[entry.Key] = entry;
            if (entry.IsItemPage && prints.IndexByCode.TryGetValue(entry.Key, out int index))
            {
                ulong? fingerprint = realItemPages.Contains(entry.Key) ? prints.Fingerprints[index] : null;
                pages.Add(new HandbookCurrentPage(entry.Key, prints.Owners[index] ?? "", fingerprint));
            }
            else
            {
                pages.Add(new HandbookCurrentPage(entry.Key, entry.Domain ?? "", null));
            }
        }
        HandbookReusePlan plan = HandbookReusePlanner.Plan(load.Shards, load.PresentOwners, pages, now);

        // The new entries per owner: every rebuilt page, and every reused page whose live entry differs from the cached one (in P2 every
        // page is still built for real, so a difference is a change the fingerprint did not see: the live entry wins).
        var rebuilt = new Dictionary<string, List<HandbookShardEntry>>(StringComparer.Ordinal);
        int stale = 0;
        foreach (HandbookPageDecision decision in plan.Pages)
        {
            if (!live.TryGetValue(decision.PageCode, out HandbookEntry? entry))
            {
                continue;
            }
            if (decision.Action == HandbookReuseAction.Reuse && decision.Cached is { } cached)
            {
                if (HandbookShardDiff.SameContent(cached.Entry, entry))
                {
                    continue;
                }
                stale++;
                logger.VerboseDebug("[EvenBetterHandbook] handbook cache: the page {0} changed although its fingerprint did not; the cached text is replaced.",
                    decision.PageCode);
            }
            if (!rebuilt.TryGetValue(decision.Owner, out List<HandbookShardEntry>? list))
            {
                list = new List<HandbookShardEntry>();
                rebuilt[decision.Owner] = list;
            }
            list.Add(new HandbookShardEntry(entry, decision.Fingerprint, false, now));
        }

        // What the files of each owner hold, as read (duplicates included, every file of the owner): SameShard then sees a duplicate page
        // and the shard is rewritten deduplicated.
        var loadedByOwner = new Dictionary<string, List<HandbookShardEntry>>(StringComparer.Ordinal);
        foreach (HandbookShard shard in load.Shards)
        {
            if (!loadedByOwner.TryGetValue(shard.Owner, out List<HandbookShardEntry>? raw))
            {
                raw = new List<HandbookShardEntry>();
                loadedByOwner[shard.Owner] = raw;
            }
            raw.AddRange(shard.Entries);
        }
        int written = 0;
        int deleted = 0;
        int unchanged = 0;
        int failed = 0;
        long bytes = 0;
        foreach ((string owner, HandbookShardPlan shardPlan) in plan.Shards)
        {
            List<HandbookShardEntry> final = shardPlan.Complete(rebuilt.TryGetValue(owner, out List<HandbookShardEntry>? fresh)
                ? fresh
                : new List<HandbookShardEntry>());
            loadedByOwner.TryGetValue(owner, out List<HandbookShardEntry>? before);
            string fileName = HandbookShardFormat.FileName(owner);
            string path = Path.Combine(load.Directory, fileName);
            List<string> extras = ExtraFiles(load, owner, fileName);
            if (final.Count == 0)
            {
                if (File.Exists(path))
                {
                    TryDelete(path);
                    deleted++;
                }
                deleted += DeleteFiles(load.Directory, extras);
                continue;
            }
            // Loaded from another file than the owner's own one (or from several): the merged shard goes to the owner's file, whatever
            // the entries say.
            if (before is not null && extras.Count == 0 && HandbookShardDiff.SameShard(before, final))
            {
                unchanged++;
                continue;
            }
            try
            {
                bytes += WriteShard(path, load.Context.Hash, owner, final);
                written++;
                deleted += DeleteFiles(load.Directory, extras);
            }
            catch (Exception ex)
            {
                failed++;
                if (once.First("shard-write-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] writing the handbook cache shard {0} failed (its pages are rebuilt at the next world load): {1}",
                        Path.GetFileName(path), ex.Message);
                }
            }
        }
        Touch(load.Directory);
        logger.Notification("[EvenBetterHandbook] handbook cache (build {0}): context {1} ({2} kept), {3} shards loaded ({4} entries); {5} pages reused, {6} rebuilt, {7} reactivated, {8} deactivated, {9} pruned, {10} reused texts stale; {11} shards written ({12:N0} KB), {13} unchanged, {14} deleted, {15} failed in {16} ms; fingerprints {17} ms ({18} stacks, {19} failed).",
            load.Build, load.Context.DirectoryName, load.ContextCount, load.Shards.Count, load.ShardEntryCount, plan.ReuseCount, plan.RebuildCount,
            plan.ReactivatedCount, plan.DeactivatedCount, plan.PrunedCount, stale, written, bytes / 1024, unchanged, deleted, failed,
            watch.ElapsedMilliseconds, prints.ElapsedMs, prints.Computed, prints.Failed);
    }

    /// <summary>
    /// The files <paramref name="owner"/>'s shards were loaded from other than its own <paramref name="fileName"/>: they go once the owner's
    /// own file holds the merged shard. Compared ignoring case, so the owner's own file is never among them on a case-insensitive disk.
    /// </summary>
    private static List<string> ExtraFiles(HandbookStoreLoad load, string owner, string fileName)
    {
        var extras = new List<string>();
        if (load.ShardFiles.TryGetValue(owner, out List<string>? names))
        {
            foreach (string name in names)
            {
                if (!string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase) && !extras.Contains(name))
                {
                    extras.Add(name);
                }
            }
        }
        return extras;
    }

    /// <summary>Deletes the files <paramref name="names"/> of <paramref name="directory"/>; returns how many existed.</summary>
    private static int DeleteFiles(string directory, List<string> names)
    {
        int deleted = 0;
        foreach (string name in names)
        {
            string path = Path.Combine(directory, name);
            if (File.Exists(path))
            {
                TryDelete(path);
                deleted++;
            }
        }
        return deleted;
    }

    /// <summary>Writes one shard atomically (temp file, then replace). Returns its size. Throws on failure (the temp file is removed).</summary>
    private static long WriteShard(string path, ulong contextHash, string owner, List<HandbookShardEntry> entries)
    {
        string temp = path + ".tmp";
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                HandbookShardFormat.Write(stream, contextHash, owner, entries);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            return new FileInfo(path).Length;
        }
        catch (Exception)
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>Marks a context directory as used now (its time decides which contexts are kept).</summary>
    private static void Touch(string directory)
    {
        try
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
        }
    }
}
