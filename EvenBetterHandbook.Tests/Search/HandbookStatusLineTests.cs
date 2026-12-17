using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookStatusLine"/>: the status line for every indexer phase x ingestion stage, with and without indexed pages.
/// Precedence: Failed, then the full-text stage, then "full text ready and done", then Loading (nothing indexed), then the title pass /
/// an indexer that has not reached a milestone, then the milestone reached.
/// </summary>
public sealed class HandbookStatusLineTests
{
    private const HandbookSearchPhase NotStarted = HandbookSearchPhase.NotStarted;
    private const HandbookSearchPhase Indexing = HandbookSearchPhase.Indexing;
    private const HandbookSearchPhase TitlesReady = HandbookSearchPhase.TitlesReady;
    private const HandbookSearchPhase FullTextReady = HandbookSearchPhase.FullTextReady;
    private const HandbookSearchPhase Failed = HandbookSearchPhase.Failed;

    private const HandbookIngestStage Idle = HandbookIngestStage.Idle;
    private const HandbookIngestStage Titles = HandbookIngestStage.Titles;
    private const HandbookIngestStage Waiting = HandbookIngestStage.WaitingForGame;
    private const HandbookIngestStage FullText = HandbookIngestStage.FullText;
    private const HandbookIngestStage Done = HandbookIngestStage.Done;

    private const HandbookStatusKind Loading = HandbookStatusKind.Loading;
    private const HandbookStatusKind Names = HandbookStatusKind.IndexingNames;
    private const HandbookStatusKind NamesReady = HandbookStatusKind.NamesReady;
    private const HandbookStatusKind IndexingFull = HandbookStatusKind.IndexingFullText;
    private const HandbookStatusKind Ready = HandbookStatusKind.FullTextReady;
    private const HandbookStatusKind Fail = HandbookStatusKind.Failed;

    private static HandbookStatusKind Kind(HandbookSearchPhase phase, int count, HandbookIngestStage stage) =>
        HandbookStatusLine.Kind(new HandbookSearchStatus(phase, count, 0, phase == Failed ? "boom" : null), stage);

    [Theory]
    // Pages in the index.
    [InlineData(NotStarted, 10, Idle, Names)]
    [InlineData(NotStarted, 10, Titles, Names)]
    [InlineData(NotStarted, 10, Waiting, Names)]
    [InlineData(NotStarted, 10, FullText, IndexingFull)]
    [InlineData(NotStarted, 10, Done, Names)]
    [InlineData(Indexing, 10, Idle, Names)]
    [InlineData(Indexing, 10, Titles, Names)]
    [InlineData(Indexing, 10, Waiting, Names)]
    [InlineData(Indexing, 10, FullText, IndexingFull)]
    [InlineData(Indexing, 10, Done, Names)]
    [InlineData(TitlesReady, 10, Idle, NamesReady)]
    [InlineData(TitlesReady, 10, Titles, Names)]
    [InlineData(TitlesReady, 10, Waiting, NamesReady)]
    [InlineData(TitlesReady, 10, FullText, IndexingFull)]
    [InlineData(TitlesReady, 10, Done, NamesReady)]
    [InlineData(FullTextReady, 10, Idle, Ready)]
    [InlineData(FullTextReady, 10, Titles, Names)] // a rebuild re-indexes the names: the old phase does not claim "ready"
    [InlineData(FullTextReady, 10, Waiting, Ready)]
    [InlineData(FullTextReady, 10, FullText, IndexingFull)]
    [InlineData(FullTextReady, 10, Done, Ready)]
    [InlineData(Failed, 10, Idle, Fail)]
    [InlineData(Failed, 10, Titles, Fail)]
    [InlineData(Failed, 10, Waiting, Fail)]
    [InlineData(Failed, 10, FullText, Fail)]
    [InlineData(Failed, 10, Done, Fail)]
    // Nothing indexed yet: Loading, except a full-text pass in progress, a finished empty full text, and Failed.
    [InlineData(NotStarted, 0, Idle, Loading)]
    [InlineData(NotStarted, 0, Titles, Loading)]
    [InlineData(NotStarted, 0, Waiting, Loading)]
    [InlineData(NotStarted, 0, FullText, IndexingFull)]
    [InlineData(NotStarted, 0, Done, Loading)]
    [InlineData(Indexing, 0, Idle, Loading)]
    [InlineData(Indexing, 0, Titles, Loading)]
    [InlineData(Indexing, 0, Waiting, Loading)]
    [InlineData(Indexing, 0, FullText, IndexingFull)]
    [InlineData(Indexing, 0, Done, Loading)]
    [InlineData(TitlesReady, 0, Idle, Loading)]
    [InlineData(TitlesReady, 0, Titles, Loading)]
    [InlineData(TitlesReady, 0, Waiting, Loading)]
    [InlineData(TitlesReady, 0, FullText, IndexingFull)]
    [InlineData(TitlesReady, 0, Done, Loading)]
    [InlineData(FullTextReady, 0, Idle, Loading)]
    [InlineData(FullTextReady, 0, Titles, Loading)]
    [InlineData(FullTextReady, 0, Waiting, Loading)]
    [InlineData(FullTextReady, 0, FullText, IndexingFull)]
    [InlineData(FullTextReady, 0, Done, Ready)]
    [InlineData(Failed, 0, Idle, Fail)]
    [InlineData(Failed, 0, Titles, Fail)]
    [InlineData(Failed, 0, Waiting, Fail)]
    [InlineData(Failed, 0, FullText, Fail)]
    [InlineData(Failed, 0, Done, Fail)]
    public void KindForEveryPhaseAndStage(HandbookSearchPhase phase, int count, HandbookIngestStage stage, HandbookStatusKind expected)
    {
        Assert.Equal(expected, Kind(phase, count, stage));
    }

