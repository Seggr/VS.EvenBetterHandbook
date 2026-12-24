using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// The page index of one world (DES-0005): loaded in the background after the handbook's stacks are there, then asked which stacks and
/// recipes an item's page needs. It is only ever a shorter way to the same page: while it is not ready, does not know, or failed, the caller
/// gets a reason and uses the full lists. Main thread, except its workers.
/// </summary>
internal sealed class PageIndexService : IDisposable
{
    /// <summary>How many pages' stack lists are kept.</summary>
    private const int KeptLists = 200;

    /// <summary>How often the index is made again because a mod patched or changed recipes after it was ready; then it stays off.</summary>
    private const int MaxRenewals = 5;

    /// <summary>Process-wide: the workers of one index after the other, so a world's load sees what the last world saved.</summary>
    private static Task tail = Task.CompletedTask;

    private static readonly object TailGate = new();

    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly HandbookConfig config;
    private readonly Dictionary<int, ItemStack[]> lists = new();
    private readonly Dictionary<PageFullListReason, int> fullLists = new();
    private readonly string root;
    private int asked;
    private int renewals;
    private (int Build, long SinceBuildMs, long At) begun;
    private Run? run;
    private PageIndexResult? ready;
    private bool failed;

    /// <summary>One load and where it is.</summary>
    private sealed class Run
    {
        public required ItemStack[] Stacks;
        public required int Build;
        public required long SinceBuildMs;
        public required bool Again;
        public readonly long Started = Stopwatch.GetTimestamp();
        public readonly CancellationTokenSource Cancel = new();
        public PageIndexBuild? Work;
        public PageIndexResult? Result;

        /// <summary>Set last by whoever hands the run over: the main thread and the worker never have it at the same time.</summary>
        public volatile Stage Stage = Stage.Restoring;

        public long ElapsedMs => (Stopwatch.GetTimestamp() - Started) * 1000 / Stopwatch.Frequency;

        public long SinceBuild => SinceBuildMs + ElapsedMs;
    }

    private enum Stage
    {
        /// <summary>The worker reads what is saved.</summary>
        Restoring,

        /// <summary>The main thread asks for the rest.</summary>
        Asking,

        /// <summary>The worker makes the maps.</summary>
        Finishing,

        /// <summary>The main thread has to take the result.</summary>
        Finished,

        Failed,
    }

    /// <param name="root">The folder of every page index; null: the one in the game's cache folder.</param>
    public PageIndexService(ICoreClientAPI capi, ILogger logger, HandbookOnceLog once, HandbookConfig config, string? root = null)
    {
        this.root = root ?? Path.Combine(GamePaths.Cache, EvenBetterHandbookModSystem.ModId, "page-index");
        this.capi = capi;
        this.logger = logger;
        this.once = once;
        this.config = config;
        Feed = new PageFeed(StacksFor, RecipesFor) { MealStacks = StacksForMeal, Uses = UsesNow };
    }

    /// <summary>Whether <see cref="StacksFor"/> and <see cref="RecipesFor"/> can answer.</summary>
    public bool IsReady => ready is not null;

    /// <summary><see cref="StacksFor"/> and <see cref="RecipesFor"/>, for the page builder.</summary>
    public PageFeed Feed { get; }

    /// <summary>What the load that made the index did; null before.</summary>
    public HandbookPageIndexCounts? Counts { get; private set; }

    // ---------- loading ----------

    /// <summary>
    /// Starts over for <paramref name="stacks"/>, the handbook's stack array (<c>handbookallstacks</c>): the index is only valid for this
    /// very array. Never throws.
    /// </summary>
    /// <param name="stacks">The array.</param>
    /// <param name="build">The number of the handbook build (load timings).</param>
    /// <param name="sinceBuildMs">How long ago that build started.</param>
    public void Begin(ItemStack[] stacks, int build, long sinceBuildMs)
    {
        renewals = 0;
        Begin(stacks, build, sinceBuildMs, again: false);
    }

