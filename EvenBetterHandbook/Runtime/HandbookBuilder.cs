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
/// <see cref="StackStubPage"/>: first the stacks that need the live stack, then (DES-0003 step 3) those whose page the handbook cache's
/// reuse plan reuses, from the cached page code, flags and title (same entry, no name computed). The recipe worker starts between the two
/// passes when its inputs allow (TODO-0026); its results are only taken in the recipe stage.</item>
/// <item>Recipes: vanilla's meal recipe pages (cooking recipes without <c>CooksInto</c>) and pie pages (<c>handbookpierecipes</c> via
/// <c>BlockPie.GetHandbookRecipes</c>), each with its matched ingredient stacks (vanilla's <c>CreateCachedMealRecipeStacks</c>), built on
/// a worker thread like vanilla did (<see cref="HandbookRecipeStage"/>; DES-0003 step 2), incremental with the recipe ingredient cache of
/// the handbook cache; the main thread puts the ObjectCache entries in place and lists / indexes each page as it arrives. The stage
/// starts once the handbook cache load arrived (its stack fingerprints and stored matches; at most <see cref="StoreWaitLimitMs"/> after the
/// build started) and ends when every page and entry is in place, so the ObjectCache entries exist before the foreign pass. Like vanilla
/// (recipes, then item pages, one thread) it never runs alongside item page construction: the stage waits until a cancelled older build's
/// worker / foreign pass has ended.</item>
/// <item>ItemPages: a background worker builds <c>new GuiHandbookItemStackPage(capi, stack)</c> per stack (vanilla built them on a
/// worker too), or, for a stack whose page the handbook cache's reuse plan reuses (fingerprint unchanged), makes the page from the cached
/// texts without the constructor (<see cref="ItemStackPageFactory"/>, DES-0002 P3), and publishes them through a concurrent queue; the
/// main thread drains it, swaps each stub for its page and indexes the full text.</item>
/// <item>ForeignPages (only when another mod patches vanilla's page list builder and the config allows it): the builder runs once on a
/// worker over our list (<see cref="ForeignPagePass"/>); the difference is applied on the main thread and the whole list is
/// re-indexed in the final order (Reindex). When the list itself is unchanged, the pages whose indexed values (text, category,
/// duplicate flag, weight, visibility; read before and after the pass) the patches changed in place are re-indexed (partial Reindex).
/// Real item pages the pass removed are kept for the handbook cache as hidden entries (DES-0002 P3b), so the next build makes them
/// without the constructor and the pass, which always runs over them, decides again.</item>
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

    // Recipes (HandbookRecipeStage on its worker; the main thread drains its messages).
    private List<CookingRecipe>? mealRecipes;
    private CookingRecipe[]? pieRecipes;
    private readonly ConcurrentQueue<HandbookRecipeStage.Message> recipeQueue = new();
    private CancellationTokenSource? recipeCancel;
    private bool recipeStarted;
    private bool recipeFinished;
    private long recipeStartedMs;
    private int recipePages;
    private bool recipeStageEntered;
    // When the recipes were done and the item pages began to wait for the page index (ms since the build started); null: not yet.
    private long? itemPagesHeldMs;
    private int acaPrefilled;

    /// <summary>
    /// Where the recipe worker's ingredient matches go, for a context directory and its context hash (set by the session when the cache is
    /// on; <see cref="HandbookShardStore.BeginSaveMatches"/>, <see cref="HandbookShardStore.BeginWriteValstacks"/>). Main thread.
    /// </summary>
    public System.Func<string, ulong, HandbookRecipeStage.Storage>? ValstacksStorage { get; set; }

    // The item pages and names of the current build that are not on disk yet, and whether the build's pages can be saved while it runs: not
    // when the recipes they were built after did not all arrive.
    private List<HandbookUnsavedPage> unsaved = new();
    private bool recipesFailed;
    // Of the current build, what an unfinished one had saved (for the log).
    private int resumedPages;
    private int resumedNames;
    private (int Resumed, int Cached, int Built) ingredientCounts;

    // Load timings: the main thread's work per stage this build (Stopwatch ticks, Step only) and the frames it ran in.
    private readonly long[] stageWork = new long[16];
    private readonly int[] stageFrames = new int[16];

    // Item pages.
    // Factory: the page was made from the cached texts without the constructor; FactoryError: making it so failed (the constructor
    // built it instead), logged on the main thread.
    private sealed record Built(long BuildId, int Index, GuiHandbookPage? Page, Exception? Error, bool Factory = false,
        Exception? FactoryError = null);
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
    private sealed record ForeignResult(long BuildId, List<GuiHandbookPage>? Result, Exception? Error, long ElapsedMs = 0,
        List<ForeignOwnerTiming>? Owners = null);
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

    // DES-0002 P3: the item page factory (no constructor; guarded once per session) and, of the current build: the page codes whose
    // indexed real page the factory made, the entry each real item page had when it was first indexed (a page whose texts another mod
    // changes later, i.e. in the foreign pass, loses its fingerprint: its cached text would not be the constructor's), the pages made each
    // way, and the item pages whose texts the foreign pass changed.
    private readonly ItemStackPageFactory pageFactory;
    private readonly HashSet<string> factoryItemPages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HandbookEntry> firstEntries = new(StringComparer.Ordinal);
    private int factoryCount;
    private int constructedCount;
    private int foreignTextChanges;

    // DES-0002 P3b, of the current build: the real item pages the foreign pass removed from the list (by page code, with the entry they
    // had when first indexed: the cache keeps them hidden, so the factory can make them next time and the foreign pass decide again), the
    // item pages whose page code changed while they were built (the stack's attributes changed in its description, e.g. vanilla's
    // cluttered bookshelves pick random types: the code differs every load, so the cache must not keep them), and whether this build
    // ignores the reuse plan (`.debug reloadhandbook full`).
    private readonly Dictionary<string, HandbookEntry> hiddenItemPages = new(StringComparer.Ordinal);
    private readonly HashSet<string> unstableCodes = new(StringComparer.Ordinal);
    private readonly List<string> unstableLog = new();
    private bool fullRebuild;

    // DES-0002 P3b heal on open: the item pages the factory made that were not composed yet (page -> its code, owner and fingerprint),
    // the heals not written to the cache yet, where they go (the context of the build whose pages they are), and the session's counts.
    private readonly Dictionary<GuiHandbookItemStackPage, (string Code, string Owner, ulong Fingerprint)> unverified =
        new(ReferenceEqualityComparer.Instance);
    private readonly List<HandbookPageHeal> pendingHeals = new();
    private (string Directory, ulong ContextHash)? healTarget;
    private long lastHealMs;
    private bool healPatchTried;
    private bool healPatched;

    /// <summary>How long the item pages wait for the cache load (fingerprints) after the build started (ms).</summary>
    private const long StoreWaitLimitMs = 30_000;

    // Recipe component index.
    private sealed record ComponentResult(HandbookComponentScan Scan, long BuildId, HandbookComponentIndex? Index, string Summary, long ElapsedMs,
        Exception? Error, bool FromCache = false, HandbookComponentRecipes? NewCache = null, (string Directory, ulong ContextHash)? Target = null,
        long KeyMs = 0);

    /// <summary>
    /// Reads the recipe component cache of a context directory (directory, context hash; the component scan's thread) and writes one
    /// (directory, context hash, links; main thread). Set by the session when the handbook cache is on (DES-0003 step 4).
    /// </summary>
    public System.Func<string, ulong, HandbookComponentRecipes?>? ComponentsReader { get; set; }

    /// <inheritdoc cref="ComponentsReader"/>
    public Action<string, ulong, HandbookComponentRecipes>? ComponentsWriter { get; set; }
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
    // Whether the build's component index (components) was replayed from the component cache, not scanned (TODO-0035).
    private bool componentsFromCache;

    /// <summary>
    /// Whether the current build's component index came from the component cache (false: a full scan, or no index yet). Main thread.
    /// </summary>
    public bool ComponentsFromCache => componentsFromCache;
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
        pageFactory = new ItemStackPageFactory(capi, logger, config);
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
    /// written. It decides the preview and, when it arrived before the item pages started (and <see cref="ItemStackPageFactory"/> is
    /// available), which item pages are made from the cache without their constructor.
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

    /// <summary>
    /// Asked before the recipe worker starts: true, and it waits (at most <see cref="StoreWaitLimitMs"/> after the build started). That worker
    /// goes through every handbook stack, for minutes in a large game without a cache. Asked again before the item page worker starts, which
    /// takes longer still (at most <see cref="StoreWaitLimitMs"/> after the recipes were done).
    /// </summary>
    public System.Func<bool>? HoldRecipes { get; set; }

    /// <summary>Whether a handbook cache load still runs, of this build or a cancelled one of the build before: it goes through every handbook
    /// stack, also after the build gave up waiting for it.</summary>
    public System.Func<bool>? StoreLoading { get; set; }

    /// <summary>Whether no worker of a build goes through the handbook's stacks, so that the main thread may ask them what writes to shared
    /// objects of the game. Main thread.</summary>
    public bool IsQuiet => BusyWith is null;

    /// <summary>What goes through the handbook's stacks now, for the log; null: nothing does (<see cref="IsQuiet"/>). Main thread.</summary>
    public string? BusyWith => StoreLoading?.Invoke() == true ? "the load of the handbook cache"
        : Plan.Stage == HandbookBuildStage.Done ? null
        : recipeStarted && !recipeFinished ? "the recipes of the handbook build"
        : pieSource is { IsDone: false } ? "the pie recipes of the handbook build"
        : Volatile.Read(ref backgroundWork) > 0 ? "the pages of the handbook build"
        : null;

    /// <summary>A handbook cache load was started for the current build: its item pages wait for it (main thread).</summary>
    public void ExpectStore() => storePending = !disposed;

    /// <summary>The handbook cache load of the current build ended without a result: nothing to wait for (main thread).</summary>
    public void StoreMissed()
    {
        storePending = false;
        // Without fingerprints nothing can be saved.
        unsaved.Clear();
    }

    /// <summary>The cache load was handed to the cache writer with the whole build: drops it (its shards are large) and what was still to be
    /// saved of the build; the plan stays for the build.</summary>
    public void ReleaseStoreLoad()
    {
        storeLoad = null;
        unsaved.Clear();
    }

    /// <summary>
    /// What the cache writer needs of the current build besides the index snapshot <paramref name="entries"/> (main thread, when the
    /// build reached ready): the real / factory-made item pages, the real item pages the foreign pass removed (kept hidden), the page codes
    /// that changed while their page was built (never stored) and whether the build ignored the reuse plan.
    /// </summary>
    public HandbookWriteSnapshot WriteSnapshot(IReadOnlyCollection<HandbookEntry> entries) => new(entries,
        new HashSet<string>(realItemPages, StringComparer.Ordinal),
        new HashSet<string>(factoryItemPages, StringComparer.Ordinal),
        new Dictionary<string, HandbookEntry>(hiddenItemPages, StringComparer.Ordinal),
        new HashSet<string>(unstableCodes, StringComparer.Ordinal),
        fullRebuild);

    /// <summary>Whether the current build finished pages or names that are not on disk yet (<see cref="TakeUnsaved"/>).</summary>
    public bool HasUnsaved => unsaved.Count > 0;

    /// <summary>
    /// The item pages and names finished since the last call, to be saved while the build runs (<see cref="HandbookShardStore.BeginSavePages"/>).
    /// Each is final: a name depends on its stack only; a page is the constructor's text, made after every recipe was there, as the cache of
    /// a finished build has it. What the foreign pass makes of the pages is not in it: that pass runs over every build again. Main thread.
    /// </summary>
    public List<HandbookUnsavedPage> TakeUnsaved()
    {
        List<HandbookUnsavedPage> taken = unsaved;
        unsaved = new List<HandbookUnsavedPage>();
        return taken;
    }

    /// <summary>
    /// Takes back what a save of build <paramref name="buildId"/> did not get to disk, before what was finished since: it goes with the next
    /// save. Dropped when that build does not run any more or its pages went to the cache writer. Main thread.
    /// </summary>
    public void KeepAgain(long buildId, IReadOnlyList<HandbookUnsavedPage> notSaved)
    {
        if (!disposed && buildId == Plan.BuildId && storeLoad is not null)
        {
            unsaved.InsertRange(0, notSaved);
        }
    }

    /// <summary>Item pages made from the cache whose texts were found stale when opened, this session (<see cref="HealOnCompose"/>).</summary>
    public int HealCount { get; private set; }

    /// <summary>Item pages made from the cache checked when opened, this session (healed or not).</summary>
    public int HealChecks { get; private set; }

    /// <summary>Whether heals wait to be written to the cache (<see cref="TakeHeals"/>).</summary>
    public bool HasPendingHeals => pendingHeals.Count > 0;

    /// <summary>The game time (ms) of the last heal.</summary>
    public long LastHealMs => lastHealMs;

    /// <summary>
    /// The heals not written yet with the cache context they belong to (the directory and context hash of the build whose pages they
    /// are), emptied; null when there are none (or no context is known, then they are dropped). Main thread.
    /// </summary>
    public (string Directory, ulong ContextHash, List<HandbookPageHeal> Heals)? TakeHeals()
    {
        if (pendingHeals.Count == 0)
        {
            return null;
        }
        var heals = new List<HandbookPageHeal>(pendingHeals);
        pendingHeals.Clear();
        return healTarget is { } target ? (target.Directory, target.ContextHash, heals) : null;
    }

    /// <summary>
    /// Heal on open (DES-0002 section 6; <see cref="ItemStackPageHealPatch"/>, after vanilla's <c>ComposePage</c>): an item page the
    /// factory made from its cached texts, composed for the first time this build, gets its search texts computed exactly as vanilla's
    /// constructor does (<c>TextCacheTitle = GetName().ToSearchFriendly()</c>, <c>TextCacheAll = (GetName() + " " +
    /// GetDescription(world, dummySlot)).ToSearchFriendly()</c>, with the page's own dummy slot). When they differ from the cached ones
    /// the page takes them, its entry is re-indexed (<see cref="RefreshPages"/>: now, or once the build is done) and the heal waits to be
    /// written to its shard with the fingerprint kept (<see cref="TakeHeals"/>; a cache write of this build that has not run yet takes the
    /// live text anyway). Once per page per build; every other page returns at once. Main thread. Contains its failures.
    /// </summary>
    public void HealOnCompose(GuiHandbookItemStackPage page)
    {
        if (disposed || page is null || unverified.Count == 0 || !unverified.Remove(page, out (string Code, string Owner, ulong Fingerprint) info))
        {
            return;
        }
        HealChecks++;
        string title;
        string body;
        try
        {
            ItemStack stack = page.Stack;
            title = stack.GetName().ToSearchFriendly();
            body = (stack.GetName() + " " + stack.GetDescription(capi.World, page.dummySlot)).ToSearchFriendly();
        }
        catch (Exception ex)
        {
            if (once.First("heal-failed"))
            {
                logger.VerboseDebug("[EvenBetterHandbook] checking the cached text of the opened page {0} failed (further failures are not logged): {1}",
                    info.Code, ex.Message);
            }
            return;
        }
        if (string.Equals(title, page.TextCacheTitle, StringComparison.Ordinal) && string.Equals(body, page.TextCacheAll, StringComparison.Ordinal))
        {
            return;
        }
        page.TextCacheTitle = title;
        page.TextCacheAll = body;
        HealCount++;
        lastHealMs = capi.ElapsedMilliseconds;
        // The foreign pass's re-index compares a page's texts with the ones first indexed: a heal is not another mod's change.
        if (firstEntries.TryGetValue(info.Code, out HandbookEntry? first))
        {
            firstEntries[info.Code] = first with { Title = title, Body = body };
        }
        if (hiddenItemPages.TryGetValue(info.Code, out HandbookEntry? hidden))
        {
            hiddenItemPages[info.Code] = hidden with { Title = title, Body = body };
        }
        pendingHeals.Add(new HandbookPageHeal(info.Owner, info.Code, info.Fingerprint, title, body));
        logger.VerboseDebug("[EvenBetterHandbook] handbook cache: the cached text of the page {0} was stale (opened now); the live text replaces it in the search and the cache ({1} healed this session).",
            info.Code, HealCount);
        RefreshPages(new[] { info.Code });
    }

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
        healTarget = (load.Directory, load.Context.Hash);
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
            // A hidden entry (another mod's page list patch removed the page last time) is not previewed: the foreign pass decides at the
            // end of the build whether the page stays, and its item page is still made from the cache.
            if (prints.PageCodes[i] is { } code && prints.IndexByCode[code] == i && load.Plan.TryGetDecision(code, out HandbookPageDecision decision)
                && decision.Action == HandbookReuseAction.Reuse && decision.Cached is { Hidden: false } cachedEntry)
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
                if (!cached.Inactive && !cached.Hidden && !prints.IndexByCode.ContainsKey(cached.PageCode) && hiddenCodes.Add(cached.PageCode))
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
        HandbookLoadTimings.SetCache(load.GoesOn ? HandbookLoadTimings.CacheResumed : HandbookLoadTimings.CacheWarm);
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
    /// the handbook <paramref name="allStacks"/>. A running build is abandoned (its worker cancelled, its results dropped).
    /// <paramref name="full"/>: every item page is built by vanilla's constructor, whatever the reuse plan says (<c>.debug reloadhandbook
    /// full</c>). Main thread.
    /// </summary>
    public void StartBuild(IReadOnlyList<GuiHandbookPage> customPages, ItemStack[] allStacks, bool full = false)
    {
        CancelWorker();
        CancelRecipes();
        CancelComponents();
        components = null;
        componentsFromCache = false;
        componentsStarted = false;
        componentsRescan = false;
        batcher.Clear();
        Plan.OnBuild();
        stacks = allStacks ?? Array.Empty<ItemStack>();
        pages.BeginBuild(customPages, stacks.Length);
        cursor = -customPages.Count; // negative: custom pages first, then stacks from 0
        mealRecipes = null;
        pieRecipes = null;
        recipeStarted = false;
        recipeFinished = false;
        recipeStartedMs = 0;
        recipePages = 0;
        recipeStageEntered = false;
        itemPagesHeldMs = null;
        acaPrefilled = 0;
        unsaved.Clear();
        recipesFailed = false;
        pieWaitFailed = false;
        resumedPages = 0;
        resumedNames = 0;
        ingredientCounts = default;
        Array.Clear(stageWork);
        Array.Clear(stageFrames);
        Array.Clear(titleCounts);
        Array.Clear(titleTicks);
        titleDone = new bool[stacks.Length];
        titled = 0;
        seedCursor = 0;
        titlesLiveDone = false;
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
        factoryItemPages.Clear();
        firstEntries.Clear();
        hiddenItemPages.Clear();
        unstableCodes.Clear();
        unstableLog.Clear();
        // The old build's pages leave the list: only its heals already found are kept (the session writes them before this build's load).
        unverified.Clear();
        pendingHeals.Clear();
        healTarget = null;
        fullRebuild = full;
        factoryCount = 0;
        constructedCount = 0;
        foreignTextChanges = 0;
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
        // Before there is a page that needs them.
        long piesStarted = Stopwatch.GetTimestamp();
        if (PieRecipesOver(VanillaHandbook.AllStacks(capi) ?? stacks) is { All: not null } pies)
        {
            // Load timings: the main thread's part of it (pages: the stacks copied).
            HandbookLoadTimings.Metric(Plan.Builds, "pieStacks", SinceBuildStartMs, pies.Copied, TicksMs(Stopwatch.GetTimestamp() - piesStarted));
        }
        Plan.SetProgress(0, customPages.Count + stacks.Length);
        Revision++;
        logger.VerboseDebug("[EvenBetterHandbook] build {0} started: {1} custom pages, {2} handbook stacks{3}.", Plan.Builds, customPages.Count, stacks.Length,
            full ? " (full rebuild: every item page by vanilla's constructor, every cache shard rewritten)" : "");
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
            PlacePieRecipes();
            long deadline = Stopwatch.GetTimestamp() + budgetTicks;
            // The handbook cache's stubs first (ApplyStore): their entries must be queued before any live entry of this build.
            if (cachedStubsCursor < cachedStubs.Count && !StepCachedStubs(deadline))
            {
                return;
            }
            HandbookBuildStage stage = Plan.Stage;
            long stepStarted = Stopwatch.GetTimestamp();
            switch (stage)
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
            if ((uint)stage < (uint)stageWork.Length)
            {
                stageWork[(int)stage] += Stopwatch.GetTimestamp() - stepStarted;
                stageFrames[(int)stage]++;
            }
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] building the handbook failed; the search keeps what it has (build {0}): {1}", Plan.Builds, ex);
            CancelWorker();
            CancelRecipes();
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

    /// <summary>
    /// The titles stage: the custom pages with their full text, then a name-only stub entry per handbook stack, in two passes over the
    /// stacks. Pass 1 makes the stubs that need the live stack (vanilla's page code and the stack's name); a stack whose page the handbook
    /// cache's reuse plan reuses (DES-0003 step 3: its fingerprint is unchanged, so the cached page code, flags and title are what the live
    /// stack would give) is left to pass 2, which makes its stub from the cached values without touching the stack. Once pass 1 is done no
    /// main-thread work of this stage reads a handbook stack any more, so the recipe worker (which matches every handbook stack) may start
    /// (TODO-0026). Before the plan arrived every stack is done live, as without the cache.
    /// </summary>
    private void StepTitles(long deadline)
    {
        batchGeneration = Plan.Generation;
        IReadOnlyList<GuiHandbookPage> custom = pages.CustomPages;
        long started = Stopwatch.GetTimestamp();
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
                titleTicks[TitleCustom] += Stopwatch.GetTimestamp() - started;
                Progress(custom.Count + cursor);
                return;
            }
        }
        if (custom.Count > 0 && titleCounts[TitleCustom] == 0)
        {
            titleCounts[TitleCustom] = custom.Count;
            titleTicks[TitleCustom] += Stopwatch.GetTimestamp() - started;
        }
        // Pass 1: the stubs that need the live stack.
        while (cursor < stacks.Length)
        {
            int index = cursor++;
            if (titleDone[index] || TitleSeed(index) is not null)
            {
                continue;
            }
            TitleStack(index, null);
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Progress(custom.Count + titled);
                return;
            }
        }
        if (!titlesLiveDone)
        {
            titlesLiveDone = true;
            HandbookLoadTimings.Metric(Plan.Builds, "titlesLive", SinceBuildStartMs, titleCounts[TitleLive], TicksMs(titleTicks[TitleLive]));
        }
        TryStartRecipes();
        // Pass 2: the stubs made from the handbook cache's values.
        while (seedCursor < stacks.Length)
        {
            int index = seedCursor++;
            if (titleDone[index])
            {
                continue;
            }
            TitleStack(index, TitleSeed(index));
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Progress(custom.Count + titled);
                return;
            }
        }
        batcher.Flush();
        indexer.EnqueueMilestone(HandbookSearchPhase.TitlesReady);
        logger.Notification("[EvenBetterHandbook] {0} page names indexed in {1} ms (build {2}; {3} stacks named live, {4} from the handbook cache, {5} cached already); recipes and item pages follow.",
            custom.Count + stacks.Length, SinceBuildStartMs, Plan.Builds, titleCounts[TitleLive], titleCounts[TitleSeeded], titleCounts[TitleCached]);
        HandbookLoadTimings.Metric(Plan.Builds, "names", SinceBuildStartMs, custom.Count + stacks.Length);
        // The titles stage's main-thread work (this frame's share is added after the step returns, so up to one frame budget is missing).
        HandbookLoadTimings.Metric(Plan.Builds, "titles", SinceBuildStartMs, custom.Count + stacks.Length,
            StageWorkMs(HandbookBuildStage.Titles) + (Stopwatch.GetTimestamp() - (deadline - budgetTicks)) * 1000 / Stopwatch.Frequency);
        // Load timings (DES-0003 step 3): where the titles work went (custom pages; stacks named live, from the cache's values, or skipped
        // because the cache's stub holds them already) and over how many frames the stage ran (the frame budget slices it).
        HandbookLoadTimings.Metric(Plan.Builds, "titlesCustom", SinceBuildStartMs, titleCounts[TitleCustom], TicksMs(titleTicks[TitleCustom]));
        HandbookLoadTimings.Metric(Plan.Builds, "titlesSeeded", SinceBuildStartMs, titleCounts[TitleSeeded], TicksMs(titleTicks[TitleSeeded]));
        HandbookLoadTimings.Metric(Plan.Builds, "titlesCached", SinceBuildStartMs, titleCounts[TitleCached], TicksMs(titleTicks[TitleCached]));
        StageFramesMetric("titlesFrames", HandbookBuildStage.Titles);
        Plan.TitlesDone();
        cursor = 0;
        Revision++;
    }

    // Titles stage counts / work per kind (load timings).
    private const int TitleCustom = 0;
    private const int TitleLive = 1;
    private const int TitleSeeded = 2;
    private const int TitleCached = 3;
    private readonly int[] titleCounts = new int[4];
    private readonly long[] titleTicks = new long[4];
    private bool[] titleDone = Array.Empty<bool>();
    private int titled;
    private int seedCursor;
    private bool titlesLiveDone;

    /// <summary>
    /// The cached entry the stub of stack <paramref name="index"/> may be made from (DES-0003 step 3): the reuse plan reuses the stack's
    /// page (its fingerprint is unchanged) and its cached entry is an item page entry under the stack's page code with a title; or the page has
    /// to be built, and an unfinished build saved its name under the same fingerprint. Null without
    /// a plan, for a full rebuild (it ignores the plan) or any other decision.
    /// </summary>
    private HandbookEntry? TitleSeed(int index)
        => !fullRebuild && ReusePlan is not null && TryGetStackDecision(index, out HandbookPageDecision decision)
            && (decision.Action == HandbookReuseAction.Reuse ? decision.Cached?.Entry : storeLoad?.Resumed.Names.GetValueOrDefault(decision.PageCode))
                is { IsItemPage: true } cached && cached.Title is not null
            && string.Equals(cached.Key, decision.PageCode, StringComparison.Ordinal)
                ? cached
                : null;

    /// <summary>
    /// The stub of stack <paramref name="index"/> and its name-only entry: made from <paramref name="seed"/> (the cached values) or from
    /// the live stack. A stub from the index cache is indexed with its cached full text already; and a page that does not own its code (a
    /// later stack with the same page code was registered from the cache) must not replace that entry with a name.
    /// </summary>
    private void TitleStack(int index, HandbookEntry? seed)
    {
        titleDone[index] = true;
        titled++;
        ItemStack stack = stacks[index];
        if (stack?.Collectible is null)
        {
            return;
        }
        long started = Stopwatch.GetTimestamp();
        int kind = seed is null ? TitleLive : TitleSeeded;
        try
        {
            GuiHandbookPage? page = seed is not null
                ? pages.AddSeededStub(index, stack, seed.Key, seed.IsDuplicate, seed.SearchWeight - 1f, seed.Title)
                : pages.AddStub(index, stack);
            if (page is StackStubPage { FromCache: true })
            {
                kind = TitleCached;
            }
            else if (page is not null && ReferenceEquals(pages.Get(page.PageCode), page) && Entry(page, HandbookOrder.Stack(index)) is { } entry)
            {
                batcher.Add(entry);
                if (seed is null && page is StackStubPage)
                {
                    KeepUnsaved(index, entry, nameOnly: true);
                }
            }
            if (seed is not null && storeLoad?.Resumed.Names.ContainsKey(seed.Key) == true)
            {
                resumedNames++;
            }
        }
        catch (Exception ex)
        {
            LogFailure("the stack " + stack.Collectible.Code, ex);
        }
        titleCounts[kind]++;
        titleTicks[kind] += Stopwatch.GetTimestamp() - started;
    }

    /// <summary>Notes a finished page or name for the next save. Nothing is kept for a full rebuild or when nobody saves.</summary>
    private void KeepUnsaved(int index, HandbookEntry entry, bool nameOnly)
    {
        if (!fullRebuild && (storeLoad is not null || storePending || StoreLoading?.Invoke() == true))
        {
            unsaved.Add(new HandbookUnsavedPage(index, entry, nameOnly));
        }
    }

    private static long TicksMs(long ticks) => ticks * 1000 / Stopwatch.Frequency;

    /// <summary>Load timings: over how many frames <paramref name="stage"/> ran this build (pages = frames; durMs = its main-thread work).</summary>
    private void StageFramesMetric(string metric, HandbookBuildStage stage)
    {
        if ((uint)stage < (uint)stageFrames.Length)
        {
            HandbookLoadTimings.Metric(Plan.Builds, metric, SinceBuildStartMs, stageFrames[(int)stage], StageWorkMs(stage));
        }
    }

    // ---------- recipes ----------

    /// <summary>
    /// Starts the recipe worker as soon as its inputs allow (TODO-0026): no older build's background work runs any more and the handbook
    /// cache load arrived (or will not: missed, off, or <see cref="StoreWaitLimitMs"/> passed). Called from the titles stage once its
    /// live pass is done (the worker then overlaps the rest of the titles stage) and from the recipe stage. Its messages are only taken in
    /// the recipe stage (<see cref="DrainRecipes"/>), so the ObjectCache entries are still all in place before any item page is built or
    /// composed by the build and before the foreign pass. Returns whether the worker runs. Main thread.
    /// </summary>
    private bool TryStartRecipes()
    {
        if (recipeStarted)
        {
            return true;
        }
        if (Volatile.Read(ref backgroundWork) > 0)
        {
            // An older build's item page worker or foreign pass is still finishing (cancelled): recipe pages are never made alongside.
            return false;
        }
        if (storePending && SinceBuildStartMs < StoreWaitLimitMs)
        {
            // The recipe worker uses the handbook cache load (the stacks' fingerprints and the stored ingredient matches).
            return false;
        }
        if (HoldRecipes?.Invoke() == true && SinceBuildStartMs < StoreWaitLimitMs)
        {
            // The page index asks the stacks on the main thread first. Whether it has to is known once its worker has hashed every item, so this
            // waits for that at every start, and for the questions only after a change of the mods.
            return false;
        }
        StartRecipes();
        return true;
    }

    private void StepRecipes(long deadline)
    {
        batchGeneration = Plan.Generation;
        if (!recipeStageEntered)
        {
            recipeStageEntered = true;
            // Load timings: the recipe stage begins (durMs: how long the recipe worker ran already; 0 when it starts now or later).
            HandbookLoadTimings.Metric(Plan.Builds, "recipeStage", SinceBuildStartMs, null, recipeStarted ? SinceBuildStartMs - recipeStartedMs : 0);
            if (recipeStarted)
            {
                Plan.SetProgress(0, mealRecipes?.Count ?? 0);
            }
        }
        if (!recipeStarted)
        {
            TryStartRecipes();
            return;
        }
        DrainRecipes(deadline);
        if (!recipeFinished || !recipeQueue.IsEmpty)
        {
            return;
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
        if (HoldRecipes?.Invoke() == true && StoreLoading?.Invoke() != true && SinceBuildStartMs - (itemPagesHeldMs ??= SinceBuildStartMs) < StoreWaitLimitMs)
        {
            // The recipe worker did not wait for the page index any longer (TryStartRecipes): the index asks now, between the two workers. It
            // could not while a cache load runs, so that is not waited for.
            return;
        }
        batcher.Flush();
        HandbookLoadTimings.Metric(Plan.Builds, "recipes", SinceBuildStartMs, recipePages, SinceBuildStartMs - recipeStartedMs);
        HandbookLoadTimings.Metric(Plan.Builds, "recipesMain", SinceBuildStartMs, recipePages,
            StageWorkMs(HandbookBuildStage.Recipes) + (Stopwatch.GetTimestamp() - (deadline - budgetTicks)) * 1000 / Stopwatch.Frequency);
        StageFramesMetric("recipesFrames", HandbookBuildStage.Recipes);
        Plan.RecipesDone();
        StartWorker();
        StartComponents();
        Revision++;
    }

    /// <summary>
    /// Starts the recipe worker (<see cref="HandbookRecipeStage"/>) of the current build with what it needs from the main thread: the meal
    /// recipes, the pie recipes (made since the build started, or there), the ingredient cache keys already in the ObjectCache, the handbook stacks, and from the
    /// handbook cache load the stacks' fingerprints, the stored ingredient matches and the matching key. Main thread.
    /// </summary>
    private void StartRecipes()
    {
        recipeStarted = true;
        recipeStartedMs = SinceBuildStartMs;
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
        ItemStack[] all = VanillaHandbook.AllStacks(capi) ?? stacks;
        HandbookPieRecipes pies = PieRecipesOver(all);
        var existingKeys = new HashSet<string>(StringComparer.Ordinal);
        lock (capi.ObjectCache)
        {
            foreach (string key in capi.ObjectCache.Keys)
            {
                if (key is not null && key.StartsWith(VanillaHandbook.ValstacksKeyPrefix, StringComparison.Ordinal))
                {
                    existingKeys.Add(key);
                }
            }
        }
        IReadOnlyList<string> owners = HandbookRecipeStage.CacheMethodOwners();
        bool vanilla = owners.Count > 0 || VanillaHandbook.ResolveIngredient is null;
        if (owners.Count > 0)
        {
            if (once.First("recipe-cache-method-owners"))
            {
                logger.Notification("[EvenBetterHandbook] {0} patch vanilla's CreateCachedMealRecipeStacks: the meal recipe ingredients are matched by vanilla's method (so their patches run), without the recipe ingredient cache.",
                    string.Join(", ", owners));
            }
        }
        else if (VanillaHandbook.ResolveIngredient is null && once.First("recipe-resolve-missing"))
        {
            logger.Notification("[EvenBetterHandbook] CookingRecipeIngredient.Resolve was not found; the meal recipe ingredients are matched by vanilla's method, without the recipe ingredient cache.");
        }
        HandbookStoreLoad? load = storeLoad is { } l && ReferenceEquals(l.StackArray, all) ? l : null;
        var input = new HandbookRecipeStage.Input(Plan.BuildId, all, new List<CookingRecipe>(mealRecipes), pies, existingKeys,
            load?.Stacks, load?.Valstacks, load?.ValstacksKey, vanilla, AcaInput(all, load), load?.PartialValstacks,
            load is null ? null : ValstacksStorage?.Invoke(load.Directory, load.Context.Hash));
        if (recipeStageEntered)
        {
            Plan.SetProgress(0, mealRecipes.Count);
        }
        // Load timings: when the recipe worker started (in the titles stage when its inputs allowed it, TODO-0026).
        HandbookLoadTimings.Metric(Plan.Builds, "recipeStart", SinceBuildStartMs, mealRecipes.Count);
        var cancel = new CancellationTokenSource();
        recipeCancel = cancel;
        var thread = new Thread(() =>
        {
            try
            {
                HandbookRecipeStage.Run(capi, system, input, recipeQueue, cancel.Token);
            }
            finally
            {
                Interlocked.Decrement(ref backgroundWork);
                if (disposed)
                {
                    // Dispose may have drained the queue before this worker's last page arrived (pages never drawn).
                    DrainRecipeQueue();
                }
            }
        })
        {
            IsBackground = true,
            Name = "EvenBetterHandbook recipes",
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
        Revision++;
    }

    /// <summary>
    /// What the recipe worker needs for the A Culinary Artillery pre-fill (TODO-0025), or null: no foreign pass will run, ACA's page list
    /// postfix is not there or not of the expected shape (<see cref="AcaHandbookCompat.Detect"/>; logged once, Notification), or its
    /// <c>handbookallstacks</c> is not the build's array (then ACA makes no entries itself either). Main thread.
    /// </summary>
    private HandbookRecipeStage.AcaInput? AcaInput(ItemStack[] all, HandbookStoreLoad? load)
    {
        try
        {
            if (VanillaHandbook.CreatePagesMethod is null || !ForeignPagePass.Needed() || !config.RunForeignPagePatches)
            {
                return null;
            }
            if (AcaHandbookCompat.Detect(out string? reason) is not { } aca)
            {
                if (reason is not null && once.First("aca-prefill-shape"))
                {
                    logger.Notification("[EvenBetterHandbook] A Culinary Artillery's handbook page patch is not of the shape EvenBetterHandbook knows ({0}); its recipe ingredient entries are not made ahead, it matches them itself in the foreign pass.",
                        reason);
                }
                return null;
            }
            if (VanillaHandbook.AllStacks(capi) is not { Length: > 0 } cached || !ReferenceEquals(cached, all))
            {
                return null;
            }
            List<CookingRecipe> recipes = aca.Sequence(capi);
            if (once.First("aca-prefill-on"))
            {
                logger.Notification("[EvenBetterHandbook] A Culinary Artillery ({0}) patches the handbook page list: the recipe ingredient entries its patch makes ({1} recipes) are made on the recipe worker before the foreign pass, the way it makes them, so its patch finds them.",
                    AcaHandbookCompat.HarmonyId, recipes.Count);
            }
            return new HandbookRecipeStage.AcaInput(aca.Resolve, recipes, load?.AcaValstacks, load?.AcaValstacksKey, load?.PartialAcaValstacks);
        }
        catch (Exception ex)
        {
            if (once.First("aca-prefill-failed"))
            {
                logger.Notification("[EvenBetterHandbook] A Culinary Artillery's recipe ingredient entries are not made ahead (it matches them itself in the foreign pass): {0}",
                    ex.Message);
            }
            return null;
        }
    }

    /// <summary>
    /// Takes the recipe worker's messages within the frame budget (main thread): the pie recipes into the ObjectCache, each recipe's matched
    /// ingredient stacks into the ObjectCache (an existing entry is kept, like vanilla's <c>GetOrCreate</c>), then its page into the list
    /// and the index; at the end the counts and the load timings.
    /// </summary>
    private void DrainRecipes(long deadline)
    {
        long buildId = Plan.BuildId;
        while (recipeQueue.TryDequeue(out HandbookRecipeStage.Message? message))
        {
            if (message.BuildId != buildId)
            {
                if (message is HandbookRecipeStage.Recipe { Page: { } stale })
                {
                    DisposeQuietly(stale);
                }
                continue;
            }
            switch (message)
            {
                case HandbookRecipeStage.PieRecipes pies:
                    if (pies.Error is { } pieError)
                    {
                        recipesFailed = true;
                        LogFailure("the pie recipes", pieError);
                    }
                    PlacePieRecipes();
                    pieRecipes = pies.Recipes;
                    Plan.SetProgress(Plan.Done, (mealRecipes?.Count ?? 0) + pies.Recipes.Length);
                    break;
                case HandbookRecipeStage.Recipe recipe:
                    if (recipe.Error is not null || recipe.Page is null)
                    {
                        LogFailure((recipe.Pie ? "the pie recipe " : "the meal recipe ") + recipe.Source?.Code,
                            recipe.Error ?? new InvalidOperationException("no page"));
                    }
                    else
                    {
                        if (recipe.Valstacks is { } valstacks)
                        {
                            lock (capi.ObjectCache)
                            {
                                ObjectCacheUtil.GetOrCreate(capi, recipe.Key, () => valstacks);
                            }
                        }
                        int order = pages.AddRecipe(recipe.Page);
                        recipePages++;
                        if (Entry(recipe.Page, order) is { } entry)
                        {
                            batcher.Add(entry);
                        }
                    }
                    Plan.SetProgress(Plan.Done + 1, Plan.Total);
                    break;
                case HandbookRecipeStage.Prefill prefill:
                    // ACA's entry (TODO-0025): in place before the foreign pass, where ACA's GetOrCreate finds it.
                    lock (capi.ObjectCache)
                    {
                        ObjectCacheUtil.GetOrCreate(capi, prefill.Key, () => prefill.Valstacks);
                    }
                    acaPrefilled++;
                    break;
                case HandbookRecipeStage.Finished finished:
                    FinishRecipes(finished);
                    break;
            }
            Revision++;
            if (Stopwatch.GetTimestamp() > deadline)
            {
                return;
            }
        }
    }

    // The pie recipes of this build, being made or there.
    private HandbookPieRecipes? pieSource;
    // Waiting for them for a page failed in this build: not tried at every page.
    private bool pieWaitFailed;

    /// <summary>How long an opened page waits for the pie recipes at most (ms); they take a second or two in a large game. Settable for tests.</summary>
    internal int PieWaitLimitMs { get; set; } = 10_000;

    /// <summary>
    /// The pie recipes over <paramref name="all"/>: those in the ObjectCache, or the ones being made since the build started; starts to make them
    /// when neither is there or that failed. Main thread.
    /// </summary>
    private HandbookPieRecipes PieRecipesOver(ItemStack[] all)
    {
        if (ObjectCacheUtil.TryGet<CookingRecipe[]>(capi, VanillaHandbook.PieRecipesKey) is { } there)
        {
            return pieSource is { IsDone: true, Error: null } made && ReferenceEquals(made.Take(CancellationToken.None), there)
                ? made
                : pieSource = HandbookPieRecipes.There(there);
        }
        return pieSource is { Error: null } running && ReferenceEquals(running.All, all) ? running : pieSource = HandbookPieRecipes.Start(capi, all);
    }

    /// <summary>
    /// Puts the pie recipes into the ObjectCache as soon as they are all made (an existing entry is kept, like vanilla's <c>GetOrCreate</c>):
    /// from then on no page waits for them. Main thread, every frame of a build.
    /// </summary>
    private void PlacePieRecipes()
    {
        if (pieSource is not { All: not null, IsDone: true, Error: null } made || ObjectCacheUtil.TryGet<CookingRecipe[]>(capi, VanillaHandbook.PieRecipesKey) is not null)
        {
            return;
        }
        CookingRecipe[] recipes = made.Take(CancellationToken.None);
        lock (capi.ObjectCache)
        {
            ObjectCacheUtil.GetOrCreate(capi, VanillaHandbook.PieRecipesKey, () => recipes);
        }
    }

    /// <summary>
    /// Makes sure the pie recipes are in the ObjectCache before an item page is composed: the game's page of every item goes through them
    /// without looking whether they are there. They are made from the start of the build on, so only a page opened in its first second or two
    /// waits here, for the rest of that time. Main thread. Never throws.
    /// </summary>
    public void EnsurePieRecipes()
    {
        if (disposed || ObjectCacheUtil.TryGet<CookingRecipe[]>(capi, VanillaHandbook.PieRecipesKey) is not null
            || VanillaHandbook.AllStacks(capi) is not { } all)
        {
            return;
        }
        if (pieWaitFailed)
        {
            // They may be done since, and no frame of the build puts them in place when it has settled after an error.
            if (ReferenceEquals(pieSource?.All, all))
            {
                PlacePieRecipes();
            }
            return;
        }
        try
        {
            PieRecipesOver(all).Take(TimeSpan.FromMilliseconds(PieWaitLimitMs));
            PlacePieRecipes();
        }
        catch (Exception ex)
        {
            pieWaitFailed = true;
            logger.Warning("[EvenBetterHandbook] the pie recipes are not there for a page opened before the recipes are built: {0}", ex);
        }
    }

    /// <summary>The recipe worker ended: logs and measures it. Main thread.</summary>
    private void FinishRecipes(HandbookRecipeStage.Finished finished)
    {
        recipeFinished = true;
        // Every recipe has its ObjectCache entry now.
        RandomPiePatch.Forget();
        if (finished.Error is { } error)
        {
            recipesFailed = true;
            LogFailure("the recipe pages", error);
        }
        HandbookRecipeStage.Stats counts = finished.Counts;
        ingredientCounts = (counts.IngredientsResumed, counts.IngredientsRestored + counts.AcaRestored - counts.IngredientsResumed,
            counts.IngredientsFull + counts.AcaFull);
        if (counts.Aca)
        {
            logger.Notification("[EvenBetterHandbook] A Culinary Artillery's page list patch: {0} of its {1} recipe ingredient entries made on the recipe worker in {2} ms ({3} ingredients from its recipe cache ({4}), {5} matched in full; {6} taken already{7}{8}), {9} put in place before the foreign pass.",
                counts.AcaPrefilled, counts.AcaRecipes, counts.AcaMs, counts.AcaRestored, counts.AcaCache, counts.AcaFull, counts.AcaSkipped,
                counts.AcaFailed > 0 ? "; " + counts.AcaFailed + " left to it, first: " + counts.AcaError : "",
                counts.AcaCacheWritten ? "; its recipe cache updated" : "", acaPrefilled);
            HandbookLoadTimings.Metric(Plan.Builds, "acaPrefill", SinceBuildStartMs, counts.AcaPrefilled, counts.AcaMs);
        }
        logger.Notification("[EvenBetterHandbook] {0} meal and {1} pie recipe pages built on the recipe worker in {2} ms (pie recipes made before in {3} ms; pages {4} ms, ingredient matching {5} ms for {6} recipes: {7} ingredients from the recipe cache ({8}; {9} stacks matched again each), {10} matched in full{11}{12}), {13} ms after build {14} started.",
            counts.Meals, counts.Pies, counts.WorkerMs, pieSource?.ElapsedMs ?? 0, counts.PagesMs, counts.MatchingMs, counts.RecipesMatched, counts.IngredientsRestored,
            counts.Cache, counts.PendingStacks, counts.IngredientsFull,
            counts.ExistingKeys > 0 ? "; " + counts.ExistingKeys + " kept from the game's cache" : "",
            counts.Vanilla ? "; by vanilla's method" : counts.CacheWritten ? "; recipe cache updated" : "",
            SinceBuildStartMs, Plan.Builds);
        HandbookLoadTimings.Metric(Plan.Builds, "pieRecipes", SinceBuildStartMs, counts.Pies, pieSource?.ElapsedMs ?? 0);
        HandbookLoadTimings.Metric(Plan.Builds, "recipePages", SinceBuildStartMs, counts.Meals + counts.Pies, counts.PagesMs);
        HandbookLoadTimings.Metric(Plan.Builds, "valstacks", SinceBuildStartMs, counts.RecipesMatched, counts.MatchingMs);
        HandbookLoadTimings.Metric(Plan.Builds, "valstacksRestored", SinceBuildStartMs, counts.IngredientsRestored);
        HandbookLoadTimings.Metric(Plan.Builds, "valstacksFull", SinceBuildStartMs, counts.IngredientsFull);
        HandbookLoadTimings.Metric(Plan.Builds, "recipeWorker", SinceBuildStartMs, counts.Meals + counts.Pies, counts.WorkerMs);
    }

    /// <summary>Cancels the current build's recipe worker (its late messages are dropped by build id).</summary>
    private void CancelRecipes()
    {
        if (Interlocked.Exchange(ref recipeCancel, null) is { } cancel)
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

    /// <summary>Disposes every recipe page waiting in the recipe queue (never drawn: no textures). Any thread.</summary>
    private void DrainRecipeQueue()
    {
        while (recipeQueue.TryDequeue(out HandbookRecipeStage.Message? message))
        {
            if (message is HandbookRecipeStage.Recipe { Page: { } page })
            {
                DisposeQuietly(page);
            }
        }
    }

    /// <summary>The main thread's work in <paramref name="stage"/> so far this build (ms; Step only).</summary>
    private long StageWorkMs(HandbookBuildStage stage)
        => (uint)stage < (uint)stageWork.Length ? stageWork[(int)stage] * 1000 / Stopwatch.Frequency : 0;

    /// <summary>
    /// The debug verification of the recipe ingredient cache (<c>.debug reloadhandbook verifyrecipes</c>): once the build is done, every
    /// meal and pie recipe's ObjectCache entry is compared on a background thread with a full matching done again (vanilla's body, no
    /// cache); the mismatch count is logged. Returns false when it cannot start now (a build runs). Main thread.
    /// </summary>
    public bool VerifyRecipeCache()
    {
        if (disposed || Plan.Stage != HandbookBuildStage.Done || VanillaHandbook.ResolveIngredient is null)
        {
            return false;
        }
        var recipes = new List<CookingRecipe>(mealRecipes ?? new List<CookingRecipe>());
        recipes.AddRange(ObjectCacheUtil.TryGet<CookingRecipe[]>(capi, VanillaHandbook.PieRecipesKey) ?? Array.Empty<CookingRecipe>());
        ItemStack[] all = VanillaHandbook.AllStacks(capi) ?? stacks;
        var live = new Dictionary<string, Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>>(StringComparer.Ordinal);
        foreach (CookingRecipe recipe in recipes)
        {
            string key = VanillaHandbook.ValstacksKeyPrefix + recipe?.Code;
            if (recipe?.Code is not null && !live.ContainsKey(key)
                && ObjectCacheUtil.TryGet<Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>>(capi, key) is { } entry)
            {
                live[key] = entry;
            }
        }
        // ACA's entries (TODO-0025): every other key of its page list patch's sequence, matched again the way it matches (its resolve).
        AcaHandbookCompat? aca = AcaHandbookCompat.Detect(out _);
        var acaRecipes = new List<CookingRecipe>();
        var acaLive = new Dictionary<string, Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>>(StringComparer.Ordinal);
        if (aca is not null)
        {
            try
            {
                foreach (CookingRecipe recipe in aca.Sequence(capi))
                {
                    string key = VanillaHandbook.ValstacksKeyPrefix + recipe.Code;
                    if (recipe.Code is not null && recipe.Ingredients is not null && !live.ContainsKey(key) && !acaLive.ContainsKey(key)
                        && ObjectCacheUtil.TryGet<Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>>(capi, key) is { } entry)
                    {
                        acaLive[key] = entry;
                        acaRecipes.Add(recipe);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Notification("[EvenBetterHandbook] recipe cache verification: A Culinary Artillery's recipes could not be read; its entries are not checked: {0}", ex.Message);
                acaRecipes.Clear();
                acaLive.Clear();
            }
        }
        int build = Plan.Builds;
        var thread = new Thread(() =>
        {
            try
            {
                var watch = Stopwatch.StartNew();
                (int compared, int mismatches, List<string> codes) = HandbookRecipeStage.Verify(capi, recipes, all, live, CancellationToken.None,
                    VanillaHandbook.ResolveIngredient!);
                if (aca is not null && acaLive.Count > 0)
                {
                    (int acaCompared, int acaMismatches, List<string> acaCodes) = HandbookRecipeStage.Verify(capi, acaRecipes, all, acaLive,
                        CancellationToken.None, aca.Resolve);
                    logger.Notification("[EvenBetterHandbook] recipe cache verification (build {0}): {1} of A Culinary Artillery's entries matched again its way; {2} mismatches.",
                        build, acaCompared, acaMismatches);
                    compared += acaCompared;
                    mismatches += acaMismatches;
                    codes.AddRange(acaCodes);
                }
                string first = string.Join(", ", codes.Take(10)) + (codes.Count > 10 ? " (+" + (codes.Count - 10) + " more)" : "");
                if (mismatches == 0)
                {
                    logger.Notification("[EvenBetterHandbook] recipe cache verification (build {0}): {1} recipes matched again in full in {2} ms; 0 mismatches.",
                        build, compared, watch.ElapsedMilliseconds);
                }
                else
                {
                    logger.Warning("[EvenBetterHandbook] recipe cache verification (build {0}): {1} recipes matched again in full in {2} ms; {3} ingredients differ from the game's cache, in recipes: {4}",
                        build, compared, watch.ElapsedMilliseconds, mismatches, first);
                }
            }
            catch (Exception ex)
            {
                logger.Warning("[EvenBetterHandbook] recipe cache verification failed: {0}", ex);
            }
            finally
            {
                Interlocked.Decrement(ref backgroundWork);
            }
        })
        {
            IsBackground = true,
            Name = "EvenBetterHandbook recipe verification",
            Priority = ThreadPriority.BelowNormal,
        };
        // Counted as background work: a rebuild's recipe stage waits for it (both resolve and match the same recipes).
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
        logger.Notification("[EvenBetterHandbook] recipe cache verification started: {0} recipe ingredient entries ({1} of them A Culinary Artillery's) are matched again in full in the background.",
            live.Count + acaLive.Count, acaLive.Count);
        return true;
    }

    // ---------- item pages ----------

    private void StartWorker()
    {
        CancelWorker();
        var cancel = new CancellationTokenSource();
        workerCancel = cancel;
        long buildId = Plan.BuildId;
        ItemStack[] list = stacks;
        HandbookEntry?[]? reuse = ReusedEntries(list);
        Plan.SetProgress(0, list.Length);
        var thread = new Thread(() => BuildItemPages(buildId, list, reuse, cancel.Token))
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

    /// <summary>
    /// Per stack of <paramref name="list"/>, the cached entry its page is made from without the constructor: the stack's decision in the
    /// reuse plan is Reuse (<see cref="TryGetStackDecision"/>) and the factory passed its guards (evaluated here, once per session). Null
    /// when no page is made so (no plan yet, nothing to reuse, the factory unavailable). Main thread, when the item pages start.
    /// </summary>
    private HandbookEntry?[]? ReusedEntries(ItemStack[] list)
    {
        if (fullRebuild)
        {
            logger.Notification("[EvenBetterHandbook] build {0} is a full rebuild: every item page is built by vanilla's constructor and every handbook cache shard is rewritten.",
                Plan.Builds);
            return null;
        }
        if (ReusePlan is not { ReuseCount: > 0 } || reuseStacks is null || !pageFactory.Available)
        {
            return null;
        }
        var reuse = new HandbookEntry?[list.Length];
        int count = 0;
        for (int i = 0; i < list.Length; i++)
        {
            if (list[i]?.Collectible is not null && TryGetStackDecision(i, out HandbookPageDecision decision)
                && decision.Action == HandbookReuseAction.Reuse && decision.Cached?.Entry is { IsItemPage: true } cached
                && string.Equals(cached.Key, decision.PageCode, StringComparison.Ordinal))
            {
                reuse[i] = cached;
                count++;
            }
        }
        // The skipped constructor's description methods are not skipped in effect (the cached text is their output, and their foreign
        // patch owners are part of the cache context): named once per session all the same, as for a replacing prefix's callees.
        if (count > 0 && storeLoad?.Context.PatchOwners is { Count: > 0 } owners && once.First("page-factory-surface-owners"))
        {
            logger.Notification("[EvenBetterHandbook] unchanged item pages are made from the handbook cache without vanilla's item page constructor; their search text is what the item description gave with these patches when it was cached (a change of them rebuilds every page): {0}.",
                string.Join(", ", owners));
        }
        if (count > 0 && (!healPatchTried || (healPatched && !ItemStackPageHealPatch.IsPatched())))
        {
            // Heal on open: the pages made from the cache are checked when first composed (installed once per Harmony id lifetime, and
            // again when another mod removed it, TODO-0031).
            healPatchTried = true;
            healPatched = ItemStackPageHealPatch.EnsurePatched(harmony, logger);
        }
        return count > 0 ? reuse : null;
    }

    /// <summary>
    /// Background thread: per stack, vanilla's item page constructor or, when <paramref name="reuse"/> holds the stack's cached entry, the
    /// page made from its texts without the constructor (<see cref="ItemStackPageFactory.Create"/>; a failure falls back to the
    /// constructor), published in order.
    /// </summary>
    private void BuildItemPages(long buildId, ItemStack[] list, HandbookEntry?[]? reuse, CancellationToken cancel)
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
                GuiHandbookItemStackPage? page = null;
                Exception? factoryError = null;
                if (reuse is not null && reuse[i] is { } cached)
                {
                    try
                    {
                        page = pageFactory.Create(stack, cached.Title ?? "", cached.Body ?? "");
                    }
                    catch (Exception ex)
                    {
                        factoryError = ex;
                    }
                }
                bool factory = page is not null;
                try
                {
                    page ??= new GuiHandbookItemStackPage(capi, stack) { Visible = true };
                }
                catch (Exception ex)
                {
                    builtQueue.Enqueue(new Built(buildId, i, null, ex, FactoryError: factoryError));
                    continue;
                }
                if (cancel.IsCancellationRequested)
                {
                    // Nobody takes it any more (rebuild or disposed). Never drawn, so no texture: disposing it off the main thread is safe.
                    DisposeQuietly(page);
                    return;
                }
                builtQueue.Enqueue(new Built(buildId, i, page, null, factory, factoryError));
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
            if (built.FactoryError is { } factoryError && once.First("page-factory-failed"))
            {
                logger.Warning("[EvenBetterHandbook] making the item page of {0} from the handbook cache failed; vanilla's constructor built it (further failures are not logged): {1}",
                    built.Index >= 0 && built.Index < stacks.Length ? stacks[built.Index]?.Collectible?.Code : "?", factoryError);
            }
            if (built.Page is { } page)
            {
                if (built.Factory)
                {
                    factoryCount++;
                }
                else
                {
                    constructedCount++;
                }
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
                    if (kept is GuiHandbookItemStackPage keptPage)
                    {
                        // Its live text is indexed: the cache may store it with its stack's fingerprint. A page the factory made carries
                        // the cached texts (the cache writer must not count it stale: it was not described now).
                        realItemPages.Add(entry.Key);
                        firstEntries[entry.Key] = entry;
                        if (!built.Factory && ReferenceEquals(kept, page) && !recipesFailed)
                        {
                            // Not a page the user opened before (kept): that one may have been built before the recipes were there.
                            KeepUnsaved(built.Index, entry, nameOnly: false);
                        }
                        if (built.Factory && ReferenceEquals(kept, page))
                        {
                            if (storeLoad?.Resumed.Pages.Contains(entry.Key) == true)
                            {
                                resumedPages++;
                            }
                            factoryItemPages.Add(entry.Key);
                            TrackUnverified(keptPage, entry.Key, built.Index);
                        }
                        else
                        {
                            factoryItemPages.Remove(entry.Key);
                        }
                        CheckCodeStable(entry.Key, built.Index);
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
        logger.Notification("[EvenBetterHandbook] {0} item pages built and indexed ({1} made from the handbook cache without their constructor, {2} by the constructor), {3} ms after build {4} started.",
            stacks.Length, factoryCount, constructedCount, SinceBuildStartMs, Plan.Builds);
        HandbookLoadTimings.Metric(Plan.Builds, "itemPages", SinceBuildStartMs, stacks.Length);
        HandbookLoadTimings.Metric(Plan.Builds, "factory", SinceBuildStartMs, factoryCount);
        HandbookLoadTimings.Metric(Plan.Builds, "constructed", SinceBuildStartMs, constructedCount);
        if (unstableCodes.Count > 0)
        {
            logger.VerboseDebug("[EvenBetterHandbook] build {0}: {1} item pages got another page code while they were built (their stack's attributes changed in the item description); the handbook cache does not keep them: {2}",
                Plan.Builds, unstableCodes.Count, HandbookShardChurn.Summarize(unstableLog, 20) + (unstableCodes.Count > unstableLog.Count
                    ? " (+" + (unstableCodes.Count - unstableLog.Count) + " more)"
                    : ""));
        }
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

    /// <summary>
    /// A page the factory made (from the cached entry of stack <paramref name="index"/>) waits for its first compose (heal on open). Only
    /// when the heal patch is in place and the stack has a fingerprint (it must, to have been made so).
    /// </summary>
    private void TrackUnverified(GuiHandbookItemStackPage page, string code, int index)
    {
        if (healPatched && reuseStacks is { } prints && (uint)index < (uint)prints.Fingerprints.Length && prints.Fingerprints[index] is { } fingerprint)
        {
            unverified[page] = (code, prints.Owners[index] ?? "", fingerprint);
        }
    }

    /// <summary>
    /// Whether the item page of stack <paramref name="index"/> was indexed under the page code its stack had when it was fingerprinted
    /// (before any page was built). Otherwise its stack's attributes changed while its page was built (vanilla's cluttered bookshelves give
    /// their handbook stacks random <c>type1</c> / <c>type2</c> attributes the first time their shape is asked for, e.g. by the item
    /// description): the code is different every load, so the cache must not keep the page (it would be deactivated and replaced by a new
    /// code, rewriting its shard, every load). Logged at the end of the item pages (VerboseDebug).
    /// </summary>
    private void CheckCodeStable(string code, int index)
    {
        if (reuseStacks is not { } prints || (uint)index >= (uint)prints.PageCodes.Length || prints.PageCodes[index] is not { } before
            || string.Equals(before, code, StringComparison.Ordinal))
        {
            return;
        }
        if (unstableCodes.Add(code) && unstableLog.Count < 20)
        {
            unstableLog.Add(before + " -> " + code);
        }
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
        // DES-0003 step 4: the component cache of the build's handbook cache context (its key needs the load's fingerprinter).
        HandbookStoreLoad? load = storeLoad is { } l && ReferenceEquals(l.StackArray, list) && l.Fingerprinter is not null ? l : null;
        HandbookFingerprinter? fingerprinter = load?.Fingerprinter;
        (string Directory, ulong ContextHash)? target = load is null ? null : (load.Directory, load.Context.Hash);
        System.Func<string, ulong, HandbookComponentRecipes?>? reader = ComponentsReader;
        lock (componentGate)
        {
            componentScan = scan;
            componentResult = null;
        }
        // A rescan after the page build is quiet: the status stays ready (Plan.ComponentsStarted refuses outside a build).
        Plan.ComponentsStarted();
        var thread = new Thread(() => ScanComponents(buildId, scan, list, meals, pies, sourced, fingerprinter, target, reader))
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
    /// The debug verification of the component index (<c>.debug reloadhandbook verifycomponents</c>, DES-0003 step 4): once the build is
    /// done and its index arrived, the recipes are scanned again on a background thread without the component cache and every page's
    /// component text is compared with the build's; the mismatch count is logged. Returns false when it cannot start now. Main thread.
    /// </summary>
    public bool VerifyComponents()
    {
        if (disposed || Plan.Stage != HandbookBuildStage.Done || components is not { } live || componentScan is not null)
        {
            return false;
        }
        ItemStack[] list = stacks;
        CookingRecipe[] meals = (mealRecipes ?? new List<CookingRecipe>()).ToArray();
        CookingRecipe[] pies = (CookingRecipe[]?)pieRecipes?.Clone() ?? Array.Empty<CookingRecipe>();
        List<HandbookComponentScan.SourceRecipe> sourced = ReadComponentSources();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (GuiHandbookPage page in pages.AllPages())
        {
            if (SafeCode(page) is { } code)
            {
                codes.Add(code);
            }
        }
        int build = Plan.Builds;
        // A build whose index was scanned in full compares two full scans: the component cache is not exercised then (TODO-0035).
        string origin = componentsFromCache
            ? "the build's index came from the component cache"
            : "the build's index came from a full scan, not the component cache, so this does not exercise the cache";
        var thread = new Thread(() =>
        {
            try
            {
                var watch = Stopwatch.StartNew();
                HandbookComponentScan.Outcome? outcome = new HandbookComponentScan(capi, logger, once, CancellationToken.None).Run(list, meals, pies, sourced);
                if (outcome is null)
                {
                    return;
                }
                var differ = new List<string>();
                foreach (string code in codes)
                {
                    if (!string.Equals(outcome.Index.Text(code), live.Text(code), StringComparison.Ordinal))
                    {
                        differ.Add(code);
                    }
                }
                if (differ.Count == 0 && outcome.Index.PageCount == live.PageCount)
                {
                    logger.Notification("Component verification (build {0}): {1} pages compared with a scan without the cache in {2} ms; 0 mismatches ({3}).",
                        build, codes.Count, watch.ElapsedMilliseconds, origin);
                }
                else
                {
                    logger.Warning("Component verification (build {0}): {1} pages compared with a scan without the cache in {2} ms; {3} differ ({4} vs {5} pages with components; {6}), first: {7}",
                        build, codes.Count, watch.ElapsedMilliseconds, differ.Count, live.PageCount, outcome.Index.PageCount, origin, string.Join(", ", differ.Take(10)));
                }
            }
            catch (Exception ex)
            {
                logger.Warning("[EvenBetterHandbook] component verification failed: {0}", ex);
            }
            finally
            {
                Interlocked.Decrement(ref backgroundWork);
            }
        })
        {
            IsBackground = true,
            Name = "EvenBetterHandbook component verification",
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
        logger.Notification("Component verification started: the recipes are scanned again without the cache in the background ({0}).",
            origin);
        return true;
    }

    /// <summary>
    /// Background thread: the component scan; publishes its result for the build <paramref name="buildId"/>, but only while
    /// <paramref name="scan"/> is still the current scan (a cancelled or replaced scan drops its result).
    /// </summary>
    private void ScanComponents(long buildId, HandbookComponentScan scan, ItemStack[] list, CookingRecipe[] meals, CookingRecipe[] pies,
        List<HandbookComponentScan.SourceRecipe> sourced, HandbookFingerprinter? fingerprinter, (string Directory, ulong ContextHash)? target,
        System.Func<string, ulong, HandbookComponentRecipes?>? reader)
    {
        long started = Stopwatch.GetTimestamp();
        ComponentResult result;
        try
        {
            HandbookComponentScan.CacheInput? cache = null;
            if (fingerprinter is not null && target is { } context)
            {
                cache = new HandbookComponentScan.CacheInput(fingerprinter, reader?.Invoke(context.Directory, context.ContextHash), context.Directory,
                    config.LogComponentKeyDump);
            }
            HandbookComponentScan.Outcome? outcome = scan.Run(list, meals, pies, sourced, cache);
            result = new ComponentResult(scan, buildId, outcome?.Index, scan.Summary, (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency,
                null, outcome?.FromCache ?? false, outcome?.NewCache, target, scan.KeyMs);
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
            componentsFromCache = result.FromCache;
            // Entries still in the batcher were made without the names: they must reach the index before the patch.
            batcher.Flush();
            indexer.EnqueuePatchComponents(built.Text);
            if (result.NewCache is { } links && result.Target is { } context && ComponentsWriter is { } writer)
            {
                writer(context.Directory, context.ContextHash, links);
            }
            logger.Notification("[EvenBetterHandbook] recipe component index: {0} pages with components in {1} ms ({2}; cache key {3} ms{4}), {5} ms after build {6} started.",
                built.PageCount, result.ElapsedMs, result.Summary, result.KeyMs,
                result.FromCache ? ", made from the component cache" : result.NewCache is not null ? ", component cache updated" : "", SinceBuildStartMs, Plan.Builds);
            HandbookLoadTimings.Metric(Plan.Builds, "components", SinceBuildStartMs, built.PageCount, result.ElapsedMs);
            HandbookLoadTimings.Metric(Plan.Builds, result.FromCache ? "componentsCached" : "componentsScanned", SinceBuildStartMs, built.PageCount,
                result.KeyMs);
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
        // TODO-0031: the replacing prefix must be on the builder (installed, or installed again after another mod's UnpatchAll), else
        // invoking it would run vanilla's whole page list builder in place of ours: no pass then.
        bool patched;
        try
        {
            patched = ForeignPagePass.EnsurePatched(harmony);
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] installing the page list prefix failed: {0}", ex.Message);
            patched = false;
        }
        if (patched && ForeignPagePass.Reinstalled && once.First("foreign-prefix-reinstalled"))
        {
            logger.Notification("[EvenBetterHandbook] EvenBetterHandbook's prefix on the handbook page list builder had been removed by another mod (Harmony UnpatchAll?) and was put back.");
        }
        if (!patched)
        {
            if (once.First("foreign-prefix-missing"))
            {
                logger.Notification("[EvenBetterHandbook] EvenBetterHandbook's prefix on the handbook page list builder is not in place and could not be put back (another mod removed Harmony patches?); {0} change the page list, which is skipped this build.",
                    string.Join(", ", ForeignPagePass.Owners()));
            }
            return false;
        }
        return true;
    }

    private void StartForeign()
    {
        if (HandbookLoadTimings.Active)
        {
            // Load timings: each foreign page list patch is measured on its own (per owner).
            ForeignPassProbe.EnsureProbes(harmony, logger, once);
        }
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
        bool measure = HandbookLoadTimings.Active;
        Interlocked.Increment(ref backgroundWork);
        Task.Run(() =>
        {
            ForeignResult result;
            var watch = Stopwatch.StartNew();
            List<ForeignOwnerTiming>? owners = measure ? new List<ForeignOwnerTiming>() : null;
            try
            {
                List<GuiHandbookPage> list = ForeignPagePass.Run(system, ours, owners);
                result = new ForeignResult(buildId, list, null, watch.ElapsedMilliseconds, owners);
            }
            catch (Exception ex)
            {
                result = new ForeignResult(buildId, null, ex, watch.ElapsedMilliseconds, owners);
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
        HandbookLoadTimings.Metric(Plan.Builds, "foreignPass", SinceBuildStartMs, result.Result?.Count, result.ElapsedMs);
        // The main thread's share so far: the page states read before the pass (and the pass's start).
        HandbookLoadTimings.Metric(Plan.Builds, "foreignStates", SinceBuildStartMs, foreignBefore.Length, StageWorkMs(HandbookBuildStage.ForeignPages));
        LogForeignOwners(result);
        IReadOnlyList<string> owners = ForeignPagePass.Owners();
        if (result.Error is ForeignPagePass.PrefixMissingException)
        {
            // Removed between the start and the call: nothing ran (vanilla's body never runs in place of ours).
            if (once.First("foreign-prefix-missing"))
            {
                logger.Notification("[EvenBetterHandbook] EvenBetterHandbook's prefix on the handbook page list builder was removed (another mod removed Harmony patches?); {0} change the page list, which is skipped this build.",
                    string.Join(", ", owners));
            }
            ClearForeignStates();
            Plan.ForeignPagesDone(changedList: false);
            Finish();
            return;
        }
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
        int hidden = KeepRemovedItemPages(diff.Removed);
        logger.Notification("[EvenBetterHandbook] other mods' handbook page patches ({0}) changed the page list: {1} added, {2} removed{3}; re-indexing.",
            string.Join(", ", owners), diff.Added.Count, diff.Removed.Count, diff.Reordered ? ", reordered" : "");
        if (hidden > 0)
        {
            logger.VerboseDebug("[EvenBetterHandbook] build {0}: {1} of the removed pages are item pages the handbook cache keeps hidden (made from the cache next time; the page list patches decide again).",
                Plan.Builds, hidden);
        }
        Plan.ForeignPagesDone(changedList: true);
        reindexList = pages.AllPages();
        reindexOrders = null;
        cursor = 0;
        Plan.SetProgress(0, reindexList.Count);
    }

    /// <summary>
    /// Load timings: one metric per foreign page list patch owner (<c>foreignPass.&lt;owner&gt;</c>, durMs = its time, pages = the list size
    /// after it) and a line with what it did to the list. Several patches of one owner are summed. Main thread.
    /// </summary>
    private void LogForeignOwners(ForeignResult result)
    {
        if (result.Owners is not { Count: > 0 } timings)
        {
            return;
        }
        var byOwner = new Dictionary<string, (double Ms, int After, int Added, int Removed, int SameCode, bool Replaced, bool Reordered, int Patches)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (ForeignOwnerTiming timing in timings)
        {
            if (!byOwner.TryGetValue(timing.Owner, out var sum))
            {
                order.Add(timing.Owner);
                sum = (0, -1, 0, 0, 0, false, false, 0);
            }
            byOwner[timing.Owner] = (sum.Ms + timing.ElapsedMs, timing.CountAfter >= 0 ? timing.CountAfter : sum.After, sum.Added + timing.Added,
                sum.Removed + timing.Removed, sum.SameCode + timing.SameCodeReplaced, sum.Replaced || timing.ListReplaced, sum.Reordered || timing.Reordered,
                sum.Patches + 1);
        }
        foreach (string owner in order)
        {
            var sum = byOwner[owner];
            HandbookLoadTimings.Metric(Plan.Builds, HandbookTimingFormat.MetricName("foreignPass", owner), SinceBuildStartMs,
                sum.After >= 0 ? sum.After : null, (long)Math.Round(sum.Ms));
            logger.Notification("[EvenBetterHandbook] load timings: the page list patch of {0} ({1} method{2}) took {3:0} ms: {4} pages added, {5} removed ({6} replaced under the same page code){7}{8}; {9} pages after it.",
                owner, sum.Patches, sum.Patches == 1 ? "" : "s", sum.Ms, sum.Added, sum.Removed, sum.SameCode, sum.Replaced ? ", list replaced" : "",
                sum.Reordered ? ", reordered" : "", sum.After >= 0 ? sum.After.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?");
        }
    }

    /// <summary>
    /// DES-0002 P3b: of the pages the foreign pass removed (<paramref name="removed"/>, the list applied already), the real item pages
    /// whose page code no page of the new list has are kept for the cache as hidden entries, with the entry they had when first indexed
    /// (the constructor's texts, or the cached ones the factory used): the next load makes them from the cache (no constructor) and the
    /// foreign pass, which always runs over them, decides again. A stub, an item page another mod made, and a page whose code changed while
    /// it was built are not kept. Returns how many were kept. Main thread.
    /// </summary>
    private int KeepRemovedItemPages(IReadOnlyList<GuiHandbookPage> removed)
    {
        int kept = 0;
        foreach (GuiHandbookPage page in removed)
        {
            if (page is GuiHandbookItemStackPage removedPage)
            {
                // Out of the list: not waited for (heal on open), so the retired page is not held until the next build.
                unverified.Remove(removedPage);
            }
            if (page is not GuiHandbookItemStackPage || SafeCode(page) is not { } code || pages.Knows(code) || unstableCodes.Contains(code)
                || !realItemPages.Contains(code) || !firstEntries.TryGetValue(code, out HandbookEntry? first))
            {
                continue;
            }
            // Component names depend on when the component index arrived: left out, so the hidden entry does not change from load to
            // load (it is never indexed; a page shown again is indexed live).
            if (hiddenItemPages.TryAdd(code, first with { Components = "" }))
            {
                kept++;
            }
        }
        return kept;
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
                if (page is GuiHandbookItemStackPage && firstEntries.TryGetValue(entry.Key, out HandbookEntry? first)
                    && string.Equals(first.Title, entry.Title, StringComparison.Ordinal) && string.Equals(first.Body, entry.Body, StringComparison.Ordinal))
                {
                    realItemPages.Add(entry.Key);
                }
                else if (page is GuiHandbookItemStackPage or StackStubPage)
                {
                    // A stub, an item page another mod added, or one whose texts the foreign pass changed in place: its text is not
                    // (only) the constructor's, so the cache keeps it without a fingerprint (never made by the factory, always built).
                    if (realItemPages.Remove(entry.Key) && page is GuiHandbookItemStackPage)
                    {
                        foreignTextChanges++;
                    }
                    factoryItemPages.Remove(entry.Key);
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
        HandbookLoadTimings.Metric(Plan.Builds, "reindex", SinceBuildStartMs, reindexList.Count,
            StageWorkMs(HandbookBuildStage.Reindex) + (Stopwatch.GetTimestamp() - (deadline - budgetTicks)) * 1000 / Stopwatch.Frequency);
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
        firstEntries.Clear();
        if (foreignTextChanges > 0)
        {
            logger.VerboseDebug("[EvenBetterHandbook] build {0}: other mods' handbook page patches changed the texts of {1} item pages; the cache keeps them without a fingerprint (always built by the constructor).",
                Plan.Builds, foreignTextChanges);
            foreignTextChanges = 0;
        }
        ReplaceStaleCachedEntries();
        indexer.EnqueueDeleteStale(Plan.FinalGeneration);
        indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady);
        logger.Notification("[EvenBetterHandbook] handbook build {0} finished in {1} ms: {2} pages{3}.", Plan.Builds,
            SinceBuildStartMs, pages.Count, failures > 0 ? ", " + failures + " left out (see above)" : "");
        HandbookLoadTimings.Metric(Plan.Builds, "build", SinceBuildStartMs, pages.Count);
        if (storeLoad is { } load)
        {
            HandbookLoadTimings.Resume(Plan.Builds, SinceBuildStartMs, new HandbookResumeCounts(load.State.ToString().ToLowerInvariant(), resumedPages,
                factoryCount - resumedPages, constructedCount, resumedNames, titleCounts[TitleLive], ingredientCounts.Resumed, ingredientCounts.Cached,
                ingredientCounts.Built));
        }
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
        CancelRecipes();
        CancelComponents();
        lock (foreignGate)
        {
            foreignBuildId = 0;
            foreignResult = null;
        }
        DrainBuilt();
        DrainRecipeQueue();
        batcher.Clear();
        pendingCached.Clear();
        cachedStubs.Clear();
        firstEntries.Clear();
        hiddenItemPages.Clear();
        unverified.Clear();
        unsaved.Clear();
        pieSource = null;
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
