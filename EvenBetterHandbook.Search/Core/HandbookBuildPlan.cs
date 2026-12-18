using System;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>Where EvenBetterHandbook's own page build is (it replaces vanilla's handbook build).</summary>
public enum HandbookBuildStage
{
    /// <summary>No build yet (before the world's LevelFinalize).</summary>
    Idle = 0,

    /// <summary>The custom pages' full text and every handbook stack's name are indexed (main thread, per-frame chunks).</summary>
    Titles,

    /// <summary>Meal and pie recipe pages are built (background worker) and indexed as they arrive (main thread, per-frame chunks).</summary>
    Recipes,

    /// <summary>Item / block pages are built on a background worker and indexed as they arrive (main thread drains them).</summary>
    ItemPages,

    /// <summary>Other mods' patches on vanilla's page list builder run once over the built list (background worker).</summary>
    ForeignPages,

    /// <summary>The list changed under those patches: every page is indexed again in the final order (main thread, chunked).</summary>
    Reindex,

    /// <summary>The build finished (or was settled after a failure; see <see cref="HandbookBuildPlan.Incomplete"/>).</summary>
    Done,
}

/// <summary>
/// The page build state machine (pure). Each (re)build gets a new <see cref="BuildId"/> (background results of an older build are
/// recognised by it and dropped) and a new pair of index generations: every entry of the build is upserted with
/// <see cref="Generation"/>; if other mods' patches changed the page list, the whole list is indexed again with
/// <see cref="ReindexGeneration"/>. When the build finishes, everything older than <see cref="FinalGeneration"/> is deleted, so pages
/// that left the handbook on a rebuild (or under a patch) leave the index.
/// <para>Stages run in order: Titles, Recipes, ItemPages, then ForeignPages (only when requested), Reindex (only when the foreign
/// pass changed the list, or changed pages in place: then only those pages are indexed again, with <see cref="Generation"/>, and
/// <see cref="Reindexed"/> stays false), Done. A transition called from the wrong stage does nothing and returns false.</para>
/// </summary>
public sealed class HandbookBuildPlan
{
    /// <summary>The current stage.</summary>
    public HandbookBuildStage Stage { get; private set; }

    /// <summary>Number of builds started (the first world load is 1; <c>.debug reloadhandbook</c> and hotkey changes add one each).</summary>
    public int Builds { get; private set; }

    /// <summary>The current build's id (0 before the first build).</summary>
    public long BuildId { get; private set; }

    /// <summary>The generation every entry of the current build is indexed with (0 before the first build; odd afterwards).</summary>
    public long Generation { get; private set; }

    /// <summary>The generation of a re-index after other mods' patches changed the page list (<see cref="Generation"/> + 1).</summary>
    public long ReindexGeneration => Generation + 1;

    /// <summary>Whether the current build re-indexed its whole page list after the foreign pass changed it.</summary>
    public bool Reindexed { get; private set; }

    /// <summary>
    /// Whether the current build's Reindex stage re-indexes only the pages the foreign pass changed in place (the list itself is
    /// unchanged): their entries get <see cref="Generation"/>, like every other entry of the build.
    /// </summary>
    public bool PartialReindex { get; private set; }

    /// <summary>The generation the finished build's entries carry (older ones are deleted when it finishes).</summary>
    public long FinalGeneration => Reindexed ? ReindexGeneration : Generation;

    /// <summary>Whether the current build was settled after a failure (it keeps what it indexed).</summary>
    public bool Incomplete { get; private set; }

    /// <summary>Items done in the current stage (for the status line).</summary>
    public int Done { get; private set; }

    /// <summary>Items in the current stage (0 = unknown).</summary>
    public int Total { get; private set; }

    /// <summary>Whether a build is running (not idle, not done).</summary>
    public bool IsBuilding => Stage is not (HandbookBuildStage.Idle or HandbookBuildStage.Done);

    /// <summary>
    /// Whether the current build started from the index cache (the previous session's pages of the same mod setup are searchable while
    /// this build refreshes them).
    /// </summary>
    public bool FromCache { get; private set; }

    /// <summary>
    /// Whether the current build's recipe component index (<see cref="HandbookComponentIndex"/>) is still being made (background, from the
    /// end of the recipe stage until its names are applied to the index). It may outlast the page build: the status is then
    /// <see cref="HandbookBuildStatusKind.Components"/>.
    /// </summary>
    public bool ComponentsPending { get; private set; }

    /// <summary>Recipes scanned by the component index so far (for the status line).</summary>
    public int ComponentsDone { get; private set; }

    /// <summary>Recipes the component index scans (0 = unknown).</summary>
    public int ComponentsTotal { get; private set; }

    /// <summary>The component index of the current build started (<see cref="ComponentsPending"/>). False when no build runs.</summary>
    public bool ComponentsStarted()
    {
        if (!IsBuilding)
        {
            return false;
        }
        ComponentsPending = true;
        ComponentsDone = 0;
        ComponentsTotal = 0;
        return true;
    }

