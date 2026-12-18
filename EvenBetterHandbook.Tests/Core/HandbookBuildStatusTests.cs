using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookBuildStatus"/> (status line choice and the public API phase names of docs/API.md) and
/// <see cref="HandbookOrder"/> (browse order bands).
/// </summary>
public sealed class HandbookBuildStatusTests
{
    private static readonly HandbookSearchStatus Empty = new(HandbookSearchPhase.Indexing, 0, 0);
    private static readonly HandbookSearchStatus SomeIndexed = new(HandbookSearchPhase.Indexing, 10, 1);
    private static readonly HandbookSearchStatus FullText = new(HandbookSearchPhase.FullTextReady, 100, 0);
    private static readonly HandbookSearchStatus FullTextPending = new(HandbookSearchPhase.FullTextReady, 100, 2);
    private static readonly HandbookSearchStatus TitlesOnly = new(HandbookSearchPhase.TitlesReady, 100, 0);
    private static readonly HandbookSearchStatus Failed = new(HandbookSearchPhase.Failed, 5, 0, "boom");

    private static HandbookBuildPlan Plan(HandbookBuildStage stage, bool fromCache = false, bool settle = false)
    {
        var plan = new HandbookBuildPlan();
        if (stage == HandbookBuildStage.Idle)
        {
            return plan;
        }
        plan.OnBuild();
        if (fromCache)
        {
            Assert.True(plan.MarkFromCache());
        }
        if (stage != HandbookBuildStage.Titles)
        {
            plan.TitlesDone();
            if (stage != HandbookBuildStage.Recipes)
            {
                plan.RecipesDone();
                if (stage != HandbookBuildStage.ItemPages)
                {
                    if (stage == HandbookBuildStage.Done)
                    {
                        plan.ItemPagesDone(false);
                    }
                    else
                    {
                        plan.ItemPagesDone(true);
                        if (stage == HandbookBuildStage.Reindex)
                        {
                            plan.ForeignPagesDone(true);
                        }
                    }
                }
            }
        }
        if (settle)
        {
            plan.Settle();
        }
        Assert.Equal(settle && stage != HandbookBuildStage.Idle ? HandbookBuildStage.Done : stage, plan.Stage);
        return plan;
    }

    [Theory]
    [InlineData(HandbookBuildStage.Idle)]
    [InlineData(HandbookBuildStage.Titles)]
    [InlineData(HandbookBuildStage.Recipes)]
    [InlineData(HandbookBuildStage.ItemPages)]
    [InlineData(HandbookBuildStage.ForeignPages)]
    [InlineData(HandbookBuildStage.Reindex)]
    [InlineData(HandbookBuildStage.Done)]
    public void FailedWins(HandbookBuildStage stage)
    {
        Assert.Equal(HandbookBuildStatusKind.Failed, HandbookBuildStatus.Kind(Failed, Plan(stage)));
        if (stage is not (HandbookBuildStage.Idle or HandbookBuildStage.Done))
        {
            Assert.Equal(HandbookBuildStatusKind.Failed, HandbookBuildStatus.Kind(Failed, Plan(stage, fromCache: stage <= HandbookBuildStage.ItemPages)));
        }
        Assert.Equal(HandbookBuildStatusKind.Failed, HandbookBuildStatus.Kind(Failed, Plan(stage, settle: true)));
    }

    [Theory]
    [InlineData(HandbookBuildStage.Idle, HandbookBuildStatusKind.Loading)]
    [InlineData(HandbookBuildStage.Titles, HandbookBuildStatusKind.IndexingNames)]
    [InlineData(HandbookBuildStage.Recipes, HandbookBuildStatusKind.IndexingRecipes)]
    [InlineData(HandbookBuildStage.ItemPages, HandbookBuildStatusKind.IndexingPages)]
    [InlineData(HandbookBuildStage.ForeignPages, HandbookBuildStatusKind.AddingModPages)]
    [InlineData(HandbookBuildStage.Reindex, HandbookBuildStatusKind.AddingModPages)]
    public void EachRunningStageHasItsKind(HandbookBuildStage stage, HandbookBuildStatusKind expected)
    {
        Assert.Equal(expected, HandbookBuildStatus.Kind(SomeIndexed, Plan(stage)));
        // The index phase does not matter while the build runs (only a failure does).
        Assert.Equal(expected, HandbookBuildStatus.Kind(FullText, Plan(stage)));
    }