    private void Begin(ItemStack[] stacks, int build, long sinceBuildMs, bool again)
    {
        Stop();
        failed = false;
        begun = (build, sinceBuildMs, Stopwatch.GetTimestamp());
        try
        {
            var next = new Run { Stacks = stacks, Build = build, SinceBuildMs = sinceBuildMs, Again = again };
            var store = new PageIndexStore(root, PageFactHasher.FolderKey(), DateTime.UtcNow, StoreFailed);
            PageIndexBuild work = next.Work = new PageIndexBuild(capi, logger, once, store, stacks, config.LogPageIndexKeyDump, next.Cancel.Token);
            run = next;
            Work(next, () =>
            {
                work.Restore();
                HandbookLoadTimings.Metric(next.Build, "pageIndexLoad", next.SinceBuild, null, work.RestoreMs);
                if (work.HasQuestions)
                {
                    next.Stage = Stage.Asking;
                }
                else
                {
                    Finish(next);
                }
            });
        }
        catch (Exception ex)
        {
            Disable(ex);
        }
    }

    /// <summary>
    /// Whether facts are missing, or nobody knows yet, and the main thread did not read them so far: no worker should start on the handbook's
    /// stacks meanwhile (<see cref="HandbookBuilder.HoldRecipes"/>). True at every start until each item was hashed and its facts looked up;
    /// false from then on when all of them were on disk.
    /// </summary>
    public bool WantsQuiet => run is { Work: { } work, Stage: Stage.Restoring or Stage.Asking } && (!work.FactsKnown || work.HasMissingFacts);

    /// <summary>Whether the main thread still has facts to read: that waits for the workers of the handbook's build.</summary>
    public bool HasQuestions => run is { Work.HasMissingFacts: true, Stage: Stage.Asking };

    /// <summary>
    /// The main thread's share, once per frame: at most <paramref name="budgetTicks"/> <see cref="Stopwatch"/> ticks, but one question. True:
    /// it asked something, so the frame has had its share.
    /// </summary>
    /// <param name="budgetTicks">The time it may take.</param>
    /// <param name="quiet">No worker of the handbook's build goes through its stacks (<see cref="HandbookBuilder.IsQuiet"/>): reading facts
    /// waits for that, however long it takes. It does not wait for the pages, which take minutes.</param>
    public bool Step(long budgetTicks, bool quiet)
    {
        if (run is not { } current)
        {
            return false;
        }
        try
        {
            switch (current.Stage)
            {
                case Stage.Asking when quiet || !current.Work!.HasMissingFacts:
                    if (current.Work!.Ask(Stopwatch.GetTimestamp() + budgetTicks))
                    {
                        HandbookLoadTimings.Metric(current.Build, "pageIndexGather", current.SinceBuild, null, current.Work.AskMs);
                        current.Stage = Stage.Finishing;
                        Work(current, () => Finish(current));
                    }
                    return true;
                case Stage.Finished:
                    run = null;
                    Take(current);
                    break;
                case Stage.Failed:
                    run = null;
                    failed = true;
                    break;
            }
        }
        catch (Exception ex)
        {
            Disable(ex);
        }
        return false;
    }

    /// <summary>Worker: the maps, then (the index may be used already) the files.</summary>
    private void Finish(Run current)
    {
        PageIndexBuild work = current.Work!;
        current.Result = work.Finish();
        HandbookLoadTimings.PageIndex(current.Build, current.SinceBuild, work.Counts);
        HandbookLoadTimings.Metric(current.Build, "pageIndexReady", current.SinceBuild, work.Counts.Items, work.MapsMs.Recipes + work.MapsMs.Model);
        HandbookPageIndexCounts counts = work.Counts;
        logger.Notification("Page index: Ready {0} ms after it was started: facts of {1} items from disk, {2} read from the game ({3} ms); {4} ingredients from disk, {5} matched; of {6} handbook stacks {7} are on every page, {8} of them because something about them is not known. Restoring took {9} ms ({12}), the maps {10} ms for recipes and {11} ms for items.",
            current.ElapsedMs, counts.Restored, counts.Recomputed, work.AskMs, counts.Ingredients - counts.Matched, counts.Matched, counts.Stacks,
            counts.AlwaysStacks, counts.UnknownStacks, work.RestoreMs, work.MapsMs.Recipes, work.MapsMs.Model, work.RestoreParts);
        current.Stage = Stage.Finished;
        work.Save();
        HandbookLoadTimings.Metric(current.Build, "pageIndexSave", current.SinceBuild, null, work.SaveMs);
    }

