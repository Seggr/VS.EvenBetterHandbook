using System;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookBuildPlan"/>: build ids and index generations, the stage machine (transitions only from the right stage),
/// settling, progress and the index cache flag.
/// </summary>
public sealed class HandbookBuildPlanTests
{
    private static HandbookBuildPlan AtStage(HandbookBuildStage stage)
    {
        var plan = new HandbookBuildPlan();
        if (stage == HandbookBuildStage.Idle)
        {
            return plan;
        }
        plan.OnBuild();
        if (stage == HandbookBuildStage.Titles) return plan;
        Assert.True(plan.TitlesDone());
        if (stage == HandbookBuildStage.Recipes) return plan;
        Assert.True(plan.RecipesDone());
        if (stage == HandbookBuildStage.ItemPages) return plan;
        if (stage == HandbookBuildStage.Done)
        {
            Assert.True(plan.ItemPagesDone(runForeignPass: false));
            return plan;
        }
        Assert.True(plan.ItemPagesDone(runForeignPass: true));
        if (stage == HandbookBuildStage.ForeignPages) return plan;
        Assert.True(plan.ForeignPagesDone(changedList: true));
        Assert.Equal(HandbookBuildStage.Reindex, plan.Stage);
        return plan;
    }

    [Fact]
    public void InitialStateIsIdle()
    {
        var plan = new HandbookBuildPlan();
        Assert.Equal(HandbookBuildStage.Idle, plan.Stage);
        Assert.Equal(0, plan.Builds);
        Assert.Equal(0, plan.BuildId);
        Assert.Equal(0, plan.Generation);
        Assert.False(plan.IsBuilding);
        Assert.False(plan.Incomplete);
        Assert.False(plan.Reindexed);
        Assert.False(plan.FromCache);
        Assert.False(plan.IsCurrent(0));
    }

    [Fact]
    public void GenerationsStartAtOneAndStepByTwo()
    {
        var plan = new HandbookBuildPlan();
        Assert.Equal(1, plan.OnBuild());
        Assert.Equal(1, plan.Generation);
        Assert.Equal(2, plan.ReindexGeneration);

        Assert.Equal(2, plan.OnBuild());
        Assert.Equal(3, plan.Generation);
        Assert.Equal(4, plan.ReindexGeneration);

        Assert.Equal(3, plan.OnBuild());
        Assert.Equal(5, plan.Generation);
        Assert.Equal(6, plan.ReindexGeneration);
        Assert.Equal(3, plan.Builds);
        Assert.Equal(3, plan.BuildId);
        Assert.Equal(HandbookBuildStage.Titles, plan.Stage);
    }

    [Fact]
    public void FullPathWithoutForeignPass()
    {
        var plan = new HandbookBuildPlan();
        plan.OnBuild();
        Assert.True(plan.TitlesDone());
        Assert.Equal(HandbookBuildStage.Recipes, plan.Stage);
        Assert.True(plan.RecipesDone());
        Assert.Equal(HandbookBuildStage.ItemPages, plan.Stage);
        Assert.True(plan.ItemPagesDone(runForeignPass: false));
        Assert.Equal(HandbookBuildStage.Done, plan.Stage);
        Assert.False(plan.IsBuilding);
        Assert.False(plan.Reindexed);
        Assert.False(plan.Incomplete);
        Assert.Equal(plan.Generation, plan.FinalGeneration);
    }

    [Fact]
    public void ForeignPassWithoutChangeFinishesWithoutReindex()
    {
        HandbookBuildPlan plan = AtStage(HandbookBuildStage.ForeignPages);
        Assert.True(plan.ForeignPagesDone(changedList: false));
        Assert.Equal(HandbookBuildStage.Done, plan.Stage);
        Assert.False(plan.Reindexed);
        Assert.Equal(1, plan.FinalGeneration);
    }

    [Fact]
    public void ForeignPassWithChangeReindexesAndFinalGenerationIsTheReindexOne()
    {
        HandbookBuildPlan plan = AtStage(HandbookBuildStage.Reindex);
        Assert.True(plan.Reindexed);
        Assert.Equal(2, plan.FinalGeneration);
        Assert.True(plan.ReindexDone());
        Assert.Equal(HandbookBuildStage.Done, plan.Stage);
        Assert.Equal(2, plan.FinalGeneration);

        // A new build forgets the re-index.
        plan.OnBuild();
        Assert.False(plan.Reindexed);
        Assert.Equal(3, plan.FinalGeneration);
    }

