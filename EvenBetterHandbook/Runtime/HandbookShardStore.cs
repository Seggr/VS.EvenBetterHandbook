using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using EvenBetterHandbook.Vanilla;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace EvenBetterHandbook.Runtime;

/// <summary>A cached item page whose stack is among the current build's handbook stacks.</summary>
/// <param name="Index">The index into the build's handbook stacks.</param>
/// <param name="Stack">That stack.</param>
/// <param name="Entry">The cached index entry (full text).</param>
internal readonly record struct HandbookCachedStack(int Index, ItemStack Stack, HandbookEntry Entry);

/// <summary>An item page (or only its name) a running build finished and has not saved (<see cref="HandbookBuilder.TakeUnsaved"/>).</summary>
/// <param name="Index">The index into the build's handbook stacks.</param>
/// <param name="Entry">Its index entry.</param>
/// <param name="NameOnly">The page itself is not built yet.</param>
internal readonly record struct HandbookUnsavedPage(int Index, HandbookEntry Entry, bool NameOnly);

/// <summary>What a cache write needs of a build besides its load (<see cref="HandbookBuilder.WriteSnapshot"/>, main thread).</summary>
/// <param name="Entries">A snapshot of the index after the build reached "ready".</param>
/// <param name="RealItemPages">The page codes whose real item page was indexed (they may keep their stack's fingerprint).</param>
/// <param name="FactoryItemPages">Of those, the ones made from the cache without the constructor (their texts are the cached ones unless
/// healed).</param>
/// <param name="HiddenItemPages">Real item pages the foreign pass removed from the list, by page code, with the entry they had when first
/// indexed: stored as hidden entries (DES-0002 P3b).</param>
/// <param name="UnstableCodes">Page codes of item pages whose code changed while they were built: never stored.</param>
/// <param name="Full">The build ignored the reuse plan (<c>.debug reloadhandbook full</c>): every shard is rewritten.</param>
internal sealed record HandbookWriteSnapshot(IReadOnlyCollection<HandbookEntry> Entries, IReadOnlySet<string> RealItemPages,
    IReadOnlySet<string> FactoryItemPages, IReadOnlyDictionary<string, HandbookEntry> HiddenItemPages, IReadOnlySet<string> UnstableCodes,
    bool Full);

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

    /// <summary>
    /// The meal recipe ingredient matching cache of the context (<see cref="HandbookValstacksFormat"/>, DES-0003 step 2), or null when
    /// there is none or it could not be read.
    /// </summary>
    public HandbookValstacksCache? Valstacks { get; init; }

    /// <summary>The matching key of this session (<see cref="HandbookFingerprinter.MatchingKey"/>), or null when it could not be made (then
    /// no recipe matching is restored or stored).</summary>
    public ulong? ValstacksKey { get; init; }

    /// <summary>How far the last build that saved anything in this context came.</summary>
    public HandbookBuildState State { get; init; }

    /// <summary>
    /// Whether this build goes on from what an unfinished one saved: names, item pages or recipe ingredients. Not after a complete one: partial
    /// matches can stay behind it (a recipe that fails at every load keeps the finished file from being written).
    /// </summary>
    public bool GoesOn => State == HandbookBuildState.Unfinished && (Resumed.Names.Count > 0 || Resumed.Pages.Count > 0
        || (PartialValstacks is { } matches && matches.MatchingKey == ValstacksKey) || (PartialAcaValstacks is { } aca && aca.MatchingKey == AcaValstacksKey));

    /// <summary>What an unfinished build left of its item pages, as far as it still holds; <see cref="Plan"/> has the pages already.</summary>
    public HandbookResumed Resumed { get; init; } = HandbookResumed.None;

    /// <summary>What the reuse plans are made over: the finished cache, then the pages of an unfinished build.</summary>
    public IEnumerable<HandbookShard> PlannedShards => Shards.Concat(Resumed.Shards);

    /// <summary>The recipe ingredient matches of an unfinished build, or null.</summary>
    public HandbookValstacksCache? PartialValstacks { get; init; }

    /// <summary>The same for the A Culinary Artillery pre-fill.</summary>
    public HandbookValstacksCache? PartialAcaValstacks { get; init; }

    /// <summary>The A Culinary Artillery pre-fill's matching cache (TODO-0025; <see cref="HandbookValstacksFormat.AcaFileName"/>), or null.</summary>
    public HandbookValstacksCache? AcaValstacks { get; init; }

    /// <summary>
    /// The pre-fill's matching key (<see cref="HandbookFingerprinter.AcaMatchingKey"/>), or null when ACA's page list patch is not there (or
    /// not of the known shape) or the key could not be made.
    /// </summary>
    public ulong? AcaValstacksKey { get; init; }

    /// <summary>The fingerprinter of this load (its memos; the component index key uses it once the load is done, DES-0003 step 4).</summary>
    public HandbookFingerprinter? Fingerprinter { get; init; }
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
/// <para>
/// A build that takes minutes also saves what it finished while it runs, next to the cache and never in its files: item pages in segments
/// (<see cref="BeginSavePages"/>, <see cref="HandbookPartialFormat"/>), recipe ingredient matches in a file of their own
/// (<see cref="BeginSaveMatches"/>). <see cref="HandbookBuildStateFormat"/> records that the build is unfinished before the first of them is
/// there, and that it is complete once every shard is written; only then the segments go. The next load takes over what still holds
/// (<see cref="HandbookResume"/>).
/// </para>
/// </summary>
internal sealed class HandbookShardStore
{
    /// <summary>The extension of the single-file index cache this store replaced (deleted on sight).</summary>
    private const string LegacyExtension = ".ebhcache";