    private void Take(Run current)
    {
        if (current.Work!.IsStale)
        {
            if (current.Again)
            {
                logger.Notification("Page index: Not used, other mods keep changing what it is made from; pages are built from the full lists (this is not an error).");
                failed = true;
                return;
            }
            logger.VerboseDebug("Page index: Another mod changed what it is made from meanwhile; it is made again.");
            Begin(current.Stacks, current.Build, current.SinceBuild, again: true);
            return;
        }
        Counts = current.Work.Counts;
        ready = current.Result;
        if (ready is { PlainCrafting: { } plainCrafting })
        {
            ready.Outputs = ReadOutputs(current, ready.PlainEquality, plainCrafting);
        }
    }

    /// <summary>The outputs of items used in many recipes: usable now, what was saved comes when a worker has read it.</summary>
    private PageOutputs ReadOutputs(Run current, IReadOnlySet<CollectibleObject> plainEquality, IReadOnlySet<CollectibleObject> plainCrafting)
    {
        PageIndexBuild work = current.Work!;
        void Quietly(string what, Action action) => Queue(() =>
        {
            try
            {
                action();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                logger.VerboseDebug("Page index: {0} the outputs of items used in many recipes failed: {1}", what, ex);
            }
        });
        var outputs = new PageOutputs(capi, plainEquality, plainCrafting,
            table =>
            {
                PageOutputsEntry[] entries = table.TakeChanges();
                Quietly("Saving", () => work.SaveOutputs(entries));
            },
            item => logger.VerboseDebug("Page index: The recipes using {0} made other stacks than before; they are asked again.", item));
        Quietly("Reading", () =>
        {
            outputs.Saved = work.ReadOutputs();
            HandbookLoadTimings.Metric(current.Build, "pageIndexOutputs", current.SinceBuild, null, work.OutputsMs);
        });
        return outputs;
    }