    /// <summary>Progress of the component index (ignored when none is pending).</summary>
    public void SetComponentsProgress(int done, int total)
    {
        if (ComponentsPending)
        {
            ComponentsDone = Math.Max(0, done);
            ComponentsTotal = Math.Max(0, total);
        }
    }

    /// <summary>The component index of the current build was applied (or given up): no longer pending.</summary>
    public void ComponentsFinished()
    {
        ComponentsPending = false;
        ComponentsDone = 0;
        ComponentsTotal = 0;
    }

    /// <summary>Whether <paramref name="buildId"/> is the running build's id (background results of other builds are stale).</summary>
    public bool IsCurrent(long buildId) => buildId == BuildId && IsBuilding;

    /// <summary>Starts a new build (abandoning a running one). Returns its <see cref="BuildId"/>.</summary>
    public long OnBuild()
    {
        Builds++;
        BuildId++;
        Generation = Generation == 0 ? 1 : Generation + 2;
        Reindexed = false;
        PartialReindex = false;
        Incomplete = false;
        FromCache = false;
        ComponentsFinished();
        Enter(HandbookBuildStage.Titles);
        return BuildId;
    }

    /// <summary>
    /// The index cache was applied to the running build (<see cref="FromCache"/>). False (nothing changes) when no build runs or it is
    /// past the item pages (the cache only helps before the pages are built).
    /// </summary>
    public bool MarkFromCache()
    {
        if (Stage is not (HandbookBuildStage.Titles or HandbookBuildStage.Recipes or HandbookBuildStage.ItemPages))
        {
            return false;
        }
        FromCache = true;
        return true;
    }

    /// <summary>Progress of the current stage.</summary>
    public void SetProgress(int done, int total)
    {
        Done = Math.Max(0, done);
        Total = Math.Max(0, total);
    }

    /// <summary>Titles indexed: on to the recipe pages.</summary>
    public bool TitlesDone() => Move(HandbookBuildStage.Titles, HandbookBuildStage.Recipes);

    /// <summary>Recipe pages done: on to the item pages.</summary>
    public bool RecipesDone() => Move(HandbookBuildStage.Recipes, HandbookBuildStage.ItemPages);

    /// <summary>Item pages done: on to the foreign pass when <paramref name="runForeignPass"/>, else finished.</summary>
    public bool ItemPagesDone(bool runForeignPass)
        => Move(HandbookBuildStage.ItemPages, runForeignPass ? HandbookBuildStage.ForeignPages : HandbookBuildStage.Done);

    /// <summary>The foreign pass finished: a re-index when it <paramref name="changedList"/>, else finished.</summary>
    public bool ForeignPagesDone(bool changedList) => ForeignPagesDone(changedList, changedPages: false);

    /// <summary>
    /// The foreign pass finished: a full re-index (<see cref="Reindexed"/>) when it <paramref name="changedList"/>; else a partial one
    /// (<see cref="PartialReindex"/>) of the pages it changed in place when <paramref name="changedPages"/>; else finished.
    /// </summary>
    public bool ForeignPagesDone(bool changedList, bool changedPages)
    {
        bool reindex = changedList || changedPages;
        if (!Move(HandbookBuildStage.ForeignPages, reindex ? HandbookBuildStage.Reindex : HandbookBuildStage.Done))
        {
            return false;
        }
        Reindexed = changedList;
        PartialReindex = !changedList && changedPages;
        return true;
    }

    /// <summary>The re-index finished.</summary>
    public bool ReindexDone() => Move(HandbookBuildStage.Reindex, HandbookBuildStage.Done);

    /// <summary>Gives up the running build after a failure: <see cref="HandbookBuildStage.Done"/>, <see cref="Incomplete"/>.</summary>
    public void Settle()
    {
        if (IsBuilding)
        {
            Incomplete = true;
            Enter(HandbookBuildStage.Done);
        }
    }

    private bool Move(HandbookBuildStage from, HandbookBuildStage to)
    {
        if (Stage != from)
        {
            return false;
        }
        Enter(to);
        return true;
    }

    private void Enter(HandbookBuildStage stage)
    {
        Stage = stage;
        Done = 0;
        Total = 0;
    }
}

/// <summary>What EvenBetterHandbook's status line says (the mod maps each to a lang string).</summary>
public enum HandbookBuildStatusKind
{
    /// <summary>Nothing searchable yet: "Loading…".</summary>
    Loading = 0,

    /// <summary>Page names are being indexed: "Indexing names… {count}".</summary>
    IndexingNames,

    /// <summary>Recipe pages are being built: "Indexing recipes… {done} / {total}".</summary>
    IndexingRecipes,

    /// <summary>Item pages are being built and indexed: "Indexing pages… {done} / {total}".</summary>
    IndexingPages,

    /// <summary>Other mods' page changes are being applied: "Adding mod pages…".</summary>
    AddingModPages,

    /// <summary>Everything searchable: "Full text ready".</summary>
    Ready,

    /// <summary>The build was settled after a failure; what was indexed stays searchable.</summary>
    Incomplete,