    /// <summary>How old a temp file of an interrupted write must be before it is deleted.</summary>
    private static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(1);

    /// <summary>Process-wide: a load or write of an ended session (still running in the background) must not overlap the next session's.</summary>
    private static readonly object Gate = new();

    /// <summary>
    /// Process-wide, under <see cref="TailGate"/>: the last queued write (cache write or heal write). Writes run one after the other in the
    /// order they were queued (a heal write never lands before the build write queued earlier), and a load waits for the writes queued
    /// before it started (it reads what they wrote).
    /// </summary>
    private static Task tail = Task.CompletedTask;

    private static readonly object TailGate = new();

    private static int legacyCleaned;

    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly string root;
    private HandbookStoreLoad? loaded;
    private readonly object publishGate = new();
    private CancellationTokenSource? loadCancel; // under publishGate
    private int loading; // loads that run, cancelled ones too
    private long missedBuild; // the last build whose load ended without a result
    private int saving; // saves of a running build that wait or run
    private int segments; // named so far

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
        Interlocked.Increment(ref loading);
        long started = Stopwatch.GetTimestamp();
        Task before = Tail;
        Task.Run(() =>
        {
            try
            {
                HandbookStoreLoad? result = Load(buildId, build, stacks, fingerprinter, context, preview, started, before, cancel.Token);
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
                Interlocked.Decrement(ref loading);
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

    /// <summary>Whether a load still runs, of whatever build (a cancelled one takes a moment to end), or a result waits for
    /// <see cref="TakeLoaded"/>.</summary>
    // The running count first: the background thread publishes the result before it counts itself out.
    public bool IsLoading => Volatile.Read(ref loading) > 0 || Volatile.Read(ref loaded) is not null;

    private HandbookStoreLoad? Load(long buildId, int build, ItemStack[] stacks, HandbookFingerprinter fingerprinter, HandbookContextKey context,
        bool preview, long started, Task writesBefore, CancellationToken cancel)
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

        // The writes queued before this load (the last build's cache write, heals) go first: the shards are read as they wrote them.
        WaitQuietly(writesBefore, cancel);
        if (cancel.IsCancellationRequested)
        {
            return null;
        }
        var readWatch = Stopwatch.StartNew();
        string directory = Path.Combine(root, context.DirectoryName);
        var shards = new List<HandbookShard>();
        var shardFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        int contexts;
        HandbookValstacksCache? valstacks;
        HandbookValstacksCache? partialValstacks;
        HandbookBuildState state;
        List<(string File, HandbookPartialReadResult Segment)> saved;
        lock (Gate)
        {
            CleanLegacy();
            contexts = RetainContexts(context.DirectoryName);
            ReadShards(directory, context.Hash, shards, shardFiles);
            state = ReadState(directory, context.Hash);
            saved = ReadSegments(directory, context.Hash, state);
            valstacks = ReadValstacks(directory, context.Hash, HandbookValstacksFormat.FileName);
            partialValstacks = ReadValstacks(directory, context.Hash, HandbookValstacksFormat.FileName, partial: true);
        }
        ulong? valstacksKey = null;
        try
        {
            valstacksKey = fingerprinter.MatchingKey();
        }
        catch (Exception ex)
        {
            if (once.First("valstacks-key-failed"))
            {
                logger.Warning("[EvenBetterHandbook] the recipe ingredient cache key could not be made; the meal recipes are matched without the cache: {0}", ex);
            }
        }
        // The A Culinary Artillery pre-fill's cache (TODO-0025): only when its page list patch is there and of the known shape.
        HandbookValstacksCache? acaValstacks = null;
        HandbookValstacksCache? partialAcaValstacks = null;
        ulong? acaKey = null;
        if (valstacksKey is { } baseKey && AcaHandbookCompat.Detect(out _) is { } aca)
        {
            try
            {
                acaKey = fingerprinter.AcaMatchingKey(baseKey, aca);
                lock (Gate)
                {
                    acaValstacks = ReadValstacks(directory, context.Hash, HandbookValstacksFormat.AcaFileName);
                    partialAcaValstacks = ReadValstacks(directory, context.Hash, HandbookValstacksFormat.AcaFileName, partial: true);
                }
            }
            catch (Exception ex)
            {
                acaKey = null;
                if (once.First("valstacks-aca-key-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] the A Culinary Artillery recipe ingredient cache key could not be made; its entries are matched without the cache: {0}", ex);
                }
            }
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
        HandbookResumed resumed = Resume(directory, shards, saved, pages);
        HandbookReusePlan plan = HandbookReusePlanner.Plan(shards.Concat(resumed.Shards), present, pages, DateTime.UtcNow);
        if (state == HandbookBuildState.Unfinished)
        {
            logger.Notification("[EvenBetterHandbook] the last handbook build of these mods did not finish; this one goes on from what it saved: {0} item pages, {1} names, the ingredients of {2} recipes (the rest is built).",
                resumed.Pages.Count, resumed.Names.Count, (partialValstacks?.Recipes.Count ?? 0) + (partialAcaValstacks?.Recipes.Count ?? 0));
        }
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
            State = state,
            Resumed = resumed,
            Valstacks = valstacks,
            PartialValstacks = partialValstacks,
            ValstacksKey = valstacksKey,
            AcaValstacks = acaValstacks,
            PartialAcaValstacks = partialAcaValstacks,
            AcaValstacksKey = acaKey,
            Fingerprinter = fingerprinter,
        };
    }

    /// <summary>
    /// Reads the meal recipe ingredient matching cache of a context directory (under <see cref="Gate"/>): null when there is none; a
    /// damaged file or one of another context / format is deleted (logged once), one that cannot be read now is kept (logged once).
    /// <paramref name="partial"/>: what an unfinished build saved of it.
    /// </summary>
    private HandbookValstacksCache? ReadValstacks(string directory, ulong contextHash, string fileName, bool partial = false)
    {
        string path = Path.Combine(directory, partial ? HandbookValstacksFormat.PartialFileName(fileName) : fileName);
        if (!File.Exists(path))
        {
            return null;
        }
        HandbookValstacksReadResult result;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            result = HandbookValstacksFormat.Read(stream, contextHash, partial);
        }
        catch (Exception ex)
        {
            if (once.First("valstacks-unavailable"))
            {
                logger.Notification("[EvenBetterHandbook] the recipe ingredient cache could not be read now and is kept ({0}); the meal recipes are matched in full.", ex.Message);
            }
            return null;
        }
        if (result.Success)
        {
            return result.Cache;
        }
        if (result.ShouldDelete)
        {
            TryDelete(path);
            if (once.First("valstacks-unreadable"))
            {
                logger.Notification("[EvenBetterHandbook] the recipe ingredient cache could not be used and was deleted ({0}); the meal recipes are matched in full.", result.Error);
            }
        }
        else if (once.First("valstacks-unavailable"))
        {
            logger.Notification("[EvenBetterHandbook] the recipe ingredient cache could not be read now and is kept ({0}); the meal recipes are matched in full.", result.Error);
        }
        return null;
    }

    // ---------- a running build ----------

    /// <summary>Whether a save of a running build waits or runs: the next one can wait, so slow disks get fewer of them.</summary>
    public bool IsSaving => Volatile.Read(ref saving) > 0;

    /// <summary>How many saves of pages and names in a row failed until now.</summary>
    public int FailedSaves => Volatile.Read(ref failedSaves);

    private int failedSaves;
    private readonly ConcurrentQueue<(long BuildId, IReadOnlyList<HandbookUnsavedPage> Pages)> notSaved = new();

    /// <summary>What a failed save (<see cref="BeginSavePages"/>) of a build did not get to disk, each once, to be saved again. Any thread.</summary>
    public bool TryTakeNotSaved(out long buildId, out IReadOnlyList<HandbookUnsavedPage> pages)
    {
        bool taken = notSaved.TryDequeue(out (long BuildId, IReadOnlyList<HandbookUnsavedPage> Pages) left);
        (buildId, pages) = taken ? left : (0, Array.Empty<HandbookUnsavedPage>());
        return taken;
    }

    /// <summary>
    /// Saves item pages and names a running build finished (any thread; everything else happens on a background thread, after every write
    /// queued before): those whose stack has a fingerprint and still the page code it was fingerprinted with, and that no cache has yet, as
    /// one new segment each for pages and names. Component names are left out, they belong to the end of the build. Contains its failures
    /// (logged once): what did not get to disk can be taken back (<see cref="TryTakeNotSaved"/>).
    /// </summary>
    public void BeginSavePages(HandbookStoreLoad load, IReadOnlyList<HandbookUnsavedPage> unsaved)
        => BeginSave(() =>
        {
            DateTime now = DateTime.UtcNow;
            var pages = new List<(HandbookUnsavedPage Page, HandbookShardEntry Entry)>();
            var names = new List<(HandbookUnsavedPage Page, HandbookShardEntry Entry)>();
            var built = new HashSet<string>(StringComparer.Ordinal);
            // From the last one: a page counts, not the name it had before.
            for (int i = unsaved.Count - 1; i >= 0; i--)
            {
                HandbookUnsavedPage page = unsaved[i];
                string code = page.Entry.Key;
                if ((uint)page.Index >= (uint)load.Stacks.PageCodes.Length || !string.Equals(load.Stacks.PageCodes[page.Index], code, StringComparison.Ordinal)
                    || !load.Stacks.IndexByCode.TryGetValue(code, out int owner) || owner != page.Index
                    || load.Stacks.Fingerprints[page.Index] is not { } fingerprint
                    || (load.Plan.TryGetDecision(code, out HandbookPageDecision decision) && decision.Action == HandbookReuseAction.Reuse)
                    || (page.NameOnly && load.Resumed.Names.ContainsKey(code)) || !built.Add(code))
                {
                    continue;
                }
                (page.NameOnly ? names : pages).Add((page, new HandbookShardEntry(page.Entry with { Components = "" }, fingerprint, false, now)));
            }
            try
            {
                lock (Gate)
                {
                    foreach ((HandbookPartialKind kind, List<(HandbookUnsavedPage Page, HandbookShardEntry Entry)> entries) in new[] { (HandbookPartialKind.Pages, pages), (HandbookPartialKind.Names, names) })
                    {
                        if (entries.Count == 0)
                        {
                            continue;
                        }
                        var watch = Stopwatch.StartNew();
                        int count = entries.Count;
                        WriteState(load.Directory, load.Context.Hash, HandbookBuildState.Unfinished);
                        string path = Path.Combine(load.Directory, HandbookPartialFormat.FileName(now, Interlocked.Increment(ref segments)));
                        WriteFile(path, stream => HandbookPartialFormat.Write(stream, load.Context.Hash, kind, entries.ConvertAll(e => e.Entry)));
                        entries.Clear();
                        logger.VerboseDebug("[EvenBetterHandbook] handbook cache (build {0}, running): {1} {2} saved, {3} KB in {4} ms.", load.Build, count,
                            kind == HandbookPartialKind.Names ? "names" : "item pages", new FileInfo(path).Length / 1024, watch.ElapsedMilliseconds);
                    }
                }
                Volatile.Write(ref failedSaves, 0);
            }
            catch (Exception)
            {
                Interlocked.Increment(ref failedSaves);
                notSaved.Enqueue((load.BuildId, pages.Concat(names).Select(p => p.Page).ToList()));
                throw;
            }
        });

    /// <summary>
    /// Saves the recipe ingredient matches a running build has so far, as made by <paramref name="make"/> on the writing thread, next to the
    /// finished cache <paramref name="fileName"/>. Recipes an unfinished build saved before and this one has not come to are kept
    /// (<see cref="HandbookResume.Merge"/>). Any thread. Contains its failures (logged once).
    /// </summary>
    public void BeginSaveMatches(string directory, ulong contextHash, string fileName, System.Func<HandbookValstacksCache> make)
        => BeginSave(() =>
        {
            var watch = Stopwatch.StartNew();
            HandbookValstacksCache matches = make();
            lock (Gate)
            {
                HandbookValstacksCache? before = ReadValstacks(directory, contextHash, fileName, partial: true);
                matches = HandbookResume.Merge(matches, before);
                if (HandbookValstacksCache.ContentEquals(matches, before))
                {
                    return;
                }
                WriteState(directory, contextHash, HandbookBuildState.Unfinished);
                string path = Path.Combine(directory, HandbookValstacksFormat.PartialFileName(fileName));
                WriteFile(path, stream => HandbookValstacksFormat.Write(stream, contextHash, matches, partial: true));
                logger.VerboseDebug("[EvenBetterHandbook] handbook cache (running build): the ingredients of {0} recipes saved ({1}), {2} KB in {3} ms.",
                    matches.Recipes.Count, Path.GetFileName(path), new FileInfo(path).Length / 1024, watch.ElapsedMilliseconds);
            }
        });

    private void BeginSave(Action save)
    {
        Interlocked.Increment(ref saving);
        Enqueue(() =>
        {
            try
            {
                save();
            }
            catch (Exception ex)
            {
                if (once.First("store-save-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] saving the results of the running handbook build failed (it is tried again while the build runs; what is not saved when the world is left is built again): {0}", ex);
                }
            }
            finally
            {
                Interlocked.Decrement(ref saving);
            }
        });
    }

    /// <summary>What the segments hold that the current pages can use; the segments that hold nothing of use are deleted.</summary>
    private static HandbookResumed Resume(string directory, List<HandbookShard> shards, List<(string File, HandbookPartialReadResult Segment)> saved,
        List<HandbookCurrentPage> pages)
    {
        if (saved.Count == 0)
        {
            return HandbookResumed.None;
        }
        IEnumerable<HandbookShardEntry> Of(HandbookPartialKind kind) => saved.Where(s => s.Segment.Kind == kind).SelectMany(s => s.Segment.Entries);
        HandbookResumed resumed = HandbookResume.Select(shards, Of(HandbookPartialKind.Pages), Of(HandbookPartialKind.Names), pages);
        List<string> useless = saved.Where(s => !s.Segment.Entries.Any(e => s.Segment.Kind == HandbookPartialKind.Names
            ? resumed.Names.ContainsKey(e.PageCode)
            : resumed.Pages.Contains(e.PageCode))).Select(s => s.File).ToList();
        if (useless.Count > 0)
        {
            lock (Gate)
            {
                DeleteFiles(directory, useless);
            }
        }
        return resumed;
    }

    /// <summary>
    /// Reads the segments of an unfinished build, oldest first (under <see cref="Gate"/>). After a complete build there is nothing to go on
    /// from: segments left behind (the game ended while they were being deleted) are deleted. Damaged ones too.
    /// </summary>
    private List<(string File, HandbookPartialReadResult Segment)> ReadSegments(string directory, ulong contextHash, HandbookBuildState state)
    {
        var read = new List<(string File, HandbookPartialReadResult Segment)>();
        List<string> names = SegmentFiles(directory);
        if (state == HandbookBuildState.Complete)
        {
            DeleteFiles(directory, names);
            return read;
        }
        foreach (string name in names)
        {
            string path = Path.Combine(directory, name);
            HandbookPartialReadResult result;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                result = HandbookPartialFormat.Read(stream, contextHash);
            }
            catch (Exception ex)
            {
                logger.VerboseDebug("[EvenBetterHandbook] the saved part {0} of an unfinished handbook build could not be read now and is kept: {1}", name, ex.Message);
                continue;
            }
            if (result.Success)
            {
                read.Add((name, result));
                continue;
            }
            if (result.ShouldDelete)
            {
                TryDelete(path);
            }
            if (once.First("segment-unreadable"))
            {
                logger.Notification("[EvenBetterHandbook] a saved part of an unfinished handbook build could not be used ({0}: {1}); its pages are built again.", name, result.Error);
            }
        }
        return read;
    }

