using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using EvenBetterHandbook.Vanilla;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// EvenBetterHandbook's own handbook build (it replaces vanilla's <c>GuiDialogHandbook.loadEntries</c> / <c>LoadPages_Async</c> /
/// <c>ModSystemSurvivalHandbook.onCreatePagesAsync</c>), progressive: the search fills in as the build goes. Stages
/// (<see cref="HandbookBuildPlan"/>), stepped every frame by <see cref="Step"/> within the frame budget on the MAIN thread:
/// <list type="number">
/// <item>Titles: the custom pages (already built by the session) with their full text, then every handbook stack by name as a
/// <see cref="StackStubPage"/>.</item>
/// <item>Recipes: vanilla's meal recipe pages (cooking recipes without <c>CooksInto</c>) and pie pages (<c>handbookpierecipes</c> via
/// <c>BlockPie.GetHandbookRecipes</c>), each with vanilla's <c>CreateCachedMealRecipeStacks</c>, on the main thread (they touch
/// <c>World.Rand</c> and the ObjectCache). Like vanilla (recipes, then item pages, one thread) they never run alongside item page
/// construction: the stage waits until a cancelled older build's worker / foreign pass has ended.</item>
/// <item>ItemPages: a background worker builds <c>new GuiHandbookItemStackPage(capi, stack)</c> per stack (vanilla built them on a
/// worker too) and publishes them through a concurrent queue; the main thread drains it, swaps each stub for its page and indexes
/// the full text.</item>
/// <item>ForeignPages (only when another mod patches vanilla's page list builder and the config allows it): the builder runs once on a
/// worker over our list (<see cref="ForeignPagePass"/>); the difference is applied on the main thread and the whole list is
/// re-indexed in the final order (Reindex). When the list itself is unchanged, the pages whose indexed values (text, category,
/// duplicate flag, weight, visibility; read before and after the pass) the patches changed in place are re-indexed (partial Reindex).</item>
/// </list>
/// Alongside the item pages (from the end of the recipe stage, never alongside the recipe stage's main-thread work), a background scan
/// builds the recipe component index (<see cref="HandbookComponentScan"/>); when it arrives, every entry indexed so far gets its
/// component names (<see cref="HandbookIndexer.EnqueuePatchComponents"/>) and every later entry carries them. It may outlast the page
/// build (status "components").
/// Each build's work is tagged with its build id: a rebuild cancels the running worker and drops stale results. At the end the
/// indexer deletes every entry older than the build's final generation and reaches the full-text milestone.
/// <para>
/// Public API contract 3: every entry carries the page's values from the API registrations and data attributes (search keywords, search
/// exclusion, domain override, custom categories, custom scope texts, ranking boost: <see cref="HandbookPageExtras"/>, computed in
/// <see cref="Entry"/> on the main thread). After the build (stage Done) the builder applies registrations that changed
/// (<see cref="ExtrasChanged"/>: the extras pass, patching only the entries whose values changed) and page refreshes
/// (<see cref="RefreshPages"/>), a frame's budget at a time. The recipe component sources (<c>RegisterComponentSource</c>) are read on the
/// main thread when the component scan starts and handed to it; a source registered or disposed once the scan has started makes the
/// builder scan again (<see cref="ComponentSourcesChanged"/>), quietly after the build (the status stays ready).
/// </para>
/// </summary>
internal sealed class HandbookBuilder : IDisposable
{
    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly HandbookConfig config;
    private readonly HandbookIndexer indexer;
    private readonly HandbookPages pages;
    private readonly ModSystemSurvivalHandbook system;
    private readonly Harmony harmony;
    private readonly HandbookBatcher<HandbookEntry> batcher;
    private readonly long budgetTicks;
    private readonly HandbookOnceLog once;
    private long batchGeneration;

    private ItemStack[] stacks = Array.Empty<ItemStack>();
    private int cursor;
    private long buildStartedMs;
    private int failures;

    // Recipes.
    private List<CookingRecipe>? mealRecipes;
    private CookingRecipe[]? pieRecipes;

    // Item pages.
    private sealed record Built(long BuildId, int Index, GuiHandbookPage? Page, Exception? Error);
    private readonly ConcurrentQueue<Built> builtQueue = new();
    private CancellationTokenSource? workerCancel;
    private long workerFinishedBuild;

    /// <summary>
    /// Background work still running (item page workers and foreign passes, also cancelled ones of an older build). The recipe stage
    /// waits for it: vanilla built recipe pages before item pages on one thread, and both touch <c>World.Rand</c> and the ObjectCache.
    /// </summary>
    private int backgroundWork;

    // Foreign pass.
    // The pass runs on a worker thread; what the index holds of the pages (HandbookPageState) is read before and after it on the main
    // thread, a frame's budget at a time, to find the pages it changed in place (text, category, duplicate flag, weight, visibility).
    private sealed record ForeignResult(long BuildId, List<GuiHandbookPage>? Result, Exception? Error);
    private GuiHandbookPage[] foreignBefore = Array.Empty<GuiHandbookPage>();
    private List<GuiHandbookPage> foreignOurs = new();
    private HandbookPageState?[]? foreignStatesBefore;
    private HandbookPageState?[]? foreignStatesAfter;
    private int foreignStateCursor;
    private bool foreignPassStarted;
    private ForeignResult? foreignAfter; // the pass's result (list unchanged) whose states after it are being read
    private readonly object foreignGate = new();
    private long foreignBuildId; // the build whose foreign pass may publish a result (under foreignGate)
    private ForeignResult? foreignResult; // under foreignGate
    private List<GuiHandbookPage> reindexList = new();
    private List<int>? reindexOrders; // the order of each reindexList page (partial re-index); null: the list position (full re-index)

    /// <summary>
    /// What the index holds of each custom page (by reference), as last indexed: <see cref="RefreshCustomPages"/> re-reads the custom
    /// pages and re-indexes the ones that differ.
    /// </summary>
    private readonly Dictionary<GuiHandbookPage, HandbookPageState> customStates = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Item pages indexed with their cached full text (<see cref="ApplyStore"/>) whose live entry has not been indexed yet in this build,
    /// by page code. Whatever is left when the build finishes (the live page could not be built or read) loses its stale cached text.
    /// </summary>
    private readonly Dictionary<string, HandbookEntry> pendingCached = new(StringComparer.Ordinal);

    /// <summary>
    /// The cached stubs <see cref="ApplyStore"/> made whose entries <see cref="StepCachedStubs"/> has not queued yet (from
    /// <see cref="cachedStubsCursor"/> on). While any is left the build's stages wait, so no live entry can be queued before (and then
    /// be overwritten by) a cached one.
    /// </summary>
    private readonly List<(StackStubPage Stub, HandbookCachedStack Cached)> cachedStubs = new();
    private int cachedStubsCursor;

    // The handbook cache (HandbookShardStore) of the current build: the load (fingerprints, shards, reuse plan) once it arrived, whether
    // one is still expected (the item pages wait for it, at most StoreWaitLimitMs), and the page codes whose real item page was indexed.
    private HandbookStoreLoad? storeLoad;
    private bool storePending;
    private readonly HashSet<string> realItemPages = new(StringComparer.Ordinal);

    /// <summary>How long the item pages wait for the cache load (fingerprints) after the build started (ms).</summary>
    private const long StoreWaitLimitMs = 30_000;

    // Recipe component index.
    private sealed record ComponentResult(HandbookComponentScan Scan, long BuildId, HandbookComponentIndex? Index, string Summary, long ElapsedMs,
        Exception? Error);
    private HandbookComponentIndex? components;
    // componentScan (the current scan) and componentResult are written under componentGate: a scan thread publishes its result only while
    // it is still the current scan, so a cancelled scan finishing late can never overwrite or stand in for the next scan's slot.
    private readonly object componentGate = new();
    private HandbookComponentScan? componentScan;
    private CancellationTokenSource? componentsCancel;
    private ComponentResult? componentResult;

    private volatile bool disposed;