    /// <summary>Queues <paramref name="work"/> after the workers queued before; a failure ends <paramref name="current"/>.</summary>
    private void Work(Run current, Action work)
    {
        void Guarded()
        {
            try
            {
                if (!current.Cancel.IsCancellationRequested)
                {
                    work();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Warn(ex);
                current.Stage = Stage.Failed;
            }
        }
        Queue(Guarded);
    }

    private static void Queue(Action work)
    {
        lock (TailGate)
        {
            tail = tail.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Ends a running load (what it asked already is saved) and forgets the index.</summary>
    private void Stop()
    {
        ready?.Outputs?.SaveRest();
        ready = null;
        Counts = null;
        lists.Clear();
        if (run is not { } current)
        {
            return;
        }
        run = null;
        current.Cancel.Cancel();
        if (current is { Stage: Stage.Asking or Stage.Finishing, Work: { } work })
        {
            // After whatever its worker still does.
            Queue(() =>
            {
                try
                {
                    work.Save();
                }
                catch (Exception ex)
                {
                    logger.VerboseDebug("Page index: Saving after a cancelled load failed: {0}", ex.Message);
                }
            });
        }
    }

    private void Disable(Exception ex)
    {
        Stop();
        failed = true;
        Warn(ex);
    }

    private void Warn(Exception ex)
    {
        if (once.First("page-index-failed"))
        {
            logger.Warning("Page index: Making it failed; pages are built from the full lists: {0}", ex);
        }
        else
        {
            logger.VerboseDebug("Page index: Making it failed: {0}", ex);
        }
    }

    private void StoreFailed(string path, string what)
    {
        if (once.First("page-index-file"))
        {
            logger.Warning("Page index: Using {0} failed; what it holds is made again: {1}", path, what);
        }
        else
        {
            logger.VerboseDebug("Page index: Using {0} failed: {1}", path, what);
        }
    }

    // ---------- answers ----------

    /// <summary>
    /// The index when it still holds: a mod may patch what the facts come from, or change the recipes, at any time. Then it is made again,
    /// a few times per handbook build. Costs a fraction of a millisecond, so every page asks.
    /// </summary>
    private PageIndexResult? Current(out PageFullListReason reason)
    {
        if (ready is { } index && (index.Patches != PageCodeReview.PatchState() || !PageCodeReview.AreCurrent(index.OverridePatches) || !index.Lists.IsCurrent(capi)))
        {
            if (++renewals > MaxRenewals)
            {
                Stop();
                failed = true;
                logger.Notification("Page index: Not used any more, other mods keep changing what it is made from; pages are built from the full lists (this is not an error).");
            }
            else
            {
                logger.VerboseDebug("Page index: Another mod changed what it is made from; it is made again.");
                Begin(index.Stacks, begun.Build, begun.SinceBuildMs + (long)Stopwatch.GetElapsedTime(begun.At).TotalMilliseconds, again: false);
            }
        }
        reason = failed ? PageFullListReason.Unavailable : PageFullListReason.NotReady;
        return ready;
    }

    /// <summary>
    /// The stacks the page of <paramref name="stack"/> needs, a subset of <paramref name="allStacks"/> in the same order; or null and why the
    /// page needs all of them. That holds for the game's own page builder: what other mods' patches on it mean is for the caller to know
    /// (<see cref="PagePatchReview"/>). Main thread. Never throws.
    /// </summary>
    public (ItemStack[]? Stacks, PageFullListReason Reason) StacksFor(ItemStack[]? allStacks, ItemStack? stack)
    {
        return Answer((out ItemStack[]? found) => Find(allStacks, stack, out found), stack?.Collectible?.Code);
    }

    /// <summary>
    /// The stacks the meal or pie page of <paramref name="recipe"/> needs: every item that may fit one of its ingredients. Otherwise like
    /// <see cref="StacksFor"/>.
    /// </summary>
    public (ItemStack[]? Stacks, PageFullListReason Reason) StacksForMeal(ItemStack[]? allStacks, CookingRecipe? recipe)
        => Answer((out ItemStack[]? found) => FindForMeal(allStacks, recipe, out found), recipe?.Code);

    private delegate PageFullListReason Question(out ItemStack[]? found);

    private (ItemStack[]? Stacks, PageFullListReason Reason) Answer(Question question, object? page)
    {
        ItemStack[]? found = null;
        PageFullListReason reason;
        try
        {
            reason = question(out found);
        }
        catch (Exception ex)
        {
            reason = PageFullListReason.Failed;
            AnswerFailed(ex);
        }
        asked++;
        if (reason != PageFullListReason.None)
        {
            fullLists[reason] = fullLists.GetValueOrDefault(reason) + 1;
            logger.VerboseDebug("Page index: The page of {0} is built from the full stack list ({1}).", page, reason);
            return (null, reason);
        }
        return (found, reason);
    }

    private PageFullListReason FindForMeal(ItemStack[]? allStacks, CookingRecipe? recipe, out ItemStack[]? found)
    {
        found = null;
        if (Current(out PageFullListReason reason) is not { } index)
        {
            return reason;
        }
        if (!ReferenceEquals(allStacks, index.Stacks))
        {
            return PageFullListReason.OtherList;
        }
        if (index.Cooking?.ItemsOf(recipe) is not { } items)
        {
            return PageFullListReason.UnknownIngredient;
        }
        found = Array.ConvertAll(index.Model.PositionsOf(items), p => index.Stacks[p]);
        return PageFullListReason.None;
    }

    private PageFullListReason Find(ItemStack[]? allStacks, ItemStack? stack, out ItemStack[]? found)
    {
        found = null;
        if (Current(out PageFullListReason reason) is not { } index)
        {
            return reason;
        }
        if (!ReferenceEquals(allStacks, index.Stacks))
        {
            return PageFullListReason.OtherList;
        }
        if (stack?.Collectible is not { Code: not null } collectible)
        {
            return PageFullListReason.NotListed;
        }
        int number = index.Model.NumberOf(PageIndexBuild.KeyOf(collectible));
        // A variant that is no handbook stack may do things the item's handbook stacks do not.
        if (number < 0 || !index.StacksOf[number].Exists(s => s.Equals(capi.World, stack, GlobalConstants.IgnoredStackAttributes)))
        {
            return PageFullListReason.NotListed;
        }
        if (collectible.GetCollectibleInterface<ICustomHandbookPageContent>() is { } custom && custom.GetType() != typeof(BlockFruitTreeBranch))
        {
            return PageFullListReason.CustomContent;
        }
        if (lists.TryGetValue(number, out found))
        {
            return PageFullListReason.None;
        }
        PageSelection selection = index.Model.Select(number);
        if (selection.Reason != PageFullListReason.None)
        {
            return selection.Reason;
        }
        if (lists.Count >= KeptLists)
        {
            lists.Clear();
        }
        found = lists[number] = Array.ConvertAll(selection.Positions, p => index.Stacks[p]);
        return PageFullListReason.None;
    }

    /// <summary>
    /// The grid recipes "Created by" can show on the page of <paramref name="stack"/>, in the order of <paramref name="all"/>: the game's own
    /// test still has to pick from them. Null and a reason: it needs all of them. Main thread. Never throws.
    /// </summary>
    public (List<GridRecipe>? Recipes, PageFullListReason Reason) RecipesFor(List<GridRecipe>? all, ItemStack? stack)
    {
        try
        {
            if (Current(out PageFullListReason reason) is not { } index)
            {
                return (null, reason);
            }
            if (index.CreatedByUnknown)
            {
                return (null, PageFullListReason.UnreviewedRecipePatch);
            }
            if (!ReferenceEquals(all, index.Lists.GridList))
            {
                return (null, PageFullListReason.OtherList);
            }
            if (stack?.Collectible is not { Code: not null } collectible)
            {
                return (null, PageFullListReason.NotListed);
            }
            int[] positions = index.Model.Recipes.For(PageIndexBuild.KeyOf(collectible), index.Grouped.IsGrouped(stack));
            var recipes = new List<GridRecipe>(positions.Length);
            foreach (int position in positions)
            {
                recipes.Add(index.Lists.Grid[position]);
            }
            return (recipes, PageFullListReason.None);
        }
        catch (Exception ex)
        {
            AnswerFailed(ex);
            return (null, PageFullListReason.Failed);
        }
    }

    private PageUsesFeed? UsesNow()
        => Current(out _) is { } index ? new PageUsesFeed(index.PlainEquality, index.Outputs, index.Cooking is null ? null : PageCookingItems.MayTake) : null;

    private void AnswerFailed(Exception ex)
    {
        if (once.First("page-index-answer"))
        {
            logger.Warning("Page index: Choosing what a page needs failed; it is built from the full lists: {0}", ex.Message);
        }
    }

    public void Dispose()
    {
        Stop();
        if (asked > 0)
        {
            logger.VerboseDebug("Page index: {0} pages were made from it this session, {1} of them from the full stack list{2}.", asked, fullLists.Values.Sum(),
                fullLists.Count == 0 ? "" : " (" + string.Join(", ", fullLists.OrderBy(r => r.Key).Select(r => r.Key + " " + r.Value)) + ")");
        }
    }
}
