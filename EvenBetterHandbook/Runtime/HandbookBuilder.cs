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
/// re-indexed in the final order (Reindex).</item>
/// </list>
/// Alongside the item pages (from the end of the recipe stage, never alongside the recipe stage's main-thread work), a background scan
/// builds the recipe component index (<see cref="HandbookComponentScan"/>); when it arrives, every entry indexed so far gets its
/// component names (<see cref="HandbookIndexer.EnqueuePatchComponents"/>) and every later entry carries them. It may outlast the page
/// build (status "components").
/// Each build's work is tagged with its build id: a rebuild cancels the running worker and drops stale results. At the end the
/// indexer deletes every entry older than the build's final generation and reaches the full-text milestone.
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
    private sealed record ForeignResult(long BuildId, List<GuiHandbookPage>? Result, Exception? Error);
    private GuiHandbookPage[] foreignBefore = Array.Empty<GuiHandbookPage>();
    private readonly object foreignGate = new();
    private long foreignBuildId; // the build whose foreign pass may publish a result (under foreignGate)
    private ForeignResult? foreignResult; // under foreignGate
    private List<GuiHandbookPage> reindexList = new();

    /// <summary>
    /// Item pages indexed with their cached full text (<see cref="ApplyCache"/>) whose live entry has not been indexed yet in this build,
    /// by page code. Whatever is left when the build finishes (the live page could not be built or read) loses its stale cached text.
    /// </summary>
    private readonly Dictionary<string, HandbookEntry> pendingCached = new(StringComparer.Ordinal);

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
        budgetTicks = (long)(config.FrameBudgetMs * Stopwatch.Frequency / 1000.0);
        batcher = new HandbookBatcher<HandbookEntry>(config.IndexBatchSize, batch => indexer.Enqueue(batch, batchGeneration));
    }

    public HandbookBuildPlan Plan { get; } = new();

    /// <summary>Increments whenever the build moved on (stage, progress, pages).</summary>
    public int Revision { get; private set; }

    /// <summary>The number of handbook stacks of the current build.</summary>
    public int StackCount => stacks.Length;

    /// <summary>
    /// Puts a loaded index cache into the running build (main thread): every cached item page whose slot is still empty gets a cheap
    /// stub (<see cref="HandbookPages.AddCachedStub"/>) and, like an item whose stub the titles pass made already, its cached full-text
    /// entry with this build's generation (the titles pass then leaves it alone; the item page worker replaces it with the live text).
    /// Cached entries of pages that do not exist yet (recipe and mod pages) go in with generation 0: hidden until their live page
    /// exists (the search only lists pages that exist), replaced by the live entry, and deleted when the build finishes if no live page
    /// came. Live pages (custom pages, item pages already built) keep their own entries. Returns false (dropped) when another build
    /// runs by now or this one is past the item pages.
    /// </summary>
    public bool ApplyCache(HandbookCacheLoad load)
    {
        if (disposed || load.BuildId != Plan.BuildId || !Plan.MarkFromCache())
        {
            return false;
        }
        long started = Stopwatch.GetTimestamp();
        // Entries queued before must not land after (and overwrite) the cached full text.
        batcher.Flush();
        var current = new List<HandbookEntry>(load.Stacks.Count);
        int skipped = 0;
        foreach (HandbookCachedStack cached in load.Stacks)
        {
            HandbookEntry entry = cached.Entry;
            StackStubPage? stub = pages.AddCachedStub(cached.Index, cached.Stack, entry.Key, entry.IsDuplicate, entry.SearchWeight - 1f);
            if (stub is null || !ReferenceEquals(pages.Get(entry.Key), stub))
            {
                skipped++;
                continue;
            }
            HandbookEntry placed = entry with { Order = HandbookOrder.Stack(cached.Index) };
            current.Add(placed);
            pendingCached[placed.Key] = placed;
        }
        var hidden = new List<HandbookEntry>(load.Others.Count);
        foreach (HandbookEntry entry in load.Others)
        {
            if (!pages.Knows(entry.Key))
            {
                hidden.Add(entry);
            }
        }
        int size = Math.Max(1, batcher.Size);
        for (int i = 0; i < current.Count; i += size)
        {
            indexer.Enqueue(current.GetRange(i, Math.Min(size, current.Count - i)), Plan.Generation);
        }
        for (int i = 0; i < hidden.Count; i += size)
        {
            indexer.Enqueue(hidden.GetRange(i, Math.Min(size, hidden.Count - i)), 0);
        }
        long applyMs = (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
        logger.Notification("[EvenBetterHandbook] index cache loaded: {0} item pages and {1} other pages searchable at once ({2} live already), read in {3} ms, applied in {4} ms, {5} ms after build {6} started.",
            current.Count, hidden.Count, skipped + (load.Others.Count - hidden.Count), load.ElapsedMs, applyMs, capi.ElapsedMilliseconds - buildStartedMs, Plan.Builds);
        Revision++;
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
        foreignBefore = Array.Empty<GuiHandbookPage>();
        reindexList = new List<GuiHandbookPage>();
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
        if (Plan.ComponentsPending)
        {
            StepComponents();
        }
        if (!Plan.IsBuilding)
        {
            return;
        }
        try
        {
            long deadline = Stopwatch.GetTimestamp() + budgetTicks;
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
                    StepForeign();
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
            custom.Count + stacks.Length, capi.ElapsedMilliseconds - buildStartedMs, Plan.Builds);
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
            stacks.Length, capi.ElapsedMilliseconds - buildStartedMs, Plan.Builds);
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
        var cancel = new CancellationTokenSource();
        componentsCancel = cancel;
        long buildId = Plan.BuildId;
        ItemStack[] list = stacks;
        CookingRecipe[] meals = (mealRecipes ?? new List<CookingRecipe>()).ToArray();
        CookingRecipe[] pies = (CookingRecipe[]?)pieRecipes?.Clone() ?? Array.Empty<CookingRecipe>();
        var scan = new HandbookComponentScan(capi, logger, once, cancel.Token);
        lock (componentGate)
        {
            componentScan = scan;
            componentResult = null;
        }
        Plan.ComponentsStarted();
        var thread = new Thread(() => ScanComponents(buildId, scan, list, meals, pies))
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
    private void ScanComponents(long buildId, HandbookComponentScan scan, ItemStack[] list, CookingRecipe[] meals, CookingRecipe[] pies)
    {
        long started = Stopwatch.GetTimestamp();
        ComponentResult result;
        try
        {
            HandbookComponentIndex? built = scan.Run(list, meals, pies);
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
                built.PageCount, result.ElapsedMs, result.Summary, capi.ElapsedMilliseconds - buildStartedMs, Plan.Builds);
        }
        catch (Exception ex)
        {
            Plan.ComponentsFinished();
            logger.Warning("[EvenBetterHandbook] applying the recipe component index failed: {0}", ex);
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
        List<GuiHandbookPage> ours = pages.AsyncPages();
        foreignBefore = ours.ToArray();
        long buildId = Plan.BuildId;
        lock (foreignGate)
        {
            foreignBuildId = buildId;
            foreignResult = null;
        }
        Interlocked.Increment(ref backgroundWork);
        Task.Run(() =>
        {
            ForeignResult result;
            try
            {
                result = new ForeignResult(buildId, ForeignPagePass.Run(system, ours), null);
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

    private void StepForeign()
    {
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
        IReadOnlyList<string> owners = ForeignPagePass.Owners();
        if (result.Error is { } error || result.Result is null)
        {
            logger.Warning("[EvenBetterHandbook] other mods' handbook page patches ({0}) failed on EvenBetterHandbook's page list; their changes are left out: {1}",
                string.Join(", ", owners), result.Error);
            Plan.ForeignPagesDone(changedList: false);
            Finish();
            return;
        }
        HandbookListDiff<GuiHandbookPage> diff = HandbookListDiff<GuiHandbookPage>.Compute(foreignBefore, result.Result);
        foreignBefore = Array.Empty<GuiHandbookPage>();
        if (diff.IsEmpty)
        {
            logger.VerboseDebug("[EvenBetterHandbook] other mods' handbook page patches ({0}) left the page list unchanged.", string.Join(", ", owners));
            Plan.ForeignPagesDone(changedList: false);
            Finish();
            return;
        }
        pages.ApplyForeign(result.Result, diff.Removed);
        logger.Notification("[EvenBetterHandbook] other mods' handbook page patches ({0}) changed the page list: {1} added, {2} removed{3}; re-indexing.",
            string.Join(", ", owners), diff.Added.Count, diff.Removed.Count, diff.Reordered ? ", reordered" : "");
        Plan.ForeignPagesDone(changedList: true);
        reindexList = pages.AllPages();
        cursor = 0;
        Plan.SetProgress(0, reindexList.Count);
    }

    private void StepReindex(long deadline)
    {
        batchGeneration = Plan.ReindexGeneration;
        while (cursor < reindexList.Count)
        {
            int index = cursor++;
            if (Entry(reindexList[index], index) is { } entry)
            {
                batcher.Add(entry);
                pendingCached.Remove(entry.Key);
            }
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Progress(cursor, reindexList.Count);
                return;
            }
        }
        batcher.Flush();
        reindexList = new List<GuiHandbookPage>();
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
            capi.ElapsedMilliseconds - buildStartedMs, pages.Count, failures > 0 ? ", " + failures + " left out (see above)" : "");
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
            ItemStack? stack = (page as GuiHandbookItemStackPage)?.Stack ?? (page as StackStubPage)?.Stack;
            HandbookComponentIndex? names = components;
            return new HandbookEntry
            {
                Key = code,
                Title = text.Title ?? "",
                Body = text.Text ?? "",
                Kind = HandbookKinds.FromCategoryCode(category),
                CategoryCode = category,
                Domain = stack?.Collectible?.Code?.Domain ?? "",
                CreativeTabs = stack is null ? Array.Empty<string>() : VanillaHandbook.CreativeTabs(stack.Collectible),
                IsDuplicate = page.IsDuplicate,
                Order = order,
                SearchWeight = 1f + page.SearchWeightOffset,
                Visible = page.Visible,
                IsItemPage = stack?.Collectible is not null,
                Components = names?.Text(code) ?? "",
            };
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
