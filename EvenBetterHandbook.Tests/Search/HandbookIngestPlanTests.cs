using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookIngestPlan"/>: generations per build (1/2, 3/4, ...), the stage machine Titles → WaitingForGame → FullText →
/// Done, the game-load observation (full text only after the load was seen running for this build, or a plausible loaded list, and
/// never while loading), <see cref="HandbookIngestPlan.Settle"/> and the stage guards of TitlesDone / FullTextDone.
/// </summary>
public sealed class HandbookIngestPlanTests
{
    private static HandbookIngestPlan InStage(HandbookIngestStage stage)
    {
        var plan = new HandbookIngestPlan();
        if (stage == HandbookIngestStage.Idle)
        {
            return plan;
        }
        plan.OnBuild();
        if (stage == HandbookIngestStage.Titles)
        {
            return plan;
        }
        plan.TitlesDone();
        if (stage == HandbookIngestStage.WaitingForGame)
        {
            return plan;
        }
        plan.ObserveGame(true);
        Assert.True(plan.ObserveGame(false));
        if (stage == HandbookIngestStage.FullText)
        {
            return plan;
        }
        plan.FullTextDone();
        Assert.Equal(HandbookIngestStage.Done, plan.Stage);
        return plan;
    }

    public static IEnumerable<object[]> AllStages() =>
        Enum.GetValues<HandbookIngestStage>().Select(s => new object[] { s });

    [Fact]
    public void StartsIdleWithoutGenerations()
    {
        var plan = new HandbookIngestPlan();
        Assert.Equal(HandbookIngestStage.Idle, plan.Stage);
        Assert.Equal(0, plan.TitleGeneration);
        Assert.Equal(1, plan.FullTextGeneration);
        Assert.Equal(0, plan.Builds);
        Assert.False(plan.GameLoadingSeen);
    }

    [Fact]
    public void EachBuildGetsTheNextPairOfGenerations()
    {
        var plan = new HandbookIngestPlan();
        var pairs = new List<(long Title, long FullText)>();
        for (int i = 0; i < 4; i++)
        {
            long title = plan.OnBuild();
            Assert.Equal(plan.TitleGeneration, title);
            pairs.Add((title, plan.FullTextGeneration));
            Assert.Equal(i + 1, plan.Builds);
            Assert.Equal(HandbookIngestStage.Titles, plan.Stage);
        }
        Assert.Equal(new[] { (1L, 2L), (3L, 4L), (5L, 6L), (7L, 8L) }, pairs);
    }

    [Fact]
    public void RebuildAfterDoneRestartsTheTitlePass()
    {
        HandbookIngestPlan plan = InStage(HandbookIngestStage.Done);
        Assert.Equal(3, plan.OnBuild());
        Assert.Equal(HandbookIngestStage.Titles, plan.Stage);
        Assert.Equal(4, plan.FullTextGeneration);
        Assert.Equal(2, plan.Builds);
    }

    [Fact]
    public void FullSequenceTitlesWaitingFullTextDone()
    {
        var plan = new HandbookIngestPlan();
        plan.OnBuild();
        Assert.False(plan.ObserveGame(true)); // the game's own load runs on its worker
        Assert.True(plan.GameLoadingSeen);
        Assert.Equal(HandbookIngestStage.Titles, plan.Stage);
        plan.TitlesDone();
        Assert.Equal(HandbookIngestStage.WaitingForGame, plan.Stage);
        Assert.False(plan.ObserveGame(true));
        Assert.Equal(HandbookIngestStage.WaitingForGame, plan.Stage);
        Assert.True(plan.ObserveGame(false));
        Assert.Equal(HandbookIngestStage.FullText, plan.Stage);
        plan.FullTextDone();
        Assert.Equal(HandbookIngestStage.Done, plan.Stage);
    }

    [Fact]
    public void GameFinishingDuringTitlesAbandonsTheTitlePass()
    {
        var plan = new HandbookIngestPlan();
        plan.OnBuild();
        plan.ObserveGame(true);
        Assert.True(plan.ObserveGame(false));
        Assert.Equal(HandbookIngestStage.FullText, plan.Stage);
        plan.TitlesDone(); // the late end of the abandoned pass changes nothing
        Assert.Equal(HandbookIngestStage.FullText, plan.Stage);
    }

    [Fact]
    public void NotLoadingAloneDoesNotStartTheFullText()
    {
        // The game's flag may still be false on the first frames of a build (set late on a rebuild): not a finished load.
        var plan = new HandbookIngestPlan();
        plan.OnBuild();
        Assert.False(plan.ObserveGame(false));
        Assert.False(plan.ObserveGame(false, loadedListPlausible: false));
        Assert.Equal(HandbookIngestStage.Titles, plan.Stage);
        plan.TitlesDone();
        Assert.False(plan.ObserveGame(false));
        Assert.Equal(HandbookIngestStage.WaitingForGame, plan.Stage);
        Assert.False(plan.GameLoadingSeen);
    }