    // Public API registrations (contract 3): the values they give each page (HandbookPageExtras) and the refreshes they ask for.
    private readonly HandbookPageExtras extras;
    // Nothing of the current build is indexed yet: a registration changing now needs no refresh (every entry will read it).
    private bool nothingIndexed;
    // A registration that may affect any page changed: every page's extras are computed again once the build is done (the extras pass).
    private bool extrasAll;
    // Pages whose fixed keywords changed: their extras are computed again once the build is done.
    private readonly HashSet<string> extrasCodes = new(StringComparer.Ordinal);
    // Pages RefreshPages asked for while the build ran: re-indexed once it is done.
    private readonly HashSet<string> refreshCodes = new(StringComparer.Ordinal);
    private List<GuiHandbookPage>? extrasList;
    private Dictionary<string, HandbookEntryExtras>? extrasPatch;
    private int extrasCursor;
    // The component scan of the current build has started (the recipe component sources are read then): a source changing later needs a
    // new scan (componentsRescan), started by the next Step.
    private bool componentsStarted;
    private bool componentsRescan;

    public HandbookBuilder(ICoreClientAPI capi, ILogger logger, HandbookConfig config, HandbookIndexer indexer, HandbookPages pages,
        ModSystemSurvivalHandbook system, Harmony harmony, HandbookOnceLog once)
    {
        this.capi = capi;
        this.logger = logger;
        this.config = config;
        this.indexer = indexer;
        this.pages = pages;
        this.system = system;
        this.harmony = harmony;
        this.once = once;
        extras = new HandbookPageExtras(capi, logger, once, pages.Domains);
        budgetTicks = (long)(config.FrameBudgetMs * Stopwatch.Frequency / 1000.0);
        batcher = new HandbookBatcher<HandbookEntry>(config.IndexBatchSize, batch => indexer.Enqueue(batch, batchGeneration));
    }

    public HandbookBuildPlan Plan { get; } = new();

    /// <summary>Increments whenever the build moved on (stage, progress, pages).</summary>
    public int Revision { get; private set; }

    /// <summary>The number of handbook stacks of the current build.</summary>
    public int StackCount => stacks.Length;

    /// <summary>Milliseconds since the current build started (game clock).</summary>
    public long SinceBuildStartMs => capi.ElapsedMilliseconds - buildStartedMs;

    /// <summary>
    /// The reuse plan of the current build (DES-0002): per stack page code reuse (its cached entry's fingerprint matches) or rebuild,
    /// from the handbook cache load (<see cref="ApplyStore"/>); null until it arrived, or without the cache (config
    /// <c>UseIndexCache</c> off, the load failed). Only the stack pages are planned here; the other pages are planned when the cache is
    /// written. In P2 it only decides the preview: every item page is still built for real.
    /// </summary>
    public HandbookReusePlan? ReusePlan { get; private set; }

    /// <summary>The decision for the page of stack <paramref name="index"/> (<see cref="ReusePlan"/>), when the plan has one.</summary>
    public bool TryGetStackDecision(int index, out HandbookPageDecision decision)
    {
        decision = default;
        return reuseStacks is { } prints && (uint)index < (uint)prints.PageCodes.Length && prints.PageCodes[index] is { } code
            && prints.IndexByCode.TryGetValue(code, out int last) && last == index && ReusePlan is { } plan
            && plan.TryGetDecision(code, out decision);
    }

    /// <summary>The page codes and fingerprints of the current build's stacks (with <see cref="ReusePlan"/>).</summary>
    private HandbookStackFingerprints? reuseStacks;

    /// <summary>The handbook cache load of the current build (fingerprints, shards), once applied; dropped once the cache is written.</summary>
    public HandbookStoreLoad? StoreLoad => storeLoad;

    /// <summary>Whether a handbook cache load is expected for the current build and has not arrived (the item pages wait for it).</summary>
    public bool StorePending => storePending;

    /// <summary>A handbook cache load was started for the current build: its item pages wait for it (main thread).</summary>
    public void ExpectStore() => storePending = !disposed;

    /// <summary>The handbook cache load of the current build ended without a result: nothing to wait for (main thread).</summary>
    public void StoreMissed() => storePending = false;

    /// <summary>The cache load was handed to the cache writer: drops it (its shards are large); the plan stays for the build.</summary>
    public void ReleaseStoreLoad() => storeLoad = null;

    /// <summary>The page codes whose real item page was indexed in the current build (a snapshot for the cache writer).</summary>
    public HashSet<string> RealItemPagesSnapshot() => new(realItemPages, StringComparer.Ordinal);

