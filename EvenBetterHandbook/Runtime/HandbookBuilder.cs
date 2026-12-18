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
/// <c>World.Rand</c> and the ObjectCache).</item>
/// <item>ItemPages: a background worker builds <c>new GuiHandbookItemStackPage(capi, stack)</c> per stack (vanilla built them on a
/// worker too) and publishes them through a concurrent queue; the main thread drains it, swaps each stub for its page and indexes
/// the full text.</item>
/// <item>ForeignPages (only when another mod patches vanilla's page list builder and the config allows it): the builder runs once on a
/// worker over our list (<see cref="ForeignPagePass"/>); the difference is applied on the main thread and the whole list is
/// re-indexed in the final order (Reindex).</item>
/// </list>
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

    // Foreign pass.
    private sealed record ForeignResult(long BuildId, List<GuiHandbookPage>? Result, Exception? Error);
    private GuiHandbookPage[] foreignBefore = Array.Empty<GuiHandbookPage>();
    private volatile ForeignResult? foreignResult;
    private List<GuiHandbookPage> reindexList = new();

    private bool disposed;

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
            current.Add(entry with { Order = HandbookOrder.Stack(cached.Index) });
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
        batcher.Clear();
        Plan.OnBuild();
        stacks = allStacks ?? Array.Empty<ItemStack>();
        pages.BeginBuild(customPages, stacks.Length);
        cursor = -customPages.Count; // negative: custom pages first, then stacks from 0
        mealRecipes = null;
        pieRecipes = null;
        foreignResult = null;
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
        if (disposed || !Plan.IsBuilding)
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
        thread.Start();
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
                try
                {
                    builtQueue.Enqueue(new Built(buildId, i, new GuiHandbookItemStackPage(capi, stack) { Visible = true }, null));
                }
                catch (Exception ex)
                {
                    builtQueue.Enqueue(new Built(buildId, i, null, ex));
                }
            }
        }
        catch (Exception ex)
        {
            builtQueue.Enqueue(new Built(buildId, -1, null, ex));
        }
        finally
        {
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
                    batcher.Add(entry);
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
        Task.Run(() =>
        {
            try
            {
                foreignResult = new ForeignResult(buildId, ForeignPagePass.Run(system, ours), null);
            }
            catch (Exception ex)
            {
                foreignResult = new ForeignResult(buildId, null, ex);
            }
        });
    }

    private void StepForeign()
    {
        if (foreignResult is not { } result)
        {
            return;
        }
        foreignResult = null;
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
        indexer.EnqueueDeleteStale(Plan.FinalGeneration);
        indexer.EnqueueMilestone(HandbookSearchPhase.FullTextReady);
        logger.Notification("[EvenBetterHandbook] handbook build {0} finished in {1} ms: {2} pages{3}.", Plan.Builds,
            capi.ElapsedMilliseconds - buildStartedMs, pages.Count, failures > 0 ? ", " + failures + " left out (see above)" : "");
        Revision++;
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
        CancelWorker();
        while (builtQueue.TryDequeue(out Built? built))
        {
            try
            {
                built.Page?.Dispose();
            }
            catch (Exception)
            {
            }
        }
        batcher.Clear();
    }
}