    [Fact]
    public void APlausibleLoadedListStartsTheFullTextWithoutSeeingTheLoad()
    {
        var plan = new HandbookIngestPlan();
        plan.OnBuild();
        Assert.True(plan.ObserveGame(false, loadedListPlausible: true));
        Assert.Equal(HandbookIngestStage.FullText, plan.Stage);
        Assert.False(plan.GameLoadingSeen);

        var waiting = InStage(HandbookIngestStage.WaitingForGame);
        Assert.True(waiting.ObserveGame(false, loadedListPlausible: true));
        Assert.Equal(HandbookIngestStage.FullText, waiting.Stage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NeverStartsWhileTheGameIsLoading(bool plausible)
    {
        var plan = new HandbookIngestPlan();
        plan.OnBuild();
        for (int i = 0; i < 3; i++)
        {
            Assert.False(plan.ObserveGame(true, plausible));
        }
        plan.TitlesDone();
        Assert.False(plan.ObserveGame(true, plausible));
        Assert.Equal(HandbookIngestStage.WaitingForGame, plan.Stage);
        Assert.True(plan.GameLoadingSeen);
    }

    [Fact]
    public void OnBuildResetsGameLoadingSeen()
    {
        var plan = new HandbookIngestPlan();
        plan.OnBuild();
        plan.ObserveGame(true);
        Assert.True(plan.GameLoadingSeen);

        plan.OnBuild(); // a rebuild: the load seen belonged to the previous build
        Assert.False(plan.GameLoadingSeen);
        Assert.False(plan.ObserveGame(false));
        Assert.Equal(HandbookIngestStage.Titles, plan.Stage);
        plan.ObserveGame(true);
        Assert.True(plan.ObserveGame(false));
    }

    [Fact]
    public void StartsTheFullTextOnlyOncePerBuild()
    {
        HandbookIngestPlan plan = InStage(HandbookIngestStage.FullText);
        Assert.False(plan.ObserveGame(false));
        Assert.False(plan.ObserveGame(false, loadedListPlausible: true));
        Assert.False(plan.ObserveGame(true));
        Assert.Equal(HandbookIngestStage.FullText, plan.Stage);
    }

    [Theory]
    [InlineData(HandbookIngestStage.Idle)]
    [InlineData(HandbookIngestStage.FullText)]
    [InlineData(HandbookIngestStage.Done)]
    public void ObserveGameOutsideTitlesOrWaitingDoesNothing(HandbookIngestStage stage)
    {
        HandbookIngestPlan plan = InStage(stage);
        bool seen = plan.GameLoadingSeen;
        Assert.False(plan.ObserveGame(true, loadedListPlausible: true));
        Assert.False(plan.ObserveGame(false, loadedListPlausible: true));
        Assert.Equal(stage, plan.Stage);
        Assert.Equal(seen, plan.GameLoadingSeen); // not recorded outside the stages that wait for the game
    }

    [Theory]
    [MemberData(nameof(AllStages))]
    public void TitlesDoneOnlyFromTitles(HandbookIngestStage stage)
    {
        HandbookIngestPlan plan = InStage(stage);
        plan.TitlesDone();
        Assert.Equal(stage == HandbookIngestStage.Titles ? HandbookIngestStage.WaitingForGame : stage, plan.Stage);
    }

    [Theory]
    [MemberData(nameof(AllStages))]
    public void FullTextDoneOnlyFromFullText(HandbookIngestStage stage)
    {
        HandbookIngestPlan plan = InStage(stage);
        plan.FullTextDone();
        Assert.Equal(stage == HandbookIngestStage.FullText ? HandbookIngestStage.Done : stage, plan.Stage);
    }

    [Theory]
    [MemberData(nameof(AllStages))]
    public void SettleGivesUpTheBuildUnlessIdle(HandbookIngestStage stage)
    {
        HandbookIngestPlan plan = InStage(stage);
        long generation = plan.TitleGeneration;
        int builds = plan.Builds;
        plan.Settle();
        Assert.Equal(stage == HandbookIngestStage.Idle ? HandbookIngestStage.Idle : HandbookIngestStage.Done, plan.Stage);
        Assert.Equal(generation, plan.TitleGeneration);
        Assert.Equal(builds, plan.Builds);
        Assert.False(plan.ObserveGame(false, loadedListPlausible: true));
    }

    [Fact]
    public void BuildsCountsEveryOnBuild()
    {
        var plan = new HandbookIngestPlan();
        plan.OnBuild();
        plan.OnBuild(); // a rebuild during titles
        plan.Settle();
        plan.OnBuild();
        Assert.Equal(3, plan.Builds);
        Assert.Equal(5, plan.TitleGeneration);
    }

    [Theory]
    [InlineData(0, 0, 0, false)] // nothing loaded
    [InlineData(5, 5, 0, false)] // only the custom pages
    [InlineData(6, 5, 0, true)]
    [InlineData(1, 0, 0, true)]
    [InlineData(10, 5, 5, true)] // custom + one per stack
    [InlineData(9, 5, 5, false)] // fewer than one per stack
    [InlineData(25, 5, 5, true)] // meal / pie pages on top
    [InlineData(5, 0, 5, true)]
    [InlineData(4, 0, 5, false)]
    [InlineData(5, 10, 0, false)] // fewer than the custom pages
    [InlineData(4000, 120, 3800, true)]
    [InlineData(3919, 120, 3800, false)]
    public void IsPlausibleLoadedList(int loaded, int custom, int stacks, bool expected)
    {
        Assert.Equal(expected, HandbookIngestPlan.IsPlausibleLoadedList(loaded, custom, stacks));
        Assert.Equal(loaded > custom && loaded >= custom + stacks, HandbookIngestPlan.IsPlausibleLoadedList(loaded, custom, stacks));
    }
}
