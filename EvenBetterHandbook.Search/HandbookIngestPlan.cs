using System;

namespace EvenBetterHandbook.Search;

/// <summary>Where the main-thread ingestion of the handbook pages is.</summary>
public enum HandbookIngestStage
{
    /// <summary>No page list yet (the game has not built its handbook).</summary>
    Idle = 0,

    /// <summary>Phase A: page titles from the item stacks (and the custom pages' full text), chunked per frame.</summary>
    Titles,

    /// <summary>Titles done; waiting for the game's own page load (worker thread) to finish.</summary>
    WaitingForGame,

    /// <summary>Phase B: the game's loaded pages (full text), chunked per frame.</summary>
    FullText,

    /// <summary>Everything ingested (until the game rebuilds its handbook).</summary>
    Done,
}

/// <summary>
/// The ingestion state machine (pure). Each handbook (re)build gets a new pair of generations: titles are upserted with
/// <see cref="TitleGeneration"/>, the full-text pass with <see cref="FullTextGeneration"/> (one higher) and then everything older is
/// deleted, so pages that disappeared on a rebuild leave the index. The game's own load is observed every frame
/// (<see cref="ObserveGame"/>): once it was seen loading for this build and is no longer loading, the full-text pass starts,
/// abandoning an unfinished title pass (the full text replaces it anyway). A load that was never seen (it finished before the first
/// observation, or the flag is set late on a rebuild) only counts when the caller vouches that the loaded list is plausible.
/// </summary>
public sealed class HandbookIngestPlan
{
    /// <summary>The current stage.</summary>
    public HandbookIngestStage Stage { get; private set; }

    /// <summary>The generation of the current build's title pass (0 before the first build; odd afterwards).</summary>
    public long TitleGeneration { get; private set; }

    /// <summary>The generation of the current build's full-text pass (<see cref="TitleGeneration"/> + 1).</summary>
    public long FullTextGeneration => TitleGeneration + 1;

    /// <summary>Number of builds seen (the game rebuilds on hotkey changes and <c>.debug reloadhandbook</c>).</summary>
    public int Builds { get; private set; }

    /// <summary>The game started (re)building its handbook: a new title pass with fresh generations. Returns its title generation.</summary>
    public long OnBuild()
    {
        Builds++;
        TitleGeneration = TitleGeneration == 0 ? 1 : TitleGeneration + 2;
        Stage = HandbookIngestStage.Titles;
        GameLoadingSeen = false;
        return TitleGeneration;
    }

    /// <summary>The title pass finished (all stacks ingested). Moves to <see cref="HandbookIngestStage.WaitingForGame"/>.</summary>
    public void TitlesDone()
    {
        if (Stage == HandbookIngestStage.Titles)
        {
            Stage = HandbookIngestStage.WaitingForGame;
        }
    }

    /// <summary>Whether the game's page load was seen running for the current build.</summary>
    public bool GameLoadingSeen { get; private set; }

    /// <summary>
    /// The game's page load state on a frame after the build started. Returns true when the full-text pass should start now
    /// (stage becomes <see cref="HandbookIngestStage.FullText"/>): titles are being ingested or done, the game is no longer
    /// loading, and either it was seen loading for this build or <paramref name="loadedListPlausible"/> (the caller checked that the
    /// game's page list holds at least the custom pages plus one page per stack). Never true while <paramref name="gameLoading"/>.
    /// </summary>
    public bool ObserveGame(bool gameLoading, bool loadedListPlausible = false)
    {
        if (Stage is not (HandbookIngestStage.Titles or HandbookIngestStage.WaitingForGame))
        {
            return false;
        }
        if (gameLoading)
        {
            GameLoadingSeen = true;
            return false;
        }
        if (!GameLoadingSeen && !loadedListPlausible)
        {
            return false;
        }
        Stage = HandbookIngestStage.FullText;
        return true;
    }

    /// <summary>
    /// Whether the game's loaded page list can be the finished list of this build: it holds at least the custom pages plus one page
    /// per handbook stack (the game adds meal / pie pages on top), and more than the custom pages alone.
    /// </summary>
    public static bool IsPlausibleLoadedList(int loadedPages, int customPages, int stacks)
        => loadedPages > customPages && loadedPages >= customPages + stacks;

    /// <summary>Gives up the current build (an ingestion failure): <see cref="HandbookIngestStage.Done"/> unless still idle.</summary>
    public void Settle()
    {
        if (Stage != HandbookIngestStage.Idle)
        {
            Stage = HandbookIngestStage.Done;
        }
    }

    /// <summary>The full-text pass finished. Moves to <see cref="HandbookIngestStage.Done"/>.</summary>
    public void FullTextDone()
    {
        if (Stage == HandbookIngestStage.FullText)
        {
            Stage = HandbookIngestStage.Done;
        }
    }
}

/// <summary>What the handbook's status line says (the mod maps each to a lang string).</summary>
public enum HandbookStatusKind
{
    /// <summary>Nothing searchable yet: "Loading…".</summary>
    Loading = 0,

    /// <summary>Page titles are being indexed: "Indexing names… {count}".</summary>
    IndexingNames,

    /// <summary>Titles searchable, waiting for the game: "Names ready — full text when the game finishes".</summary>
    NamesReady,

    /// <summary>The game's pages are being indexed: "Indexing full text… {done} / {total}".</summary>
    IndexingFullText,

    /// <summary>Everything searchable: "Full text ready".</summary>
    FullTextReady,

    /// <summary>The index failed: "Search index failed".</summary>
    Failed,
}

/// <summary>Pure choice of the status line from the indexer status and the ingestion stage.</summary>
public static class HandbookStatusLine
{
    /// <summary>
    /// Failed wins; then the ingestion stage (titles / full text in progress); then the indexer phase. Before any page is in the
    /// index the line reads Loading.
    /// </summary>
    public static HandbookStatusKind Kind(HandbookSearchStatus status, HandbookIngestStage stage)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (status.Phase == HandbookSearchPhase.Failed)
        {
            return HandbookStatusKind.Failed;
        }
        if (stage == HandbookIngestStage.FullText)
        {
            return HandbookStatusKind.IndexingFullText;
        }
        if (status.Phase == HandbookSearchPhase.FullTextReady && stage is HandbookIngestStage.Done)
        {
            return HandbookStatusKind.FullTextReady;
        }
        if (status.IndexedCount == 0)
        {
            return HandbookStatusKind.Loading;
        }
        if (stage == HandbookIngestStage.Titles || status.Phase is HandbookSearchPhase.NotStarted or HandbookSearchPhase.Indexing)
        {
            return HandbookStatusKind.IndexingNames;
        }
        return status.Phase == HandbookSearchPhase.FullTextReady ? HandbookStatusKind.FullTextReady : HandbookStatusKind.NamesReady;
    }

    /// <summary>Whether the result count is meaningful next to the status (not while nothing is indexed).</summary>
    public static bool ShowsCount(HandbookStatusKind kind) => kind != HandbookStatusKind.Loading;
}