    private static List<string> SegmentFiles(string directory)
        => System.IO.Directory.Exists(directory)
            ? System.IO.Directory.GetFiles(directory, "*" + HandbookPartialFormat.Extension).Select(f => Path.GetFileName(f)).OrderBy(f => f, StringComparer.Ordinal).ToList()
            : new List<string>();

    /// <summary>What is recorded of the last build in <paramref name="directory"/>; a record that is not there or not readable is unknown.</summary>
    private static HandbookBuildState ReadState(string directory, ulong contextHash)
    {
        string path = Path.Combine(directory, HandbookBuildStateFormat.FileName);
        try
        {
            return File.Exists(path) ? HandbookBuildStateFormat.Read(File.ReadAllBytes(path), contextHash) : HandbookBuildState.Unknown;
        }
        catch (Exception)
        {
            return HandbookBuildState.Unknown;
        }
    }

    /// <summary>Records <paramref name="state"/> unless it is recorded already. Throws on failure (under <see cref="Gate"/>).</summary>
    private static void WriteState(string directory, ulong contextHash, HandbookBuildState state)
    {
        if (ReadState(directory, contextHash) != state)
        {
            WriteFile(Path.Combine(directory, HandbookBuildStateFormat.FileName), stream => stream.Write(HandbookBuildStateFormat.Bytes(contextHash, state)));
        }
    }