    [Theory]
    [InlineData(HandbookBuildStage.Idle)]
    [InlineData(HandbookBuildStage.Titles)]
    [InlineData(HandbookBuildStage.Recipes)]
    [InlineData(HandbookBuildStage.ItemPages)]
    [InlineData(HandbookBuildStage.ForeignPages)]
    [InlineData(HandbookBuildStage.Reindex)]
    [InlineData(HandbookBuildStage.Done)]
    public void TransitionsOnlyFromTheirOwnStage(HandbookBuildStage stage)
    {
        (HandbookBuildStage From, Func<HandbookBuildPlan, bool> Call)[] transitions =
        {
            (HandbookBuildStage.Titles, p => p.TitlesDone()),
            (HandbookBuildStage.Recipes, p => p.RecipesDone()),
            (HandbookBuildStage.ItemPages, p => p.ItemPagesDone(false)),
            (HandbookBuildStage.ItemPages, p => p.ItemPagesDone(true)),
            (HandbookBuildStage.ForeignPages, p => p.ForeignPagesDone(false)),
            (HandbookBuildStage.ForeignPages, p => p.ForeignPagesDone(true)),
            (HandbookBuildStage.Reindex, p => p.ReindexDone()),
        };
        foreach ((HandbookBuildStage from, Func<HandbookBuildPlan, bool> call) in transitions)
        {
            HandbookBuildPlan plan = AtStage(stage);
            bool reindexedBefore = plan.Reindexed;
            plan.SetProgress(3, 7);
            bool moved = call(plan);
            Assert.Equal(from == stage, moved);
            if (!moved)
            {
                Assert.Equal(stage, plan.Stage);
                Assert.Equal(reindexedBefore, plan.Reindexed);
                Assert.Equal(3, plan.Done);
                Assert.Equal(7, plan.Total);
            }
        }
    }

    [Fact]
    public void ProgressResetsPerStageAndClampsNegatives()
    {
        var plan = new HandbookBuildPlan();
        plan.OnBuild();
        plan.SetProgress(5, 10);
        Assert.Equal(5, plan.Done);
        Assert.Equal(10, plan.Total);
        plan.TitlesDone();
        Assert.Equal(0, plan.Done);
        Assert.Equal(0, plan.Total);

        plan.SetProgress(-3, -1);
        Assert.Equal(0, plan.Done);
        Assert.Equal(0, plan.Total);

        plan.SetProgress(2, 4);
        plan.Settle();
        Assert.Equal(0, plan.Done);
        Assert.Equal(0, plan.Total);

        plan.SetProgress(2, 4);
        plan.OnBuild();
        Assert.Equal(0, plan.Done);
        Assert.Equal(0, plan.Total);
    }

    [Theory]
    [InlineData(HandbookBuildStage.Titles)]
    [InlineData(HandbookBuildStage.Recipes)]
    [InlineData(HandbookBuildStage.ItemPages)]
    [InlineData(HandbookBuildStage.ForeignPages)]
    [InlineData(HandbookBuildStage.Reindex)]
    public void SettleMakesARunningBuildIncompleteAndDone(HandbookBuildStage stage)
    {
        HandbookBuildPlan plan = AtStage(stage);
        long generation = plan.Generation;
        plan.Settle();
        Assert.Equal(HandbookBuildStage.Done, plan.Stage);
        Assert.True(plan.Incomplete);
        Assert.False(plan.IsBuilding);
        Assert.Equal(generation, plan.Generation);

        // A new build clears it.
        plan.OnBuild();
        Assert.False(plan.Incomplete);
    }

    [Theory]
    [InlineData(HandbookBuildStage.Idle)]
    [InlineData(HandbookBuildStage.Done)]
    public void SettleWithoutARunningBuildDoesNothing(HandbookBuildStage stage)
    {
        HandbookBuildPlan plan = AtStage(stage);
        plan.Settle();
        Assert.Equal(stage, plan.Stage);
        Assert.False(plan.Incomplete);
    }

    [Fact]
    public void IsCurrentOnlyForTheRunningBuild()
    {
        var plan = new HandbookBuildPlan();
        long first = plan.OnBuild();
        Assert.True(plan.IsCurrent(first));
        Assert.False(plan.IsCurrent(first + 1));
        Assert.False(plan.IsCurrent(0));

        long second = plan.OnBuild();
        Assert.NotEqual(first, second);
        Assert.False(plan.IsCurrent(first));
        Assert.True(plan.IsCurrent(second));

        plan.TitlesDone();
        plan.RecipesDone();
        Assert.True(plan.IsCurrent(second));
        plan.ItemPagesDone(false);
        Assert.False(plan.IsCurrent(second)); // finished: late background results are stale too

        long third = plan.OnBuild();
        plan.Settle();
        Assert.False(plan.IsCurrent(third));
    }

    [Theory]
    [InlineData(HandbookBuildStage.Titles, true)]
    [InlineData(HandbookBuildStage.Recipes, true)]
    [InlineData(HandbookBuildStage.ItemPages, true)]
    [InlineData(HandbookBuildStage.ForeignPages, false)]
    [InlineData(HandbookBuildStage.Reindex, false)]
    [InlineData(HandbookBuildStage.Done, false)]
    [InlineData(HandbookBuildStage.Idle, false)]
    public void MarkFromCacheOnlyBeforeTheForeignPass(HandbookBuildStage stage, bool accepted)
    {
        HandbookBuildPlan plan = AtStage(stage);
        Assert.Equal(accepted, plan.MarkFromCache());
        Assert.Equal(accepted, plan.FromCache);
    }

    [Fact]
    public void FromCacheSurvivesStagesAndOnBuildResetsIt()
    {
        var plan = new HandbookBuildPlan();
        plan.OnBuild();
        Assert.True(plan.MarkFromCache());
        plan.TitlesDone();
        plan.RecipesDone();
        plan.ItemPagesDone(true);
        Assert.True(plan.FromCache);
        Assert.False(plan.MarkFromCache()); // too late now, but the flag stays
        Assert.True(plan.FromCache);

        plan.OnBuild();
        Assert.False(plan.FromCache);
    }
}