    [Fact]
    public void TitlesWithNothingIndexedIsLoading()
    {
        Assert.Equal(HandbookBuildStatusKind.Loading, HandbookBuildStatus.Kind(Empty, Plan(HandbookBuildStage.Titles)));
        Assert.Equal(HandbookBuildStatusKind.Loading, HandbookBuildStatus.Kind(HandbookSearchStatus.NotStarted, Plan(HandbookBuildStage.Titles)));
        // Only the Titles stage waits for the first page.
        Assert.Equal(HandbookBuildStatusKind.IndexingRecipes, HandbookBuildStatus.Kind(Empty, Plan(HandbookBuildStage.Recipes)));
    }

    [Fact]
    public void DoneIsReadyOnlyWhenFullTextAndNothingPending()
    {
        HandbookBuildPlan done = Plan(HandbookBuildStage.Done);
        Assert.Equal(HandbookBuildStatusKind.Ready, HandbookBuildStatus.Kind(FullText, done));
        Assert.Equal(HandbookBuildStatusKind.IndexingPages, HandbookBuildStatus.Kind(FullTextPending, done));
        Assert.Equal(HandbookBuildStatusKind.IndexingPages, HandbookBuildStatus.Kind(TitlesOnly, done));
        Assert.Equal(HandbookBuildStatusKind.IndexingPages, HandbookBuildStatus.Kind(SomeIndexed, done));

        HandbookBuildPlan reindexed = Plan(HandbookBuildStage.Reindex);
        Assert.True(reindexed.ReindexDone());
        Assert.Equal(HandbookBuildStatusKind.Ready, HandbookBuildStatus.Kind(FullText, reindexed));
    }

    [Fact]
    public void SettledBuildIsIncompleteWhateverTheIndexSays()
    {
        HandbookBuildPlan settled = Plan(HandbookBuildStage.ItemPages, settle: true);
        Assert.True(settled.Incomplete);
        Assert.Equal(HandbookBuildStatusKind.Incomplete, HandbookBuildStatus.Kind(FullText, settled));
        Assert.Equal(HandbookBuildStatusKind.Incomplete, HandbookBuildStatus.Kind(FullTextPending, settled));
        Assert.Equal(HandbookBuildStatusKind.Incomplete, HandbookBuildStatus.Kind(Empty, settled));
    }

    [Theory]
    [InlineData(HandbookBuildStage.Titles)]
    [InlineData(HandbookBuildStage.Recipes)]
    [InlineData(HandbookBuildStage.ItemPages)]
    [InlineData(HandbookBuildStage.ForeignPages)]
    [InlineData(HandbookBuildStage.Reindex)]
    public void CachedWhileBuildingFromCache(HandbookBuildStage stage)
    {
        HandbookBuildPlan plan = Plan(stage, fromCache: true);
        Assert.Equal(HandbookBuildStatusKind.Cached, HandbookBuildStatus.Kind(Empty, plan));
        Assert.Equal(HandbookBuildStatusKind.Cached, HandbookBuildStatus.Kind(FullTextPending, plan));
    }

    [Fact]
    public void FinishedCachedBuildIsReadyOrIncomplete()
    {
        HandbookBuildPlan done = Plan(HandbookBuildStage.Done, fromCache: true);
        Assert.True(done.FromCache);
        Assert.Equal(HandbookBuildStatusKind.Ready, HandbookBuildStatus.Kind(FullText, done));
        Assert.Equal(HandbookBuildStatusKind.IndexingPages, HandbookBuildStatus.Kind(FullTextPending, done));

        HandbookBuildPlan settled = Plan(HandbookBuildStage.Recipes, fromCache: true, settle: true);
        Assert.Equal(HandbookBuildStatusKind.Incomplete, HandbookBuildStatus.Kind(FullText, settled));
    }

