extern alias mod;

using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Xunit;
using ModCore = mod::EvenBetterHandbook.Core;
using ModRuntime = mod::EvenBetterHandbook.Runtime;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// The first seconds of a session, frame by frame: the page index is ready early because it goes before the build, the recipe worker waits for
/// it, and it asks the stacks while no worker goes through them.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class HandbookSessionStartTests : HandbookTestWorld
{
    /// <summary>The build starts long before 0, so that nothing the session does every quarter of a second is due.</summary>
    private const long Started = -100_000;

    private const long Limit = 30_000;

    private readonly string dataPath = GamePaths.DataPath;
    private readonly ManualResetEventSlim indexMayRead = new(initialState: true);
    private readonly ModRuntime.HandbookSession session;
    private readonly ItemStack[] all;
    private long now = Started;

    public HandbookSessionStartTests()
    {
        GamePaths.DataPath = root;
        var answers = ((GameStub)(object)capi).Answers;
        answers["get_ElapsedMilliseconds"] = _ => now;
        ITagRegistry<TagSet> tags = PageGameTests.Tags();
        int mainThread = Environment.CurrentManagedThreadId;
        answers["get_CollectibleTagRegistry"] = _ =>
        {
            if (Environment.CurrentManagedThreadId != mainThread)
            {
                indexMayRead.Wait(TimeSpan.FromSeconds(60));
            }
            return tags;
        };
        for (int i = 0; i < 12; i++)
        {
            Add("game:thing-" + i, new Item());
        }
        all = stacks.ToArray();
        cache["handbookallstacks"] = all;
        // One title and one question a frame.
        var config = new ModCore.HandbookConfig { FrameBudgetMs = 0.0001 };
        session = new ModRuntime.HandbookSession(null!, capi, logger, config, (ModSystemSurvivalHandbook)RuntimeHelpers.GetUninitializedObject(typeof(ModSystemSurvivalHandbook)),
            harmony, new ModCore.HandbookOnceLog());
    }

    public override void Dispose()
    {
        indexMayRead.Set();
        session.Dispose();
        // The recipe worker looks at the game's own classes: not while the next test patches them.
        var working = AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "backgroundWork");
        SpinWait.SpinUntil(() => (int)working.GetValue(session.Builder)! == 0, 30_000);
        GamePaths.DataPath = dataPath;
        base.Dispose();
    }

    private void Start()
    {
        session.Builder.StartBuild(Array.Empty<GuiHandbookPage>(), all);
        session.PageIndex!.Begin(all, session.Builder.Plan.Builds, 0);
    }

    private bool RecipesStarted => (bool)AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "recipeStarted").GetValue(session.Builder)!;

    private int Titled => (int)AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "titled").GetValue(session.Builder)!;

    private string IndexStage => AccessTools.Field(session.PageIndex!.GetType(), "run").GetValue(session.PageIndex) is { } run
        ? AccessTools.Field(run.GetType(), "Stage").GetValue(run)!.ToString()! : "";

    private void Frame() => session.OnRenderFrame(0.016f, EnumRenderStage.Before);

    private void FramesUntil(Func<bool> done, string what)
    {
        for (var watch = Stopwatch.StartNew(); !done(); Thread.Sleep(1))
        {
            Assert.True(watch.ElapsedMilliseconds < 30_000, what + "; " + string.Join("\n", log));
            Frame();
        }
    }

    [Fact]
    public void TheIndexAsksBeforeTheBuildGetsAFrame()
    {
        Start();
        Assert.True(SpinWait.SpinUntil(() => IndexStage == "Asking", 30_000));
        for (int frame = 0; IndexStage == "Asking"; frame++)
        {
            Assert.True(frame < 100, "it asks nothing");
            Frame();
            Assert.Equal(0, Titled);
        }
        FramesUntil(() => session.PageIndex!.IsReady, "the index is not ready");
        Assert.Equal(all.Length, session.PageIndex!.Counts!.Recomputed);
        FramesUntil(() => RecipesStarted, "the recipes do not start");
        Assert.Equal(all.Length, Titled);
        Assert.Empty(log);
    }

    [Fact]
    public void TheRecipesWaitForTheIndexAndItIsReadyWithoutTheBuild()
    {
        indexMayRead.Reset();
        Start();
        FramesUntil(() => Titled == all.Length, "the titles are not made");
        for (int frame = 0; frame < 20; frame++)
        {
            Frame();
        }
        Assert.False(RecipesStarted);
        now = Started + Limit - 1;
        Frame();
        Assert.False(RecipesStarted);

        indexMayRead.Set();
        FramesUntil(() => session.PageIndex!.IsReady || RecipesStarted, "the index is not ready");
        Assert.True(IndexStage != "Asking", "the recipes did not wait for the questions");
        FramesUntil(() => RecipesStarted, "the recipes do not start");
        Assert.Empty(log);
    }

    [Fact]
    public void TheRecipesDoNotWaitLongerThanTheLimit()
    {
        indexMayRead.Reset();
        Start();
        FramesUntil(() => Titled == all.Length, "the titles are not made");
        Frame();
        Assert.False(RecipesStarted);
        now = Started + Limit;
        Frame();
        Assert.True(RecipesStarted);
        Assert.False(session.PageIndex!.IsReady);
    }

    [Fact]
    public void NothingIsAskedWhileTheCacheLoadGoesThroughTheStacksHoweverLongItTakes()
    {
        Start();
        object store = AccessTools.Field(typeof(ModRuntime.HandbookSession), "store").GetValue(session)!;
        var loading = AccessTools.Field(store.GetType(), "loading");
        Assert.True(session.Builder.IsQuiet);
        loading.SetValue(store, 1);
        session.Builder.ExpectStore();
        Assert.True(SpinWait.SpinUntil(() => IndexStage == "Asking", 30_000));
        now = Started + 2 * Limit;
        // The build itself goes on by now.
        for (int frame = 0; frame < 50; frame++)
        {
            Frame();
            Assert.False(session.Builder.IsQuiet);
        }
        Assert.Equal("Asking", IndexStage);
        Assert.True(RecipesStarted);
        loading.SetValue(store, 0);
        FramesUntil(() => session.PageIndex!.IsReady, "the index is not ready");
    }

    private ModCore.HandbookBuildStage BuildStage => session.Builder.Plan.Stage;

    private bool RecipesFinished => (bool)AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "recipeFinished").GetValue(session.Builder)!;

    [Fact]
    public void TheIndexAsksBetweenTheRecipesAndTheItemPagesWhenTheRecipesDidNotWait()
    {
        indexMayRead.Reset();
        Start();
        FramesUntil(() => Titled == all.Length, "the titles are not made");
        now = Started + Limit;
        FramesUntil(() => RecipesFinished, "the recipes do not end");
        indexMayRead.Set();
        FramesUntil(() => IndexStage != "Restoring", "the index restores forever");
        for (int frame = 0; IndexStage == "Asking"; frame++)
        {
            Assert.True(frame < 10_000, "the index cannot ask");
            Assert.Equal(ModCore.HandbookBuildStage.Recipes, BuildStage);
            Frame();
        }
        FramesUntil(() => session.PageIndex!.IsReady && BuildStage != ModCore.HandbookBuildStage.Recipes, "the index is not ready or the build stands still");
        Assert.Equal(all.Length, session.PageIndex!.Counts!.Recomputed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheItemPagesDoNotWaitForeverOrDuringACacheLoad(bool loading)
    {
        Start();
        session.Builder.HoldRecipes = () => true;
        session.Builder.StoreLoading = () => loading;
        now = Started + Limit;
        if (!loading)
        {
            FramesUntil(() => RecipesFinished, "the recipes do not end");
            for (int frame = 0; frame < 20; frame++)
            {
                Frame();
            }
            Assert.Equal(ModCore.HandbookBuildStage.Recipes, BuildStage);
            now += Limit - 1;
            Frame();
            Assert.Equal(ModCore.HandbookBuildStage.Recipes, BuildStage);
            now++;
        }
        FramesUntil(() => BuildStage != ModCore.HandbookBuildStage.Titles && BuildStage != ModCore.HandbookBuildStage.Recipes, "the item pages do not start");
    }

    [Fact]
    public void TheLogSaysOnceWhatTheIndexWaitsFor()
    {
        var notes = new System.Collections.Generic.List<string>();
        ((GameStub)(object)logger).Answers["Notification"] = a =>
        {
            string note = string.Format((string)a[0]!, a.Length > 1 && a[1] is object[] values ? values : []);
            lock (notes)
            {
                notes.Add(note);
            }
            return null;
        };
        string[] Waits()
        {
            lock (notes)
            {
                return notes.Where(n => n.Contains("Still waiting", StringComparison.Ordinal)).ToArray();
            }
        }
        Start();
        object store = AccessTools.Field(typeof(ModRuntime.HandbookSession), "store").GetValue(session)!;
        var loading = AccessTools.Field(store.GetType(), "loading");
        loading.SetValue(store, 1);
        Assert.True(SpinWait.SpinUntil(() => IndexStage == "Asking", 30_000));
        Frame();
        now += 59_999;
        Frame();
        Assert.Empty(Waits());
        now++;
        Frame();
        Assert.Contains("after 60 s, for the load of the handbook cache;", Assert.Single(Waits()));
        now += 30_000;
        Frame();
        Assert.Single(Waits());
        loading.SetValue(store, 0);
        FramesUntil(() => session.PageIndex!.IsReady, "the index is not ready");
    }

    [Fact]
    public void ACacheLoadThatCannotStartCancelsTheOldOneAndIsQuietOnlyWhenThatEnded()
    {
        session.Builder.StartBuild(Array.Empty<GuiHandbookPage>(), all);
        object store = AccessTools.Field(typeof(ModRuntime.HandbookSession), "store").GetValue(session)!;
        var loading = AccessTools.Field(store.GetType(), "loading");
        using var old = new CancellationTokenSource();
        AccessTools.Field(store.GetType(), "loadCancel").SetValue(store, old);
        loading.SetValue(store, 1);
        // A rebuild, and what the load needs from the game cannot be read.
        session.Builder.StartBuild(Array.Empty<GuiHandbookPage>(), all);
        var answers = ((GameStub)(object)capi).Answers;
        var world = answers["get_World"];
        answers["get_World"] = _ => throw new InvalidOperationException("no world");
        AccessTools.Method(typeof(ModRuntime.HandbookSession), "BeginStoreLoad").Invoke(session, [all, false]);
        answers["get_World"] = world;
        Assert.Contains("could not be looked up", Assert.Single(log));
        Assert.True(old.IsCancellationRequested);
        Assert.False(session.Builder.IsQuiet);
        loading.SetValue(store, 0);
        Assert.True(session.Builder.IsQuiet);
    }

    [Fact]
    public void ACancelledCacheLoadDoesNotWaitForAWrite()
    {
        var never = new System.Threading.Tasks.TaskCompletionSource();
        var wait = AccessTools.Method(typeof(ModRuntime.HandbookShardStore), "WaitQuietly");
        using var cancel = new CancellationTokenSource();
        var waiting = System.Threading.Tasks.Task.Run(() => wait.Invoke(null, [never.Task, cancel.Token]));
        cancel.Cancel();
        Assert.True(SpinWait.SpinUntil(() => waiting.IsCompletedSuccessfully, 10_000));
    }

    [Fact]
    public void NothingIsAskedWhileTheRecipeWorkerRuns()
    {
        Start();
        Assert.True(session.Builder.IsQuiet);
        AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "recipeStarted").SetValue(session.Builder, true);
        Assert.False(session.Builder.IsQuiet);
        AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "recipeFinished").SetValue(session.Builder, true);
        Assert.True(session.Builder.IsQuiet);
        var working = AccessTools.Field(typeof(ModRuntime.HandbookBuilder), "backgroundWork");
        working.SetValue(session.Builder, 1);
        Assert.False(session.Builder.IsQuiet);
        working.SetValue(session.Builder, 0);
    }
}