    /// <summary>
    /// Takes the handbook cache load of the current build (main thread; dropped when another build runs by now): records its reuse plan
    /// (<see cref="ReusePlan"/>) and, for the first build (<see cref="HandbookStoreLoad.Preview"/>) still before the end of its item
    /// pages, shows the cached entries while the build runs: every stack page the plan reuses (fingerprint unchanged) whose slot is still
    /// empty gets a cheap stub (<see cref="HandbookPages.AddCachedStub"/>) and, like an item whose stub the titles pass made already, its
    /// cached full-text entry with this build's generation (the titles pass then leaves it alone; the item page worker replaces it with
    /// the live text); those entries are queued by <see cref="StepCachedStubs"/> within the frame budget over the next frames (their API
    /// values are consumer callbacks, and their order is this build's), and the build's stages wait for it.
    /// Active cached entries of pages that are not stack pages of this build (recipe and mod pages) go in with generation 0: hidden until
    /// their live page exists (the search only lists pages that exist), replaced by the live entry, and deleted when the build finishes if
    /// no live page came. Inactive entries and stack pages the plan rebuilds are never shown. Live pages (custom pages, item pages already
    /// built) keep their own entries. Returns whether cached entries were shown.
    /// </summary>
    public bool ApplyStore(HandbookStoreLoad load)
    {
        if (disposed || load.BuildId != Plan.BuildId || !ReferenceEquals(load.StackArray, stacks))
        {
            return false;
        }
        storeLoad = load;
        storePending = false;
        ReusePlan = load.Plan;
        reuseStacks = load.Stacks;
        Revision++;
        if (!load.Preview || Plan.Stage is not (HandbookBuildStage.Titles or HandbookBuildStage.Recipes or HandbookBuildStage.ItemPages))
        {
            return false;
        }
        long started = Stopwatch.GetTimestamp();
        HandbookStackFingerprints prints = load.Stacks;
        var reused = new List<HandbookCachedStack>(load.Plan.ReuseCount);
        for (int i = 0; i < stacks.Length; i++)
        {
            if (prints.PageCodes[i] is { } code && prints.IndexByCode[code] == i && load.Plan.TryGetDecision(code, out HandbookPageDecision decision)
                && decision.Action == HandbookReuseAction.Reuse && decision.Cached is { } cachedEntry)
            {
                reused.Add(new HandbookCachedStack(i, stacks[i], cachedEntry.Entry));
            }
        }
        var hiddenCodes = new HashSet<string>(StringComparer.Ordinal);
        var others = new List<HandbookEntry>();
        foreach (HandbookShard shard in load.Shards)
        {
            foreach (HandbookShardEntry cached in shard.Entries)
            {
                if (!cached.Inactive && !prints.IndexByCode.ContainsKey(cached.PageCode) && hiddenCodes.Add(cached.PageCode))
                {
                    others.Add(cached.Entry);
                }
            }
        }
        if ((reused.Count == 0 && others.Count == 0) || !Plan.MarkFromCache())
        {
            return false;
        }
        // Entries queued before must not land after (and overwrite) the cached full text.
        batcher.Flush();
        cachedStubs.Clear();
        cachedStubsCursor = 0;
        int skipped = 0;
        foreach (HandbookCachedStack cached in reused)
        {
            HandbookEntry entry = cached.Entry;
            StackStubPage? stub = pages.AddCachedStub(cached.Index, cached.Stack, entry.Key, entry.IsDuplicate, entry.SearchWeight - 1f);
            if (stub is null || !ReferenceEquals(pages.Get(entry.Key), stub))
            {
                skipped++;
                continue;
            }
            // The cached API values (keywords, exclusion, domain, categories, scopes, boost) may be stale: they come from this session's
            // registrations and attributes, i.e. consumer callbacks, so they are read by StepCachedStubs within the frame budget, which
            // also queues the entries (the build's stages wait for it).
            cachedStubs.Add((stub, cached));
        }
        var hidden = new List<HandbookEntry>(others.Count);
        foreach (HandbookEntry entry in others)
        {
            if (!pages.Knows(entry.Key))
            {
                hidden.Add(entry);
            }
        }
        nothingIndexed = false;
        int size = Math.Max(1, batcher.Size);
        for (int i = 0; i < hidden.Count; i += size)
        {
            indexer.Enqueue(hidden.GetRange(i, Math.Min(size, hidden.Count - i)), 0);
        }
        long applyMs = (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
        logger.Notification("[EvenBetterHandbook] handbook cache loaded: {0} item pages unchanged (searchable over the next frames, {1} rebuilt from scratch) and {2} other pages ({3} live already), fingerprints in {4} ms, shards read in {5} ms, applied in {6} ms, {7} ms after build {8} started.",
            cachedStubs.Count, load.Plan.RebuildCount, hidden.Count, skipped + (others.Count - hidden.Count), load.Stacks.ElapsedMs, load.ReadMs, applyMs,
            SinceBuildStartMs, Plan.Builds);
        HandbookLoadTimings.SetCache(HandbookLoadTimings.CacheWarm);
        HandbookLoadTimings.Metric(Plan.Builds, "cacheApplied", SinceBuildStartMs, cachedStubs.Count + hidden.Count);
        Revision++;
        return true;
    }

    /// <summary>
    /// Indexes the item pages <see cref="ApplyStore"/> gave a cached stub, a frame's budget at a time: each one's API values
    /// (<see cref="HandbookPageExtras"/>, consumer callbacks) applied to its cached full-text entry, queued with this build's generation.
    /// A stub that is no longer the page of its code (built or replaced meanwhile) is skipped: its live entry must not be overwritten.
    /// Returns whether every stub is done. Main thread.
    /// </summary>
    private bool StepCachedStubs(long deadline)
    {
        var batch = new List<HandbookEntry>();
        int size = Math.Max(1, batcher.Size);
        bool queued = false;
        while (cachedStubsCursor < cachedStubs.Count)
        {
            (StackStubPage stub, HandbookCachedStack cached) = cachedStubs[cachedStubsCursor++];
            HandbookEntry entry = cached.Entry;
            if (ReferenceEquals(pages.Get(entry.Key), stub))
            {
                HandbookEntry placed = extras.For(stub, entry.Key, cached.Stack).ApplyTo(entry with { Order = HandbookOrder.Stack(cached.Index) });
                batch.Add(placed);
                pendingCached[placed.Key] = placed;
                if (batch.Count >= size)
                {
                    indexer.Enqueue(batch, Plan.Generation);
                    batch = new List<HandbookEntry>();
                    queued = true;
                }
            }
            if (Stopwatch.GetTimestamp() > deadline)
            {
                break;
            }
        }
        if (batch.Count > 0)
        {
            indexer.Enqueue(batch, Plan.Generation);
            queued = true;
        }
        if (queued)
        {
            Revision++;
        }
        if (cachedStubsCursor < cachedStubs.Count)
        {
            return false;
        }
        // Load timings: every cached item page entry is queued (searchable once the indexer catches up).
        HandbookLoadTimings.Metric(Plan.Builds, "cacheQueued", SinceBuildStartMs, cachedStubs.Count);
        cachedStubs.Clear();
        cachedStubsCursor = 0;
        return true;
    }

    /// <summary>
    /// Starts a (re)build over <paramref name="customPages"/> (built and raised through <c>OnInitCustomPages</c> by the session) and
    /// the handbook <paramref name="allStacks"/>. A running build is abandoned (its worker cancelled, its results dropped). Main thread.
    /// </summary>
    public void StartBuild(IReadOnlyList<GuiHandbookPage> customPages, ItemStack[] allStacks)
    {
        CancelWorker();
        CancelComponents();
        components = null;
        componentsStarted = false;
        componentsRescan = false;
        batcher.Clear();
        Plan.OnBuild();
        stacks = allStacks ?? Array.Empty<ItemStack>();
        pages.BeginBuild(customPages, stacks.Length);
        cursor = -customPages.Count; // negative: custom pages first, then stacks from 0
        mealRecipes = null;
        pieRecipes = null;
        lock (foreignGate)
        {
            foreignResult = null;
            foreignBuildId = 0;
        }
        pendingCached.Clear();
        cachedStubs.Clear();
        cachedStubsCursor = 0;
        storeLoad = null;
        storePending = false;
        ReusePlan = null;
        reuseStacks = null;
        realItemPages.Clear();
        ClearForeignStates();
        foreignPassStarted = false;
        reindexList = new List<GuiHandbookPage>();
        reindexOrders = null;
        customStates.Clear();
        // A full build reads every registration and attribute again.
        extras.Reset();
        nothingIndexed = true;
        extrasAll = false;
        extrasCodes.Clear();
        refreshCodes.Clear();
        extrasList = null;
        extrasPatch = null;
        extrasCursor = 0;
        buildStartedMs = capi.ElapsedMilliseconds;
        Plan.SetProgress(0, customPages.Count + stacks.Length);
        Revision++;
        logger.VerboseDebug("[EvenBetterHandbook] build {0} started: {1} custom pages, {2} handbook stacks.", Plan.Builds, customPages.Count, stacks.Length);
    }

    /// <summary>One frame of work within the frame budget. Main thread. Contains its failures (the build is settled, logged).</summary>
    public void Step()
    {
        if (disposed)
        {
            return;
        }
        if (componentsRescan)
        {
            RescanComponents();
        }
        if (Plan.ComponentsPending || componentScan is not null)
        {
            StepComponents();
        }
        if (!Plan.IsBuilding)
        {
            if (Plan.Stage == HandbookBuildStage.Done)
            {
                StepAfterBuild();
            }
            return;
        }
        try
        {
            long deadline = Stopwatch.GetTimestamp() + budgetTicks;
            // The handbook cache's stubs first (ApplyStore): their entries must be queued before any live entry of this build.
            if (cachedStubsCursor < cachedStubs.Count && !StepCachedStubs(deadline))
            {
                return;
            }
            switch (Plan.Stage)
            {
                case HandbookBuildStage.Titles:
                    StepTitles(deadline);
                    break;
                case HandbookBuildStage.Recipes:
                    StepRecipes(deadline);
                    break;
                case HandbookBuildStage.ItemPages:
                    StepItemPages(deadline);
                    break;
                case HandbookBuildStage.ForeignPages:
                    StepForeign(deadline);
                    break;
                case HandbookBuildStage.Reindex:
                    StepReindex(deadline);
                    break;
            }
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] building the handbook failed; the search keeps what it has (build {0}): {1}", Plan.Builds, ex);
            CancelWorker();
            CancelComponents();
            Plan.ComponentsFinished();
            batcher.Clear();
            cachedStubs.Clear();
            cachedStubsCursor = 0;
            Plan.Settle();
            indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady);
            Revision++;
        }
    }

    // ---------- titles ----------

    private void StepTitles(long deadline)
    {
        batchGeneration = Plan.Generation;
        IReadOnlyList<GuiHandbookPage> custom = pages.CustomPages;
        while (cursor < 0)
        {
            int index = custom.Count + cursor;
            cursor++;
            if (Entry(custom[index], HandbookOrder.Custom(index)) is { } entry)
            {
                batcher.Add(entry);
                customStates[custom[index]] = HandbookPageState.Of(entry);
            }
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Progress(custom.Count + cursor);
                return;
            }
        }
        while (cursor < stacks.Length)
        {
            int index = cursor++;
            ItemStack stack = stacks[index];
            if (stack?.Collectible is not null)
            {
                try
                {
                    // A stub from the index cache is indexed with its cached full text already; and a page that does not own its code
                    // (a later stack with the same page code was registered from the cache) must not replace that entry with a name.
                    if (pages.AddStub(index, stack) is { } page && page is not StackStubPage { FromCache: true }
                        && ReferenceEquals(pages.Get(page.PageCode), page) && Entry(page, HandbookOrder.Stack(index)) is { } entry)
                    {
                        batcher.Add(entry);
                    }
                }
                catch (Exception ex)
                {
                    LogFailure("the stack " + stack.Collectible.Code, ex);
                }
            }
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Progress(custom.Count + cursor);
                return;
            }
        }
        batcher.Flush();
        indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady);
        logger.Notification("[EvenBetterHandbook] {0} page names indexed in {1} ms (build {2}); recipes and item pages follow.",
            custom.Count + stacks.Length, SinceBuildStartMs, Plan.Builds);
        HandbookLoadTimings.Metric(Plan.Builds, "names", SinceBuildStartMs, custom.Count + stacks.Length);
        Plan.TitlesDone();
        cursor = 0;
        Revision++;
    }

    // ---------- recipes ----------

    private void StepRecipes(long deadline)
    {
        if (Volatile.Read(ref backgroundWork) > 0)
        {
            // An older build's item page worker or foreign pass is still finishing (cancelled): recipe pages are never made alongside.
            return;
        }
        batchGeneration = Plan.Generation;
        if (mealRecipes is null)
        {
            mealRecipes = new List<CookingRecipe>();
            try
            {
                foreach (CookingRecipe recipe in capi.GetCookingRecipes() ?? new List<CookingRecipe>())
                {
                    if (recipe is not null && recipe.CooksInto == null)
                    {
                        mealRecipes.Add(recipe);
                    }
                }
            }
            catch (Exception ex)
            {
                LogFailure("the cooking recipes", ex);
            }
            cursor = 0;
        }
        while (cursor < mealRecipes.Count)
        {
            if (capi.IsShuttingDown)
            {
                return;
            }
            CookingRecipe recipe = mealRecipes[cursor++];
            AddRecipe(recipe, pie: false);
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Progress(cursor, mealRecipes.Count);
                return;
            }
        }
        if (pieRecipes is null)
        {
            try
            {
                pieRecipes = ObjectCacheUtil.GetOrCreate(capi, VanillaHandbook.PieRecipesKey,
                    () => BlockPie.GetHandbookRecipes(capi, VanillaHandbook.AllStacks(capi) ?? stacks).ToArray()) ?? Array.Empty<CookingRecipe>();
            }
            catch (Exception ex)
            {
                LogFailure("the pie recipes", ex);
                pieRecipes = Array.Empty<CookingRecipe>();
            }
            // The pie recipes take a frame of their own.
            return;
        }
        int pieCursor = cursor - mealRecipes.Count;
        while (pieCursor < pieRecipes.Length)
        {
            if (capi.IsShuttingDown)
            {
                return;
            }
            CookingRecipe recipe = pieRecipes[pieCursor++];
            cursor++;
            AddRecipe(recipe, pie: true);
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Progress(cursor, mealRecipes.Count + pieRecipes.Length);
                return;
            }
        }
        if (storePending)
        {
            // The item pages wait for the handbook cache load (the stacks' fingerprints, read on another thread while no item page is
            // built: a page's description may write its stack's attributes), at most StoreWaitLimitMs. P3: the reuse plan decides which
            // item pages are built at all.
            if (SinceBuildStartMs < StoreWaitLimitMs)
            {
                return;
            }
            storePending = false;
            if (once.First("store-wait-timeout"))
            {
                logger.Notification("[EvenBetterHandbook] the handbook cache was not loaded {0} s after build {1} started; the item pages are built without waiting for it.",
                    StoreWaitLimitMs / 1000, Plan.Builds);
            }
        }
        batcher.Flush();
        Plan.RecipesDone();
        StartWorker();
        StartComponents();
        Revision++;
    }

    private void AddRecipe(CookingRecipe? recipe, bool pie)
    {
        if (recipe is null)
        {
            return;
        }
        try
        {
            // Vanilla onCreatePagesAsync: the page first, then the ingredient cache.
            GuiHandbookMealRecipePage page = pie
                ? new GuiHandbookMealRecipePage(capi, recipe, 6, isPie: true) { Visible = true }
                : new GuiHandbookMealRecipePage(capi, recipe) { Visible = true };
            VanillaHandbook.CreateCachedMealRecipeStacks(system, recipe);
            int order = pages.AddRecipe(page);
            if (Entry(page, order) is { } entry)
            {
                batcher.Add(entry);
            }
        }
        catch (Exception ex)
        {
            LogFailure((pie ? "the pie recipe " : "the meal recipe ") + recipe.Code, ex);
        }
    }

    // ---------- item pages ----------

    private void StartWorker()
    {
        CancelWorker();
        var cancel = new CancellationTokenSource();
        workerCancel = cancel;
        long buildId = Plan.BuildId;
        ItemStack[] list = stacks;
        Plan.SetProgress(0, list.Length);
        var thread = new Thread(() => BuildItemPages(buildId, list, cancel.Token))
        {
            IsBackground = true,
            Name = "EvenBetterHandbook pages",
            Priority = ThreadPriority.BelowNormal,
        };
        Interlocked.Increment(ref backgroundWork);
        try
        {
            thread.Start();
        }
        catch (Exception)
        {
            Interlocked.Decrement(ref backgroundWork);
            throw;
        }
    }

    /// <summary>Background thread: vanilla's item page constructor per stack, published in order.</summary>
    private void BuildItemPages(long buildId, ItemStack[] list, CancellationToken cancel)
    {
        try
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (cancel.IsCancellationRequested || capi.IsShuttingDown)
                {
                    return;
                }
                ItemStack stack = list[i];
                if (stack?.Collectible is null)
                {
                    builtQueue.Enqueue(new Built(buildId, i, null, null));
                    continue;
                }
                GuiHandbookItemStackPage page;
                try
                {
                    page = new GuiHandbookItemStackPage(capi, stack) { Visible = true };
                }
                catch (Exception ex)
                {
                    builtQueue.Enqueue(new Built(buildId, i, null, ex));
                    continue;
                }
                if (cancel.IsCancellationRequested)
                {
                    // Nobody takes it any more (rebuild or disposed). Never drawn, so no texture: disposing it off the main thread is safe.
                    DisposeQuietly(page);
                    return;
                }
                builtQueue.Enqueue(new Built(buildId, i, page, null));
            }
        }
        catch (Exception ex)
        {
            builtQueue.Enqueue(new Built(buildId, -1, null, ex));
        }
        finally
        {
            Interlocked.Decrement(ref backgroundWork);
            if (disposed)
            {
                // Dispose may have drained the queue before this worker's last page arrived: drain again (pages never drawn, see above).
                DrainBuilt();
            }
            // Only ever forward: a cancelled older worker finishing late must not mark a newer build's worker as done.
            long seen = Interlocked.Read(ref workerFinishedBuild);
            while (buildId > seen)
            {
                long previous = Interlocked.CompareExchange(ref workerFinishedBuild, buildId, seen);
                if (previous == seen)
                {
                    break;
                }
                seen = previous;
            }
        }
    }

    private void StepItemPages(long deadline)
    {
        batchGeneration = Plan.Generation;
        long buildId = Plan.BuildId;
        int done = Plan.Done;
        while (builtQueue.TryDequeue(out Built? built))
        {
            if (built.BuildId != buildId)
            {
                built.Page?.Dispose();
                continue;
            }
            done++;
            if (built.Page is { } page)
            {
                GuiHandbookPage kept = pages.SetItemPage(built.Index, page);
                if (Entry(kept, HandbookOrder.Stack(built.Index)) is { } entry)
                {
                    // Until the component index arrives, a page from the index cache keeps its cached component names.
                    if (components is null && pendingCached.TryGetValue(entry.Key, out HandbookEntry? cached) && cached.Components.Length > 0)
                    {
                        entry = entry with { Components = cached.Components };
                    }
                    batcher.Add(entry);
                    pendingCached.Remove(entry.Key);
                    if (kept is GuiHandbookItemStackPage)
                    {
                        // Its live text is indexed: the cache may store it with its stack's fingerprint.
                        realItemPages.Add(entry.Key);
                    }
                }
            }
            else if (built.Error is { } error)
            {
                LogFailure(built.Index >= 0 && built.Index < stacks.Length ? "the item page of " + stacks[built.Index]?.Collectible?.Code : "the item pages", error);
            }
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Plan.SetProgress(done, stacks.Length);
                Revision++;
                return;
            }
        }
        Plan.SetProgress(done, stacks.Length);
        if (Interlocked.Read(ref workerFinishedBuild) != buildId || !builtQueue.IsEmpty)
        {
            Revision++;
            return;
        }
        batcher.Flush();
        logger.Notification("[EvenBetterHandbook] {0} item pages built and indexed, {1} ms after build {2} started.",
            stacks.Length, SinceBuildStartMs, Plan.Builds);
        HandbookLoadTimings.Metric(Plan.Builds, "itemPages", SinceBuildStartMs, stacks.Length);
        bool foreign = ForeignPassWanted();
        Plan.ItemPagesDone(foreign);
        if (foreign)
        {
            StartForeign();
        }
        else
        {
            Finish();
        }
        Revision++;
    }

    // ---------- recipe component index ----------

    /// <summary>
    /// Starts the background scan of the recipe registries for the current build (counted as background work: a newer build's recipe
    /// stage waits for it like for the item page worker). Main thread, at the end of the recipe stage.
    /// </summary>
    private void StartComponents()
    {
        CancelComponents();
        componentsStarted = true;
        componentsRescan = false;
        var cancel = new CancellationTokenSource();
        componentsCancel = cancel;
        long buildId = Plan.BuildId;
        ItemStack[] list = stacks;
        CookingRecipe[] meals = (mealRecipes ?? new List<CookingRecipe>()).ToArray();
        CookingRecipe[] pies = (CookingRecipe[]?)pieRecipes?.Clone() ?? Array.Empty<CookingRecipe>();
        // Other mods' recipe component sources: asked here, on the main thread; the scan maps the stacks (its own copies) to pages.
        List<HandbookComponentScan.SourceRecipe> sourced = ReadComponentSources();
        var scan = new HandbookComponentScan(capi, logger, once, cancel.Token);
        lock (componentGate)
        {
            componentScan = scan;
            componentResult = null;
        }
        // A rescan after the page build is quiet: the status stays ready (Plan.ComponentsStarted refuses outside a build).
        Plan.ComponentsStarted();
        var thread = new Thread(() => ScanComponents(buildId, scan, list, meals, pies, sourced))
        {
            IsBackground = true,
            Name = "EvenBetterHandbook components",
            Priority = ThreadPriority.BelowNormal,
        };
        Interlocked.Increment(ref backgroundWork);
        try
        {
            thread.Start();
        }
        catch (Exception)
        {
            Interlocked.Decrement(ref backgroundWork);
            lock (componentGate)
            {
                componentScan = null;
            }
            Plan.ComponentsFinished();
            throw;
        }
    }

    /// <summary>
    /// Background thread: the component scan; publishes its result for the build <paramref name="buildId"/>, but only while
    /// <paramref name="scan"/> is still the current scan (a cancelled or replaced scan drops its result).
    /// </summary>
    private void ScanComponents(long buildId, HandbookComponentScan scan, ItemStack[] list, CookingRecipe[] meals, CookingRecipe[] pies,
        List<HandbookComponentScan.SourceRecipe> sourced)
    {
        long started = Stopwatch.GetTimestamp();
        ComponentResult result;
        try
        {
            HandbookComponentIndex? built = scan.Run(list, meals, pies, sourced);
            result = new ComponentResult(scan, buildId, built, scan.Summary, (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency,
                null);
        }
        catch (Exception ex)
        {
            result = new ComponentResult(scan, buildId, null, scan.Summary, 0, ex);
        }
        finally
        {
            Interlocked.Decrement(ref backgroundWork);
        }
        lock (componentGate)
        {
            if (ReferenceEquals(componentScan, scan))
            {
                componentResult = result;
            }
        }
    }

    /// <summary>
    /// While the current build's component index is pending (any stage, also after the page build finished): follows its progress and,
    /// when it arrived, makes it the build's index (later entries carry their names) and queues the names of every entry indexed so far.
    /// Main thread.
    /// </summary>
    private void StepComponents()
    {
        try
        {
            // Progress only moves the status (the session's status revision follows it); Revision moves when the index is applied.
            if (componentScan is { } scan && (scan.Done != Plan.ComponentsDone || scan.Total != Plan.ComponentsTotal))
            {
                Plan.SetComponentsProgress(scan.Done, scan.Total);
            }
            ComponentResult? result;
            lock (componentGate)
            {
                result = componentResult;
                if (result is null)
                {
                    return;
                }
                componentResult = null;
                if (!ReferenceEquals(result.Scan, componentScan) || result.BuildId != Plan.BuildId)
                {
                    return;
                }
                componentScan = null;
            }
            Plan.ComponentsFinished();
            Revision++;
            if (result.Index is not { } built)
            {
                if (result.Error is { } error)
                {
                    logger.Warning("[EvenBetterHandbook] the recipe component index could not be built; component search finds nothing this build: {0}", error);
                }
                return;
            }
            components = built;
            // Entries still in the batcher were made without the names: they must reach the index before the patch.
            batcher.Flush();
            indexer.EnqueuePatchComponents(built.Text);
            logger.Notification("[EvenBetterHandbook] recipe component index: {0} pages with components in {1} ms ({2}), {3} ms after build {4} started.",
                built.PageCount, result.ElapsedMs, result.Summary, SinceBuildStartMs, Plan.Builds);
            HandbookLoadTimings.Metric(Plan.Builds, "components", SinceBuildStartMs, built.PageCount);
        }
        catch (Exception ex)
        {
            Plan.ComponentsFinished();
            logger.Warning("[EvenBetterHandbook] applying the recipe component index failed: {0}", ex);
        }
    }

    /// <summary>
    /// Every recipe of the registered component sources (<c>RegisterComponentSource</c>), asked once each, in registration order, on the
    /// main thread; the stacks are copied (the scan reads them on its thread). A source that throws is logged once per mod and skipped;
    /// null outputs, null inputs and recipes without an input are dropped.
    /// </summary>
    private List<HandbookComponentScan.SourceRecipe> ReadComponentSources()
    {
        var list = new List<HandbookComponentScan.SourceRecipe>();
        foreach (HandbookRegistration<System.Func<IEnumerable<(ItemStack Output, ItemStack[] Inputs)>?>> source in HandbookExtensions.ComponentSources.Snapshot)
        {
            int before = list.Count;
            bool ok = HandbookExtensions.Guard(source.Owner, "recipe component source", () =>
            {
                if (source.Value() is not { } recipes)
                {
                    return true;
                }
                foreach ((ItemStack output, ItemStack[] inputs) in recipes)
                {
                    if (output?.Collectible is null || inputs is null)
                    {
                        continue;
                    }
                    var copies = new List<ItemStack>(inputs.Length);
                    foreach (ItemStack input in inputs)
                    {
                        if (input?.Collectible is not null)
                        {
                            copies.Add(input.Clone());
                        }
                    }
                    if (copies.Count > 0)
                    {
                        list.Add(new HandbookComponentScan.SourceRecipe(source.Owner, output.Clone(), copies.ToArray()));
                    }
                }
                return true;
            }, false);
            if (!ok)
            {
                // Half a source is worse than none: what it gave before it threw is dropped too.
                list.RemoveRange(before, list.Count - before);
            }
        }
        return list;
    }

    /// <summary>
    /// A recipe component source was registered or disposed (<see cref="HandbookExtensions"/>): once the current build's component scan
    /// has started (its sources were read), the next frame scans again (a running scan is replaced) and the new names patch every entry.
    /// Before that nothing is needed (the scan reads every source when it starts). Main thread.
    /// </summary>
    public void ComponentSourcesChanged()
    {
        if (!disposed && componentsStarted)
        {
            componentsRescan = true;
        }
    }

    /// <summary>Starts the scan again for a changed component source (<see cref="ComponentSourcesChanged"/>). Main thread.</summary>
    private void RescanComponents()
    {
        componentsRescan = false;
        if (disposed || !componentsStarted || Plan.Stage is HandbookBuildStage.Idle or HandbookBuildStage.Titles or HandbookBuildStage.Recipes)
        {
            return;
        }
        try
        {
            logger.VerboseDebug("[EvenBetterHandbook] the recipe component sources changed; the component index is made again (build {0}).", Plan.Builds);
            StartComponents();
        }
        catch (Exception ex)
        {
            if (once.First("components-rescan-failed"))
            {
                logger.Warning("[EvenBetterHandbook] scanning the recipe components again failed; the component search keeps its last index: {0}", ex);
            }
        }
    }

    private void CancelComponents()
    {
        lock (componentGate)
        {
            componentScan = null;
            componentResult = null;
        }
        if (Interlocked.Exchange(ref componentsCancel, null) is { } cancel)
        {
            try
            {
                cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    // ---------- foreign pass ----------

    private bool ForeignPassWanted()
    {
        if (VanillaHandbook.CreatePagesMethod is null || !ForeignPagePass.Needed())
        {
            return false;
        }
        if (!config.RunForeignPagePatches)
        {
            if (once.First("foreign-off"))
            {
                logger.Notification("[EvenBetterHandbook] {0} change the handbook page list (onCreatePagesAsync); RunForeignPagePatches is off, so their changes are left out.",
                    string.Join(", ", ForeignPagePass.Owners()));
            }
            return false;
        }
        return true;
    }

    private void StartForeign()
    {
        ForeignPagePass.EnsurePatched(harmony);
        foreignOurs = pages.AsyncPages();
        foreignBefore = foreignOurs.ToArray();
        // The patches may also change pages in place (text, flags) without touching the list: what the index holds of every page is read
        // before the pass and after it, here on the main thread (GetPageText may change a page, e.g. a stub's title, and the main thread
        // uses the pages meanwhile), a frame's budget at a time (StepForeign); the pass thread only runs the pass.
        foreignStatesBefore = new HandbookPageState?[foreignBefore.Length];
        foreignStatesAfter = null;
        foreignStateCursor = 0;
        foreignPassStarted = false;
        foreignAfter = null;
        lock (foreignGate)
        {
            foreignBuildId = Plan.BuildId;
            foreignResult = null;
        }
    }

    /// <summary>Starts the foreign pass on a worker thread over <see cref="foreignOurs"/> (its states before are read already).</summary>
    private void StartForeignPass()
    {
        List<GuiHandbookPage> ours = foreignOurs;
        long buildId = Plan.BuildId;
        foreignPassStarted = true;
        Interlocked.Increment(ref backgroundWork);
        Task.Run(() =>
        {
            ForeignResult result;
            try
            {
                List<GuiHandbookPage> list = ForeignPagePass.Run(system, ours);
                result = new ForeignResult(buildId, list, null);
            }
            catch (Exception ex)
            {
                result = new ForeignResult(buildId, null, ex);
            }
            finally
            {
                Interlocked.Decrement(ref backgroundWork);
            }
            // Only the current build's pass publishes: an older pass finishing late must not take (and wedge) the current one's place.
            lock (foreignGate)
            {
                if (buildId == foreignBuildId)
                {
                    foreignResult = result;
                }
            }
        });
    }

    /// <summary>
    /// Reads the states of <see cref="foreignBefore"/> into <paramref name="states"/> from <see cref="foreignStateCursor"/> on until
    /// <paramref name="deadline"/>; true when every page is read. Main thread.
    /// </summary>
    private bool ReadForeignStates(HandbookPageState?[] states, long deadline)
    {
        while (foreignStateCursor < states.Length)
        {
            states[foreignStateCursor] = ReadState(foreignBefore[foreignStateCursor]);
            foreignStateCursor++;
            if (Stopwatch.GetTimestamp() > deadline)
            {
                break;
            }
        }
        return foreignStateCursor >= states.Length;
    }

    private void StepForeign(long deadline)
    {
        if (!foreignPassStarted)
        {
            if (ReadForeignStates(foreignStatesBefore!, deadline))
            {
                StartForeignPass();
            }
            return;
        }
        if (foreignAfter is not null)
        {
            // The list came back unchanged: the pages the pass changed in place are found once their states after it are read.
            if (ReadForeignStates(foreignStatesAfter!, deadline))
            {
                List<GuiHandbookPage> changed = HandbookPageChanges.Changed(foreignBefore, foreignStatesBefore, foreignStatesAfter);
                ClearForeignStates();
                ReindexMutated(changed, ForeignPagePass.Owners());
            }
            return;
        }
        ForeignResult? result;
        lock (foreignGate)
        {
            result = foreignResult;
            foreignResult = null;
        }
        if (result is null)
        {
            return;
        }
        if (result.BuildId != Plan.BuildId)
        {
            return;
        }
        HandbookLoadTimings.Metric(Plan.Builds, "foreignPass", SinceBuildStartMs, result.Result?.Count);
        IReadOnlyList<string> owners = ForeignPagePass.Owners();
        if (result.Error is { } error || result.Result is null)
        {
            logger.Warning("[EvenBetterHandbook] other mods' handbook page patches ({0}) failed on EvenBetterHandbook's page list; their changes are left out: {1}",
                string.Join(", ", owners), result.Error);
            ClearForeignStates();
            Plan.ForeignPagesDone(changedList: false);
            Finish();
            return;
        }
        HandbookListDiff<GuiHandbookPage> diff = HandbookListDiff<GuiHandbookPage>.Compute(foreignBefore, result.Result);
        if (diff.IsEmpty)
        {
            // Same list: read the states after the pass (from the next frame, within the budget), then re-index the changed pages.
            foreignAfter = result;
            foreignStatesAfter = new HandbookPageState?[foreignBefore.Length];
            foreignStateCursor = 0;
            return;
        }
        ClearForeignStates();
        pages.ApplyForeign(result.Result, diff.Removed);
        logger.Notification("[EvenBetterHandbook] other mods' handbook page patches ({0}) changed the page list: {1} added, {2} removed{3}; re-indexing.",
            string.Join(", ", owners), diff.Added.Count, diff.Removed.Count, diff.Reordered ? ", reordered" : "");
        Plan.ForeignPagesDone(changedList: true);
        reindexList = pages.AllPages();
        reindexOrders = null;
        cursor = 0;
        Plan.SetProgress(0, reindexList.Count);
    }

    /// <summary>Drops the foreign pass's page snapshot and states.</summary>
    private void ClearForeignStates()
    {
        foreignBefore = Array.Empty<GuiHandbookPage>();
        foreignOurs = new List<GuiHandbookPage>();
        foreignStatesBefore = null;
        foreignStatesAfter = null;
        foreignStateCursor = 0;
        foreignAfter = null;
    }

    /// <summary>
    /// The foreign pass left the list unchanged: re-index only the pages it changed in place (each under the order it is registered with;
    /// a page that does not own its page code has no entry of its own), or finish when there are none.
    /// </summary>
    private void ReindexMutated(List<GuiHandbookPage> changed, IReadOnlyList<string> owners)
    {
        var mutated = new List<GuiHandbookPage>();
        var orders = new List<int>();
        foreach (GuiHandbookPage page in changed)
        {
            if (pages.OrderOf(page) is { } order)
            {
                mutated.Add(page);
                orders.Add(order);
            }
        }
        if (mutated.Count == 0)
        {
            logger.VerboseDebug("[EvenBetterHandbook] other mods' handbook page patches ({0}) left the page list and its pages unchanged.", string.Join(", ", owners));
            Plan.ForeignPagesDone(changedList: false);
            Finish();
            return;
        }
        logger.Notification("[EvenBetterHandbook] other mods' handbook page patches ({0}) changed {1} pages in place; re-indexing them.",
            string.Join(", ", owners), mutated.Count);
        Plan.ForeignPagesDone(changedList: false, changedPages: true);
        reindexList = mutated;
        reindexOrders = orders;
        cursor = 0;
        Plan.SetProgress(0, reindexList.Count);
    }

    /// <summary>
    /// The re-index after the foreign pass: the whole list in its final order (list position = order) with the re-index generation, or
    /// (<see cref="HandbookBuildPlan.PartialReindex"/>) only the pages the pass changed in place, under their own orders, with the
    /// build's generation (<see cref="HandbookBuildPlan.FinalGeneration"/> is the right one in both cases).
    /// </summary>
    private void StepReindex(long deadline)
    {
        batchGeneration = Plan.FinalGeneration;
        while (cursor < reindexList.Count)
        {
            int index = cursor++;
            GuiHandbookPage page = reindexList[index];
            int order = reindexOrders is { } orders && index < orders.Count ? orders[index] : index;
            if (Entry(page, order) is { } entry)
            {
                batcher.Add(entry);
                pendingCached.Remove(entry.Key);
                if (page is GuiHandbookItemStackPage)
                {
                    realItemPages.Add(entry.Key);
                }
                else if (page is StackStubPage)
                {
                    realItemPages.Remove(entry.Key);
                }
                if (customStates.ContainsKey(page))
                {
                    customStates[page] = HandbookPageState.Of(entry);
                }
            }
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Progress(cursor, reindexList.Count);
                return;
            }
        }
        batcher.Flush();
        reindexList = new List<GuiHandbookPage>();
        reindexOrders = null;
        Plan.ReindexDone();
        Finish();
        Revision++;
    }

    // ---------- end ----------

    private void Finish()
    {
        batcher.Flush();
        ReplaceStaleCachedEntries();
        indexer.EnqueueDeleteStale(Plan.FinalGeneration);
        indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady);
        logger.Notification("[EvenBetterHandbook] handbook build {0} finished in {1} ms: {2} pages{3}.", Plan.Builds,
            SinceBuildStartMs, pages.Count, failures > 0 ? ", " + failures + " left out (see above)" : "");
        HandbookLoadTimings.Metric(Plan.Builds, "build", SinceBuildStartMs, pages.Count);
        Revision++;
    }

    /// <summary>
    /// Cached item page entries the live build never replaced (the real page could not be built, or its text not read) must not keep
    /// the cached full text (it may be stale, and the cache written next would keep it): a page still a stub gets its live name-only
    /// entry, a real page whose text failed a title-only entry from the cache, and an entry whose page is gone is dropped (generation 0,
    /// deleted with the stale entries). Main thread, at the end of a build.
    /// </summary>
    private void ReplaceStaleCachedEntries()
    {
        if (pendingCached.Count == 0)
        {
            return;
        }
        long generation = Plan.FinalGeneration;
        var replaced = new List<HandbookEntry>(pendingCached.Count);
        var dropped = new List<HandbookEntry>();
        foreach (HandbookEntry cached in pendingCached.Values)
        {
            GuiHandbookPage? page = pages.Get(cached.Key);
            if (page is null)
            {
                dropped.Add(cached);
                continue;
            }
            HandbookEntry? live = page is StackStubPage stub ? Entry(stub, cached.Order) : null;
            replaced.Add(live ?? cached with { Body = cached.Title, Components = components?.Text(cached.Key) ?? cached.Components });
        }
        pendingCached.Clear();
        if (replaced.Count > 0)
        {
            indexer.Enqueue(replaced, generation);
        }
        if (dropped.Count > 0)
        {
            indexer.Enqueue(dropped, 0);
        }
        logger.VerboseDebug("[EvenBetterHandbook] {0} cached item page texts were not refreshed by build {1} and are reduced to the page name ({2} dropped).",
            replaced.Count, Plan.Builds, dropped.Count);
    }

    // ---------- dynamic custom pages ----------

    /// <summary>
    /// Re-reads every custom page (text pages and <c>OnInitCustomPages</c> pages: a few hundred, not the item pages) and re-indexes
    /// those whose indexed values changed since they were indexed (pure change detection: <see cref="HandbookPageChanges"/>); a changed
    /// category also refreshes the tabs. Vanilla re-read every page on each search, EvenBetterHandbook indexes once per build, so a
    /// page whose text or flags depend on game state (a mod's dynamic page) is refreshed here, before the handbook opens. Skipped while
    /// the custom pages are not indexed yet (Titles) or the post-pass re-index runs (it re-reads them itself). Main thread. Returns the
    /// number of pages re-indexed.
    /// </summary>
    public int RefreshCustomPages()
    {
        if (disposed || Plan.Stage is HandbookBuildStage.Idle or HandbookBuildStage.Titles or HandbookBuildStage.Reindex)
        {
            return 0;
        }
        IReadOnlyList<GuiHandbookPage> custom = pages.CustomPages;
        var before = new HandbookPageState?[custom.Count];
        for (int i = 0; i < custom.Count; i++)
        {
            before[i] = customStates.TryGetValue(custom[i], out HandbookPageState state) ? state : null;
        }
        HandbookPageState?[] after = ReadStates(custom);
        List<GuiHandbookPage> changed = HandbookPageChanges.Changed(custom, before, after);
        if (changed.Count == 0)
        {
            return 0;
        }
        var changedSet = new HashSet<GuiHandbookPage>(changed, ReferenceEqualityComparer.Instance);
        var entries = new List<HandbookEntry>(changed.Count);
        bool categoryChanged = false;
        for (int i = 0; i < custom.Count; i++)
        {
            GuiHandbookPage page = custom[i];
            if (!changedSet.Remove(page))
            {
                continue;
            }
            categoryChanged |= before[i]?.CategoryCode != after[i]?.CategoryCode;
            if (Entry(page, HandbookOrder.Custom(i)) is { } entry)
            {
                entries.Add(entry);
                customStates[page] = HandbookPageState.Of(entry);
            }
            else if (after[i] is { } read)
            {
                // Readable but not indexable (logged by Entry): not tried again until it changes once more.
                customStates[page] = read;
            }
        }
        if (entries.Count > 0)
        {
            indexer.Enqueue(entries, Plan.FinalGeneration);
        }
        if (categoryChanged)
        {
            pages.RefreshCustomCategories();
        }
        logger.VerboseDebug("[EvenBetterHandbook] {0} custom handbook pages changed since they were indexed; {1} re-indexed.", changed.Count, entries.Count);
        Revision++;
        return entries.Count;
    }

    // ---------- public API registrations and page refreshes (contract 3) ----------

    /// <summary>The stack <paramref name="page"/> shows: an item page's or its stand-in's, else null.</summary>
    public static ItemStack? StackOf(GuiHandbookPage? page) => (page as GuiHandbookItemStackPage)?.Stack ?? (page as StackStubPage)?.Stack;

    /// <summary>
    /// A public API registration changed (<see cref="HandbookExtensions"/>): the extras (keywords, exclusion) of <paramref name="pageCode"/>,
    /// or of every page for null, are computed again once the build is done (at the next frame, if it is) and only the entries whose values
    /// changed are patched (<see cref="HandbookIndexer.EnqueuePatch"/>; no page text is read again). Nothing to do while nothing of the
    /// current build is indexed yet. Main thread.
    /// </summary>
    public void ExtrasChanged(string? pageCode)
    {
        if (disposed || Plan.Stage == HandbookBuildStage.Idle || (Plan.IsBuilding && nothingIndexed))
        {
            return;
        }
        if (pageCode is null)
        {
            // (Re)start the pass: a registration changing while it runs must be seen by every page.
            extrasAll = true;
            extrasList = null;
            extrasPatch = null;
            extrasCursor = 0;
        }
        else if (pageCode.Length > 0)
        {
            extrasCodes.Add(pageCode);
        }
    }

    /// <summary>
    /// Re-reads the pages <paramref name="pageCodes"/> (text, category, duplicate flag, weight, visibility, keywords, exclusion) and
    /// re-indexes them: now when the build is done, else once it is (pages the build has not indexed yet need nothing). Unknown codes are
    /// skipped. An item page that is still a stand-in from the index cache keeps its cached text (only its keywords and exclusion are read
    /// again). Returns the number of known pages. Main thread.
    /// </summary>
    public int RefreshPages(IEnumerable<string?> pageCodes)
    {
        if (disposed || pageCodes is null)
        {
            return 0;
        }
        int known = 0;
        var entries = new List<HandbookEntry>();
        var patch = new Dictionary<string, HandbookEntryExtras>(StringComparer.Ordinal);
        bool customChanged = false;
        foreach (string? code in pageCodes)
        {
            if (string.IsNullOrEmpty(code) || pages.Get(code) is not { } page)
            {
                continue;
            }
            known++;
            if (Plan.Stage != HandbookBuildStage.Done)
            {
                if (!nothingIndexed)
                {
                    refreshCodes.Add(code);
                }
                continue;
            }
            if (pages.OrderOf(page) is not { } order)
            {
                continue;
            }
            if (page is StackStubPage { FromCache: true } stub)
            {
                AddExtras(patch, stub, code);
                continue;
            }
            if (Entry(page, order) is { } entry)
            {
                entries.Add(entry);
                if (customStates.ContainsKey(page))
                {
                    customStates[page] = HandbookPageState.Of(entry);
                    customChanged = true;
                }
            }
        }
        if (entries.Count > 0)
        {
            indexer.Enqueue(entries, Plan.FinalGeneration);
        }
        EnqueueExtrasPatch(patch);
        if (customChanged)
        {
            pages.RefreshCustomCategories();
        }
        if (entries.Count > 0 || patch.Count > 0)
        {
            Revision++;
        }
        return known;
    }

    /// <summary>
    /// After the build (stage Done), every frame within the budget: the page refreshes asked for while it ran, the pages whose fixed
    /// keywords changed, and the extras pass over every page (<see cref="ExtrasChanged"/>). Contains its failures (logged once).
    /// </summary>
    private void StepAfterBuild()
    {
        if (refreshCodes.Count == 0 && extrasCodes.Count == 0 && !extrasAll)
        {
            return;
        }
        try
        {
            if (refreshCodes.Count > 0)
            {
                string[] codes = refreshCodes.ToArray();
                refreshCodes.Clear();
                RefreshPages(codes);
            }
            if (extrasAll)
            {
                StepExtras(Stopwatch.GetTimestamp() + budgetTicks);
            }
            else if (extrasCodes.Count > 0)
            {
                var patch = new Dictionary<string, HandbookEntryExtras>(StringComparer.Ordinal);
                foreach (string code in extrasCodes)
                {
                    if (pages.Get(code) is { } page && pages.OrderOf(page) is not null)
                    {
                        AddExtras(patch, page, code);
                    }
                }
                extrasCodes.Clear();
                if (EnqueueExtrasPatch(patch))
                {
                    Revision++;
                }
            }
        }
        catch (Exception ex)
        {
            extrasAll = false;
            extrasCodes.Clear();
            refreshCodes.Clear();
            extrasList = null;
            extrasPatch = null;
            if (once.First("extras-failed"))
            {
                logger.Warning("[EvenBetterHandbook] applying changed handbook API registrations to the pages failed: {0}", ex);
            }
        }
    }

    /// <summary>The extras pass: every page of the list, a frame's budget at a time; the changed ones are patched at the end.</summary>
    private void StepExtras(long deadline)
    {
        if (extrasList is null)
        {
            extrasList = pages.AllPages();
            extrasPatch = new Dictionary<string, HandbookEntryExtras>(StringComparer.Ordinal);
            extrasCursor = 0;
            // The pass covers the single pages too.
            extrasCodes.Clear();
        }
        Dictionary<string, HandbookEntryExtras> patch = extrasPatch!;
        while (extrasCursor < extrasList.Count)
        {
            GuiHandbookPage page = extrasList[extrasCursor++];
            if (pages.OrderOf(page) is not null && SafeCode(page) is { } code)
            {
                AddExtras(patch, page, code);
            }
            if (Stopwatch.GetTimestamp() > deadline)
            {
                return;
            }
        }
        logger.VerboseDebug("[EvenBetterHandbook] handbook API registrations changed: {0} of {1} pages got new values (keywords, exclusion, domain, categories, scopes, boost).", patch.Count,
            extrasList.Count);
        extrasAll = false;
        extrasList = null;
        extrasPatch = null;
        extrasCursor = 0;
        if (EnqueueExtrasPatch(patch))
        {
            Revision++;
        }
    }

    /// <summary>Puts the current extras of <paramref name="page"/> into <paramref name="patch"/> when they differ from its index entry.</summary>
    private void AddExtras(Dictionary<string, HandbookEntryExtras> patch, GuiHandbookPage page, string code)
    {
        if (!indexer.Index.TryGet(code, out HandbookEntry? entry) || entry is null)
        {
            return;
        }
        HandbookEntryExtras values;
        try
        {
            values = extras.For(page, code, StackOf(page));
        }
        catch (Exception ex)
        {
            // The page's domain could not be resolved (a broken page): it keeps what the index holds.
            LogFailure("a page (" + page.GetType().FullName + ")", ex);
            return;
        }
        if (!values.SameAs(entry))
        {
            patch[code] = values;
        }
    }

    /// <summary>
    /// Queues the patch of the entries' API values (<see cref="HandbookEntryExtras"/>; on the writer thread, over the entry it holds then).
    /// </summary>
    private bool EnqueueExtrasPatch(Dictionary<string, HandbookEntryExtras> patch)
    {
        if (patch.Count == 0)
        {
            return false;
        }
        return indexer.EnqueuePatch(entry => patch.TryGetValue(entry.Key, out HandbookEntryExtras values) ? values.ApplyTo(entry) : entry, patch.Keys);
    }

    private static string? SafeCode(GuiHandbookPage page)
    {
        try
        {
            return page.PageCode is { Length: > 0 } code ? code : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>What the index holds of each page (<see cref="HandbookPageState"/>; null for a page that throws). Any thread.</summary>
    private static HandbookPageState?[] ReadStates(IReadOnlyList<GuiHandbookPage> list)
    {
        var states = new HandbookPageState?[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            states[i] = ReadState(list[i]);
        }
        return states;
    }

    /// <summary>The values <see cref="Entry"/> indexes from <paramref name="page"/>, or null when it throws.</summary>
    private static HandbookPageState? ReadState(GuiHandbookPage? page)
    {
        if (page is null)
        {
            return null;
        }
        try
        {
            PageText text = page.GetPageText();
            return HandbookPageState.Read(text.Title, text.Text, page.CategoryCode, page.IsDuplicate, page.SearchWeightOffset, page.Visible);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Progress(int done, int total = -1)
    {
        Plan.SetProgress(done, total < 0 ? Plan.Total : total);
        Revision++;
    }

    /// <summary>The index entry of <paramref name="page"/> (its <c>GetPageText</c>), or null when the page throws (logged).</summary>
    private HandbookEntry? Entry(GuiHandbookPage? page, int order)
    {
        if (page is null)
        {
            return null;
        }
        try
        {
            string code = page.PageCode;
            if (string.IsNullOrEmpty(code))
            {
                return null;
            }
            PageText text = page.GetPageText();
            string? category = page.CategoryCode;
            ItemStack? stack = StackOf(page);
            HandbookComponentIndex? names = components;
            // Public API registrations and data attributes, the domain included (main thread, every consumer callback contained).
            HandbookEntryExtras values = extras.For(page, code, stack);
            nothingIndexed = false;
            return values.ApplyTo(new HandbookEntry
            {
                Key = code,
                Title = text.Title ?? "",
                Body = text.Text ?? "",
                Kind = HandbookKinds.FromCategoryCode(category),
                CategoryCode = category,
                CreativeTabs = stack is null ? Array.Empty<string>() : VanillaHandbook.CreativeTabs(stack.Collectible),
                IsDuplicate = page.IsDuplicate,
                Order = order,
                SearchWeight = 1f + page.SearchWeightOffset,
                Visible = page.Visible,
                IsItemPage = stack?.Collectible is not null,
                Components = names?.Text(code) ?? "",
            });
        }
        catch (Exception ex)
        {
            LogFailure("a page (" + page.GetType().FullName + ")", ex);
            return null;
        }
    }

    private void LogFailure(string what, Exception ex)
    {
        if (failures++ == 0)
        {
            logger.Warning("[EvenBetterHandbook] {0} could not be read and is left out of the handbook (further failures: VerboseDebug): {1}", what, ex);
        }
        else
        {
            logger.VerboseDebug("[EvenBetterHandbook] {0} left out: {1}", what, ex.Message);
        }
    }

    private void CancelWorker()
    {
        if (Interlocked.Exchange(ref workerCancel, null) is { } cancel)
        {
            try
            {
                cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        // Full fence: the flag is visible before the queue is drained, so a worker that enqueues after this drain sees it in its finally
        // and drains again itself.
        Interlocked.MemoryBarrier();
        CancelWorker();
        CancelComponents();
        lock (foreignGate)
        {
            foreignBuildId = 0;
            foreignResult = null;
        }
        DrainBuilt();
        batcher.Clear();
        pendingCached.Clear();
        cachedStubs.Clear();
        storeLoad = null;
        storePending = false;
    }

    /// <summary>Disposes every built page waiting in the queue. Any thread (the pages were never drawn: no textures).</summary>
    private void DrainBuilt()
    {
        while (builtQueue.TryDequeue(out Built? built))
        {
            if (built.Page is { } page)
            {
                DisposeQuietly(page);
            }
        }
    }

    private static void DisposeQuietly(GuiHandbookPage page)
    {
        try
        {
            page.Dispose();
        }
        catch (Exception)
        {
        }
    }
}