    /// <summary>Writes a file so that it is there as a whole or as it was before (temp file, then replace). Throws on failure (the temp file is
    /// removed).</summary>
    private static void WriteFile(string path, Action<Stream> write)
    {
        string temp = path + ".tmp";
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// Writes the meal recipe ingredient matching cache of the context <paramref name="directory"/> / <paramref name="contextHash"/> on a
    /// background thread after every write queued before (temp file, then replace), then deletes what was saved of it while the build ran.
    /// <paramref name="cache"/> null: the file on disk is right as it is. Any thread. Contains its failures (logged once).
    /// </summary>
    public void BeginWriteValstacks(string directory, ulong contextHash, string fileName, HandbookValstacksCache? cache)
    {
        Enqueue(() =>
        {
            try
            {
                lock (Gate)
                {
                    string partial = Path.Combine(directory, HandbookValstacksFormat.PartialFileName(fileName));
                    if (cache is null)
                    {
                        TryDelete(partial);
                        return;
                    }
                    var watch = Stopwatch.StartNew();
                    string path = Path.Combine(directory, fileName);
                    WriteFile(path, stream => HandbookValstacksFormat.Write(stream, contextHash, cache));
                    TryDelete(partial);
                    logger.VerboseDebug("[EvenBetterHandbook] recipe ingredient cache {0} written: {1} recipes over {2} stack fingerprints, {3} KB in {4} ms.",
                        fileName, cache.Recipes.Count, cache.Universe.Count, new FileInfo(path).Length / 1024, watch.ElapsedMilliseconds);
                }
            }
            catch (Exception ex)
            {
                if (once.First("valstacks-write-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] writing the recipe ingredient cache failed (the next world load matches the meal recipes in full): {0}", ex);
                }
            }
        });
    }

    /// <summary>
    /// Reads the recipe component cache of a context directory (DES-0003 step 4; the component scan's thread, under <see cref="Gate"/>):
    /// null when there is none; a damaged file or one of another context / format is deleted (logged once), one that cannot be read now is
    /// kept (logged once). Never throws.
    /// </summary>
    public HandbookComponentRecipes? ReadComponents(string directory, ulong contextHash)
    {
        string path = Path.Combine(directory, HandbookComponentCacheFormat.FileName);
        try
        {
            lock (Gate)
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                HandbookComponentCacheReadResult result;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                {
                    result = HandbookComponentCacheFormat.Read(stream, contextHash);
                }
                if (result.Success)
                {
                    return result.Cache;
                }
                if (result.ShouldDelete)
                {
                    TryDelete(path);
                    if (once.First("components-cache-unreadable"))
                    {
                        logger.Notification("[EvenBetterHandbook] the recipe component cache could not be used and was deleted ({0}); the recipes are scanned in full.", result.Error);
                    }
                }
                else if (once.First("components-cache-unavailable"))
                {
                    logger.Notification("[EvenBetterHandbook] the recipe component cache could not be read now and is kept ({0}); the recipes are scanned in full.", result.Error);
                }
                return null;
            }
        }
        catch (Exception ex)
        {
            if (once.First("components-cache-unavailable"))
            {
                logger.Notification("[EvenBetterHandbook] the recipe component cache could not be read now and is kept ({0}); the recipes are scanned in full.", ex.Message);
            }
            return null;
        }
    }