    [Fact]
    public void TheMatrixCoversEveryPhaseAndStage()
    {
        // Guards the theory above against a new enum value slipping through.
        Assert.Equal(5, Enum.GetValues<HandbookSearchPhase>().Length);
        Assert.Equal(5, Enum.GetValues<HandbookIngestStage>().Length);
        Assert.Equal(6, Enum.GetValues<HandbookStatusKind>().Length);
    }

    [Fact]
    public void FailedWinsRegardlessOfCountPendingAndStage()
    {
        foreach (HandbookIngestStage stage in Enum.GetValues<HandbookIngestStage>())
        {
            var status = new HandbookSearchStatus(Failed, 1234, 7, "IOException: x");
            Assert.Equal(Fail, HandbookStatusLine.Kind(status, stage));
        }
    }

    [Fact]
    public void PendingWorkDoesNotChangeTheKind()
    {
        foreach (HandbookSearchPhase phase in Enum.GetValues<HandbookSearchPhase>())
        {
            foreach (HandbookIngestStage stage in Enum.GetValues<HandbookIngestStage>())
            {
                foreach (int count in new[] { 0, 1, 500 })
                {
                    Assert.Equal(
                        HandbookStatusLine.Kind(new HandbookSearchStatus(phase, count, 0), stage),
                        HandbookStatusLine.Kind(new HandbookSearchStatus(phase, count, 42), stage));
                }
            }
        }
    }

    [Fact]
    public void InitialStatusIsLoading()
    {
        Assert.Equal(Loading, HandbookStatusLine.Kind(HandbookSearchStatus.NotStarted, Idle));
        Assert.Equal(Loading, HandbookStatusLine.Kind(HandbookSearchStatus.NotStarted, Titles));
    }

    [Fact]
    public void NullStatusThrows() =>
        Assert.Throws<ArgumentNullException>(() => HandbookStatusLine.Kind(null!, Idle));

    public static IEnumerable<object[]> AllKinds() => Enum.GetValues<HandbookStatusKind>().Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void ShowsCountExceptWhileLoading(HandbookStatusKind kind)
    {
        Assert.Equal(kind != Loading, HandbookStatusLine.ShowsCount(kind));
    }
}