    [Fact]
    public void KindNullArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookBuildStatus.Kind(null!, new HandbookBuildPlan()));
        Assert.Throws<ArgumentNullException>(() => HandbookBuildStatus.Kind(FullText, null!));
    }

    [Theory]
    [InlineData(HandbookBuildStatusKind.Loading, "loading")]
    [InlineData(HandbookBuildStatusKind.IndexingNames, "names")]
    [InlineData(HandbookBuildStatusKind.IndexingRecipes, "recipes")]
    [InlineData(HandbookBuildStatusKind.IndexingPages, "pages")]
    [InlineData(HandbookBuildStatusKind.AddingModPages, "modpages")]
    [InlineData(HandbookBuildStatusKind.Ready, "ready")]
    [InlineData(HandbookBuildStatusKind.Incomplete, "incomplete")]
    [InlineData(HandbookBuildStatusKind.Failed, "failed")]
    [InlineData(HandbookBuildStatusKind.Cached, "cached")]
    public void PhaseNamesAreStable(HandbookBuildStatusKind kind, string expected)
        => Assert.Equal(expected, HandbookBuildStatus.PhaseName(kind));

    [Fact]
    public void PhaseNamesAreExactlyTheOnesDocumentedInApiMd()
    {
        string[] names = Enum.GetValues<HandbookBuildStatusKind>().Select(HandbookBuildStatus.PhaseName).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());

        string api = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "API.md"));
        string row = api.Split('\n').Single(l => l.StartsWith("| `GetStatus`", StringComparison.Ordinal));
        string phaseCell = row.Substring(row.IndexOf("`Phase`:", StringComparison.Ordinal));
        phaseCell = phaseCell.Substring(0, phaseCell.IndexOf('.'));
        string[] documented = Regex.Matches(phaseCell, "`([a-z]+)`").Select(m => m.Groups[1].Value)
            .Where(n => n is not ("Phase" or "inactive")).ToArray();

        Assert.Equal(documented.OrderBy(n => n, StringComparer.Ordinal), names.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(HandbookBuildStatusKind.Ready, true)]
    [InlineData(HandbookBuildStatusKind.Incomplete, true)]
    [InlineData(HandbookBuildStatusKind.Cached, false)]
    [InlineData(HandbookBuildStatusKind.Failed, false)]
    [InlineData(HandbookBuildStatusKind.IndexingPages, false)]
    [InlineData(HandbookBuildStatusKind.Loading, false)]
    public void IsComplete(HandbookBuildStatusKind kind, bool expected) => Assert.Equal(expected, HandbookBuildStatus.IsComplete(kind));

    [Fact]
    public void OrderBandsAreCustomThenRecipeThenStack()
    {
        Assert.Equal(0, HandbookOrder.Custom(0));
        Assert.Equal(0, HandbookOrder.Custom(-5));
        Assert.Equal(17, HandbookOrder.Custom(17));
        Assert.Equal(HandbookOrder.RecipeBase - 1, HandbookOrder.Custom(int.MaxValue));

        Assert.Equal(HandbookOrder.RecipeBase, HandbookOrder.Recipe(0));
        Assert.Equal(HandbookOrder.RecipeBase, HandbookOrder.Recipe(int.MinValue));
        Assert.Equal(HandbookOrder.RecipeBase + 3, HandbookOrder.Recipe(3));
        Assert.Equal(HandbookOrder.StackBase - 1, HandbookOrder.Recipe(int.MaxValue));

        Assert.Equal(HandbookOrder.StackBase, HandbookOrder.Stack(0));
        Assert.Equal(HandbookOrder.StackBase, HandbookOrder.Stack(-1));
        Assert.Equal(HandbookOrder.StackBase + 42, HandbookOrder.Stack(42));
        Assert.Equal(int.MaxValue, HandbookOrder.Stack(int.MaxValue)); // no overflow

        Assert.True(HandbookOrder.Custom(int.MaxValue) < HandbookOrder.Recipe(int.MinValue));
        Assert.True(HandbookOrder.Recipe(int.MaxValue) < HandbookOrder.Stack(int.MinValue));
        Assert.True(HandbookOrder.Recipe(1) < HandbookOrder.Recipe(2));
        Assert.True(HandbookOrder.Stack(1) < HandbookOrder.Stack(2));
    }

    private static string RepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EvenBetterHandbook.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("EvenBetterHandbook.sln not found above " + AppContext.BaseDirectory);
    }
}