    /// <summary>
    /// Writes the recipe component cache of the context <paramref name="directory"/> / <paramref name="contextHash"/> on a background thread
    /// after every write queued before (temp file, then replace). Contains its failures (logged once).
    /// </summary>
    public void BeginWriteComponents(string directory, ulong contextHash, HandbookComponentRecipes cache)
    {
        Enqueue(() =>
        {
            try
            {
                lock (Gate)
                {
                    var watch = Stopwatch.StartNew();
                    string path = Path.Combine(directory, HandbookComponentCacheFormat.FileName);
                    string temp = path + ".tmp";
                    try
                    {
                        System.IO.Directory.CreateDirectory(directory);
                        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                        {
                            HandbookComponentCacheFormat.Write(stream, contextHash, cache);
                            stream.Flush(flushToDisk: true);
                        }
                        File.Move(temp, path, overwrite: true);
                    }
                    catch (Exception)
                    {
                        TryDelete(temp);
                        throw;
                    }
                    logger.VerboseDebug("[EvenBetterHandbook] recipe component cache written: {0} recipes over {1} collectibles, {2} KB in {3} ms.",
                        cache.Recipes.Count, cache.CollectibleCount, new FileInfo(path).Length / 1024, watch.ElapsedMilliseconds);
                }
            }
            catch (Exception ex)
            {
                if (once.First("components-cache-write-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] writing the recipe component cache failed (the next world load scans the recipes in full): {0}", ex);
                }
            }
        });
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

    /// <summary>The last queued write (see <see cref="tail"/>).</summary>
    private static Task Tail
    {
        get
        {
            lock (TailGate)
            {
                return tail;
            }
        }
    }

    /// <summary>Queues <paramref name="work"/> after every write queued before (background; it must contain its failures).</summary>
    private static void Enqueue(Action work)
    {
        lock (TailGate)
        {
            tail = tail.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Waits for <paramref name="task"/> (a queued write: it contains its failures) or until cancelled; never throws. No time limit: the
    /// log says when the page index waits long because of it.</summary>
    private static void WaitQuietly(Task task, CancellationToken cancel)
    {
        try
        {
            task.Wait(cancel);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Plans every shard of <paramref name="load"/>'s context over the build's <paramref name="snapshot"/> (the index after the build reached
    /// "ready", plus what the builder knows of its pages) and writes the changed ones on a background thread, after every write queued
    /// before (temp file, then replace; empty shards are deleted). An item page gets its stack's fingerprint only when its real page was
    /// indexed this build (a page reduced to its name must not be reused); every other page is stored without one (preview only). Item
    /// pages made from their cached texts without the constructor (DES-0002 P3) were not described this build: a difference of their texts
    /// from the cached entry is a heal (the page was opened and its live text differed), any other difference a change of their other
    /// values; neither is a stale text. Real item pages the foreign pass removed are stored hidden (P3b); item pages whose code changed while
    /// they were built are not stored. A full rebuild (<see cref="HandbookWriteSnapshot.Full"/>) rewrites every shard. Logs one line with
    /// the counts and, at VerboseDebug, the page codes that came and went per owner.
    /// </summary>
    public void BeginWrite(HandbookStoreLoad load, HandbookWriteSnapshot snapshot)
    {
        Enqueue(() =>
        {
            try
            {
                lock (Gate)
                {
                    Write(load, snapshot);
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

    private void Write(HandbookStoreLoad load, HandbookWriteSnapshot snapshot)
    {
        var watch = Stopwatch.StartNew();
        DateTime now = DateTime.UtcNow;
        HandbookStackFingerprints prints = load.Stacks;
        var pages = new List<HandbookCurrentPage>(snapshot.Entries.Count + snapshot.HiddenItemPages.Count);
        var live = new Dictionary<string, HandbookEntry>(snapshot.Entries.Count, StringComparer.Ordinal);
        int unstable = 0;
        foreach (HandbookEntry entry in snapshot.Entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.Key))
            {
                continue;
            }
            if (snapshot.UnstableCodes.Contains(entry.Key))
            {
                // A page code that changes every load (see HandbookBuilder.CheckCodeStable): stored, it would be deactivated and replaced
                // by a new code at every load.
                unstable++;
                continue;
            }
            live[entry.Key] = entry;
            if (entry.IsItemPage && prints.IndexByCode.TryGetValue(entry.Key, out int index))
            {
                ulong? fingerprint = snapshot.RealItemPages.Contains(entry.Key) ? prints.Fingerprints[index] : null;
                pages.Add(new HandbookCurrentPage(entry.Key, prints.Owners[index] ?? "", fingerprint, Hidden: false));
            }
            else
            {
                pages.Add(new HandbookCurrentPage(entry.Key, entry.Domain ?? "", null, Hidden: false));
            }
        }
        // The real item pages another mod's page list patch removed: current, but kept out of the list and the index (hidden).
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string code, HandbookEntry entry) in snapshot.HiddenItemPages)
        {
            if (entry is null || live.ContainsKey(code) || snapshot.UnstableCodes.Contains(code)
                || !prints.IndexByCode.TryGetValue(code, out int index) || prints.Fingerprints[index] is not { } fingerprint)
            {
                continue;
            }
            live[code] = entry;
            hidden.Add(code);
            pages.Add(new HandbookCurrentPage(code, prints.Owners[index] ?? "", fingerprint, Hidden: true));
        }
        HandbookReusePlan plan = HandbookReusePlanner.Plan(load.PlannedShards, load.PresentOwners, pages, now);

        // The new entries per owner: every rebuilt page, and every reused page whose live entry differs from the cached one (the live
        // entry wins). A reused page built by the constructor that differs is a change the fingerprint did not see (stale); one made from
        // the cache without the constructor has the cached texts unless it was healed when opened (texts differ: a heal), else only its
        // other values (components, API values, creative tabs, flags) can differ (updated besides the text).
        var rebuilt = new Dictionary<string, List<HandbookShardEntry>>(StringComparer.Ordinal);
        int stale = 0;
        int constructedReused = 0;
        int factoryReused = 0;
        int factoryUpdated = 0;
        int healed = 0;
        int resumed = 0;
        foreach (HandbookPageDecision decision in plan.Pages)
        {
            if (!live.TryGetValue(decision.PageCode, out HandbookEntry? entry))
            {
                continue;
            }
            bool isHidden = hidden.Contains(decision.PageCode);
            if (decision.Action == HandbookReuseAction.Reuse && decision.Cached is { } cached)
            {
                bool factory = snapshot.FactoryItemPages.Contains(decision.PageCode);
                // Saved without what belongs to the end of a build: a difference besides the text is no news.
                bool fromUnfinished = load.Resumed.Pages.Contains(decision.PageCode);
                if (fromUnfinished)
                {
                    resumed++;
                }
                if (factory)
                {
                    factoryReused++;
                }
                else if (snapshot.RealItemPages.Contains(decision.PageCode))
                {
                    constructedReused++;
                }
                if (HandbookShardDiff.SameContent(cached.Entry, entry))
                {
                    continue;
                }
                if (factory && !SameTexts(cached.Entry, entry))
                {
                    healed++;
                }
                else if (factory && fromUnfinished)
                {
                }
                else if (factory)
                {
                    factoryUpdated++;
                    logger.VerboseDebug("[EvenBetterHandbook] handbook cache: the page {0} (made from the cache) has new values besides its text; the cached entry is updated.",
                        decision.PageCode);
                }
                else
                {
                    stale++;
                    logger.VerboseDebug("[EvenBetterHandbook] handbook cache: the page {0} changed although its fingerprint did not; the cached text is replaced.",
                        decision.PageCode);
                }
            }
            if (!rebuilt.TryGetValue(decision.Owner, out List<HandbookShardEntry>? list))
            {
                list = new List<HandbookShardEntry>();
                rebuilt[decision.Owner] = list;
            }
            list.Add(new HandbookShardEntry(entry, decision.Fingerprint, false, now, isHidden));
        }
        LogChurn(load, pages);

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
            // the entries say. A full rebuild rewrites every shard.
            if (!snapshot.Full && before is not null && extras.Count == 0 && HandbookShardDiff.SameShard(before, final))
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
        if (failed == 0)
        {
            // Every result is in the shards. In this order: a crash in between leaves segments nobody goes on from, not a cache that looks whole.
            try
            {
                WriteState(load.Directory, load.Context.Hash, HandbookBuildState.Complete);
                DeleteFiles(load.Directory, SegmentFiles(load.Directory));
            }
            catch (Exception ex)
            {
                logger.VerboseDebug("[EvenBetterHandbook] handbook cache: recording that the build is complete failed; its saved parts are checked and dropped at the next load: {0}", ex.Message);
            }
        }
        Touch(load.Directory);
        HandbookRebuildCounts rebuilds = HandbookShardChurn.CountRebuilds(plan, load.PlannedShards);
        logger.Notification("[EvenBetterHandbook] handbook cache (build {0}{1}): context {2} ({3} kept), {4} shards loaded ({5} entries); {6} pages reused ({7} item pages made without their constructor: {8} texts healed when opened, {9} updated besides the text; {10} built by the constructor, {11} of their texts stale; {12} hidden by other mods' page list patches; {30} saved by an unfinished build); {13} item pages rebuilt ({14} fingerprint miss, {15} new); {16} pages without fingerprint (recipes, guides, other mods' pages: stored for the preview only); {17} item pages with an unstable page code left out; {18} reactivated, {19} deactivated, {20} pruned; {21} shards written ({22:N0} KB), {23} unchanged, {24} deleted, {25} failed in {26} ms; fingerprints {27} ms ({28} stacks, {29} failed).",
            load.Build, snapshot.Full ? ", full rebuild" : "", load.Context.DirectoryName, load.ContextCount, load.Shards.Count, load.ShardEntryCount,
            plan.ReuseCount, factoryReused, healed, factoryUpdated, constructedReused, stale, plan.HiddenCount, rebuilds.ItemPages,
            rebuilds.FingerprintMiss, rebuilds.New, rebuilds.WithoutFingerprint, unstable, plan.ReactivatedCount, plan.DeactivatedCount,
            plan.PrunedCount, written, bytes / 1024, unchanged, deleted, failed, watch.ElapsedMilliseconds, prints.ElapsedMs, prints.Computed,
            prints.Failed, resumed);
    }

    /// <summary>Whether two entries hold the same search texts (title and body, ordinal; null counts as "").</summary>
    private static bool SameTexts(HandbookEntry a, HandbookEntry b)
        => string.Equals(a.Title ?? "", b.Title ?? "", StringComparison.Ordinal) && string.Equals(a.Body ?? "", b.Body ?? "", StringComparison.Ordinal);

    /// <summary>How many page codes per owner and list the churn lines name (VerboseDebug).</summary>
    private const int ChurnLogCap = 20;

    /// <summary>
    /// VerboseDebug, per owner: the page codes whose active cached entry this write deactivates and the page codes no loaded shard held
    /// (<see cref="HandbookShardChurn"/>), at most <see cref="ChurnLogCap"/> of each. A code that comes and goes every load forces its
    /// shard to be rewritten every load.
    /// </summary>
    private void LogChurn(HandbookStoreLoad load, List<HandbookCurrentPage> pages)
    {
        try
        {
            foreach (HandbookOwnerChurn churn in HandbookShardChurn.Compute(load.Shards, pages))
            {
                if (churn.Deactivated.Count > 0)
                {
                    logger.VerboseDebug("[EvenBetterHandbook] handbook cache (build {0}): {1}: {2} page codes deactivated since the loaded shards: {3}",
                        load.Build, churn.Owner, churn.Deactivated.Count, HandbookShardChurn.Summarize(churn.Deactivated, ChurnLogCap));
                }
                if (churn.Added.Count > 0)
                {
                    logger.VerboseDebug("[EvenBetterHandbook] handbook cache (build {0}): {1}: {2} page codes new since the loaded shards: {3}",
                        load.Build, churn.Owner, churn.Added.Count, HandbookShardChurn.Summarize(churn.Added, ChurnLogCap));
                }
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] handbook cache: listing the changed page codes failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Writes heals found after the build's cache write (or not written by it) into the shards of context <paramref name="contextHash"/>
    /// in <paramref name="directory"/> (DES-0002 P3b heal on open), on a background thread after every write queued before: per owner the
    /// shard is read, every active entry of a healed page with the heal's fingerprint gets the live texts (<see cref="HandbookShardHeal"/>),
    /// and the shard is written when anything changed. A shard that is missing or cannot be read is skipped (the page heals again when
    /// opened next time). Logs one VerboseDebug line.
    /// </summary>
    public void BeginHeal(string directory, ulong contextHash, IReadOnlyList<HandbookPageHeal> heals)
    {
        if (heals.Count == 0)
        {
            return;
        }
        Enqueue(() =>
        {
            try
            {
                lock (Gate)
                {
                    WriteHeals(directory, contextHash, heals);
                }
            }
            catch (Exception ex)
            {
                if (once.First("store-heal-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] writing healed page texts to the handbook cache failed (they heal again when opened): {0}", ex.Message);
                }
            }
        });
    }

    private void WriteHeals(string directory, ulong contextHash, IReadOnlyList<HandbookPageHeal> heals)
    {
        var watch = Stopwatch.StartNew();
        int applied = 0;
        int written = 0;
        int skipped = 0;
        var byOwner = new Dictionary<string, List<HandbookPageHeal>>(StringComparer.Ordinal);
        foreach (HandbookPageHeal heal in heals)
        {
            if (heal is null)
            {
                continue;
            }
            if (!byOwner.TryGetValue(heal.Owner ?? "", out List<HandbookPageHeal>? list))
            {
                list = new List<HandbookPageHeal>();
                byOwner[heal.Owner ?? ""] = list;
            }
            list.Add(heal);
        }
        foreach ((string owner, List<HandbookPageHeal> list) in byOwner)
        {
            string path = Path.Combine(directory, HandbookShardFormat.FileName(owner));
            if (!File.Exists(path))
            {
                skipped += list.Count;
                continue;
            }
            HandbookShardReadResult result;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            {
                result = HandbookShardFormat.Read(stream, contextHash, owner);
            }
            if (!result.Success)
            {
                skipped += list.Count;
                continue;
            }
            List<HandbookShardEntry>? healedEntries = HandbookShardHeal.Apply(result.Shard!.Entries, list, out int count);
            if (healedEntries is null)
            {
                continue;
            }
            WriteShard(path, contextHash, owner, healedEntries);
            applied += count;
            written++;
        }
        logger.VerboseDebug("[EvenBetterHandbook] handbook cache: {0} healed page texts, {1} written into {2} shards ({3} without a readable shard) in {4} ms.",
            heals.Count, applied, written, skipped, watch.ElapsedMilliseconds);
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
        WriteFile(path, stream => HandbookShardFormat.Write(stream, contextHash, owner, entries));
        return new FileInfo(path).Length;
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