    /// <summary>The index failed: "Search index failed".</summary>
    Failed,

    /// <summary>
    /// The build runs but started from the index cache (the full text of the same mod setup's last build is searchable):
    /// "Ready (cached), refreshing…".
    /// </summary>
    Cached,

    /// <summary>
    /// Every page is built and indexed, the recipe component index is still being made (component matches are incomplete):
    /// "Indexing components… {done} / {total}".
    /// </summary>
    Components,
}

/// <summary>Pure choice of the status line, and the stable phase names of the public API.</summary>
public static class HandbookBuildStatus
{
    /// <summary>
    /// The status for the indexer's <paramref name="status"/> and the build <paramref name="plan"/>: a failed index wins; while the
    /// build runs it is Cached when the build started from the index cache, else its stage decides (Loading until the first page is in
    /// the index); a finished build is Incomplete when it was settled after a failure, Components while its recipe component index is
    /// still being made, else Ready once the index reached its full-text milestone (Indexing pages until the queued work drained).
    /// </summary>
    public static HandbookBuildStatusKind Kind(HandbookSearchStatus status, HandbookBuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(plan);
        if (status.Phase == HandbookSearchPhase.Failed)
        {
            return HandbookBuildStatusKind.Failed;
        }
        if (plan.IsBuilding && plan.FromCache)
        {
            return HandbookBuildStatusKind.Cached;
        }
        switch (plan.Stage)
        {
            case HandbookBuildStage.Idle:
                return HandbookBuildStatusKind.Loading;
            case HandbookBuildStage.Titles:
                return status.IndexedCount == 0 ? HandbookBuildStatusKind.Loading : HandbookBuildStatusKind.IndexingNames;
            case HandbookBuildStage.Recipes:
                return HandbookBuildStatusKind.IndexingRecipes;
            case HandbookBuildStage.ItemPages:
                return HandbookBuildStatusKind.IndexingPages;
            case HandbookBuildStage.ForeignPages:
            case HandbookBuildStage.Reindex:
                return HandbookBuildStatusKind.AddingModPages;
        }
        if (plan.Incomplete)
        {
            return HandbookBuildStatusKind.Incomplete;
        }
        if (plan.ComponentsPending)
        {
            return HandbookBuildStatusKind.Components;
        }
        return status.Phase == HandbookSearchPhase.FullTextReady && status.PendingWork == 0
            ? HandbookBuildStatusKind.Ready
            : HandbookBuildStatusKind.IndexingPages;
    }

    /// <summary>
    /// The public API's phase name of <paramref name="kind"/> (stable strings: <c>loading</c>, <c>names</c>, <c>recipes</c>,
    /// <c>pages</c>, <c>modpages</c>, <c>components</c>, <c>ready</c>, <c>incomplete</c>, <c>failed</c>, <c>cached</c>).
    /// </summary>
    public static string PhaseName(HandbookBuildStatusKind kind) => kind switch
    {
        HandbookBuildStatusKind.Components => "components",
        HandbookBuildStatusKind.Cached => "cached",
        HandbookBuildStatusKind.Loading => "loading",
        HandbookBuildStatusKind.IndexingNames => "names",
        HandbookBuildStatusKind.IndexingRecipes => "recipes",
        HandbookBuildStatusKind.IndexingPages => "pages",
        HandbookBuildStatusKind.AddingModPages => "modpages",
        HandbookBuildStatusKind.Ready => "ready",
        HandbookBuildStatusKind.Incomplete => "incomplete",
        _ => "failed",
    };

    /// <summary>Whether the search covers every page's full text (the build finished and the index caught up).</summary>
    public static bool IsComplete(HandbookBuildStatusKind kind) => kind is HandbookBuildStatusKind.Ready or HandbookBuildStatusKind.Incomplete;
}

/// <summary>
/// Browse order of the pages (<see cref="HandbookEntry.Order"/>) while the build runs, matching vanilla's page list (custom pages,
/// then meal and pie recipe pages, then item pages) although EvenBetterHandbook indexes item names before the recipes exist. After a
/// re-index the plain list position is used.
/// </summary>
public static class HandbookOrder
{
    /// <summary>First order of the recipe pages (custom pages come before).</summary>
    public const int RecipeBase = 1 << 20;

    /// <summary>First order of the item pages (recipe pages come before).</summary>
    public const int StackBase = 1 << 22;

    /// <summary>The order of custom page <paramref name="index"/> (negative counts as 0; capped below <see cref="RecipeBase"/>).</summary>
    public static int Custom(int index) => Math.Clamp(index, 0, RecipeBase - 1);

    /// <summary>The order of recipe page <paramref name="index"/> (capped below <see cref="StackBase"/>).</summary>
    public static int Recipe(int index) => RecipeBase + Math.Clamp(index, 0, StackBase - RecipeBase - 1);

    /// <summary>The order of item page <paramref name="index"/> (the index into vanilla's handbook stacks).</summary>
    public static int Stack(int index) => StackBase + Math.Clamp(index, 0, int.MaxValue - StackBase);
}
