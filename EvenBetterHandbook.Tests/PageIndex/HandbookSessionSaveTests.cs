extern alias mod;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;
using Xunit;
using ModCore = mod::EvenBetterHandbook.Core;
using ModRuntime = mod::EvenBetterHandbook.Runtime;
using ModSearch = mod::EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// What a real session saves of its running build, frame by frame, and what the next one makes of it: the pages the build made with everything
/// they need, and no others.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class HandbookSessionSaveTests : HandbookTestWorld
{
    private const int Count = 8;

    private const string ForeignId = "ebh-tests-session-save";

    private readonly string dataPath = GamePaths.DataPath;
    private readonly Harmony foreign = new(ForeignId);
    private readonly ItemStack[] all;
    private readonly string[] codes;

    public HandbookSessionSaveTests()
    {
        GamePaths.DataPath = root;
        ((GameStub)(object)capi).Answers["get_ElapsedMilliseconds"] = _ => 0L;
        for (int i = 0; i < Count; i++)
        {
            Add((i % 3 == 0 ? "other:thing-" : "game:thing-") + i, new Described());
        }
        all = stacks.ToArray();
        codes = all.Select(GuiHandbookItemStackPage.PageCodeForStack).ToArray();
        cache["handbookallstacks"] = all;
        changedPage = null;
    }

    public override void Dispose()
    {
        Written();
        foreign.UnpatchAll(ForeignId);
        AccessTools.Field(typeof(ModRuntime.HandbookLoadTimings), "current").SetValue(null, null);
        GamePaths.DataPath = dataPath;
        base.Dispose();
    }

    // ---------- sessions ----------

    private static void Written() => ((Task)AccessTools.Property(typeof(ModRuntime.HandbookShardStore), "Tail").GetValue(null)!).Wait(30_000);

    private static T Of<T>(ModRuntime.HandbookSession session, string field)
        => (T)AccessTools.Field(typeof(ModRuntime.HandbookBuilder), field).GetValue(session.Builder)!;

    private static ModRuntime.HandbookShardStore Store(ModRuntime.HandbookSession session)
        => (ModRuntime.HandbookShardStore)AccessTools.Field(typeof(ModRuntime.HandbookSession), "store").GetValue(session)!;

    /// <summary>A session whose build does one thing a frame.</summary>
    private ModRuntime.HandbookSession Begin(bool full = false)
    {
        var session = new ModRuntime.HandbookSession(null!, capi, logger, new ModCore.HandbookConfig { FrameBudgetMs = 0.0001, UsePageIndex = false },
            (ModSystemSurvivalHandbook)RuntimeHelpers.GetUninitializedObject(typeof(ModSystemSurvivalHandbook)), harmony, new ModCore.HandbookOnceLog());
        session.Builder.StartBuild([], all, full);
        AccessTools.Method(typeof(ModRuntime.HandbookSession), "BeginStoreLoad").Invoke(session, [all, true]);
        return session;
    }

    private void Until(ModRuntime.HandbookSession session, Func<bool> done, string what)
    {
        for (var watch = Stopwatch.StartNew(); !done(); Thread.Sleep(1))
        {
            Assert.True(watch.ElapsedMilliseconds < 30_000, what + "; " + string.Join("\n", log));
            session.OnRenderFrame(0.016f, EnumRenderStage.Before);
        }
    }

    private void UntilAllPagesAreBuilt(ModRuntime.HandbookSession session)
        => Until(session, () => session.Builder.Plan.Stage > ModCore.HandbookBuildStage.ItemPages, "the item pages are not built");

    private ModRuntime.HandbookStoreLoad Loaded(ModRuntime.HandbookSession session)
    {
        Until(session, () => session.Builder.StoreLoad is not null, "no load");
        return session.Builder.StoreLoad!;
    }

    /// <summary>The player leaves the world.</summary>
    private static void End(ModRuntime.HandbookSession session)
    {
        session.Dispose();
        SpinWait.SpinUntil(() => Of<int>(session, "backgroundWork") == 0, 30_000);
        Written();
    }

    /// <summary>The build ends and is written, as the session does when the search is ready; then the player leaves.</summary>
    private void Finish(ModRuntime.HandbookSession session, ModRuntime.HandbookStoreLoad load)
    {
        Until(session, () => session.Builder.Plan.Stage == ModCore.HandbookBuildStage.Done, "the build does not end");
        Assert.True(SpinWait.SpinUntil(() => session.Indexer.Status.PendingWork == 0, 30_000));
        Store(session).BeginWrite(load, session.Builder.WriteSnapshot(session.Indexer.Index.GetEntries()));
        session.Builder.ReleaseStoreLoad();
        End(session);
    }

    private static IEnumerable<string> Saved(ModRuntime.HandbookStoreLoad load) => load.Resumed.Pages.Order(StringComparer.Ordinal);

    private IEnumerable<string> Codes(params int[] without) => codes.Where((_, i) => !without.Contains(i)).Order(StringComparer.Ordinal);

    // ---------- the pages ----------

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(Count)]
    public void TheItemPagesABuildMadeAreThereForTheNextOne(int left)
    {
        ModRuntime.HandbookSession first = Begin();
        Until(first, () => Of<int>(first, "constructedCount") >= left, "no item pages");
        Assert.Equal(left, Of<int>(first, "constructedCount"));
        End(first);

        ModRuntime.HandbookSession second = Begin();
        ModRuntime.HandbookStoreLoad load = Loaded(second);
        Assert.Equal(ModCore.HandbookBuildState.Unfinished, load.State);
        Assert.Equal(left, load.Resumed.Pages.Count);
        Assert.Equal(Count - left, load.Resumed.Names.Count);
        // As the game's constructor described them.
        foreach (ModCore.HandbookShardEntry entry in load.Resumed.Shards.SelectMany(s => s.Entries))
        {
            var page = new GuiHandbookItemStackPage(capi, all[Array.IndexOf(codes, entry.PageCode)]);
            Assert.Contains("what thing", page.TextCacheAll);
            Assert.Equal((page.TextCacheTitle, page.TextCacheAll), (entry.Entry.Title, entry.Entry.Body));
        }
        UntilAllPagesAreBuilt(second);
        Assert.Equal((left, Count - left), (Of<int>(second, "resumedPages"), Of<int>(second, "constructedCount")));
        End(second);

        // What came from disk and what was made then: all of it.
        ModRuntime.HandbookSession third = Begin();
        Assert.Equal(Codes(), Saved(Loaded(third)));
        End(third);
    }

    [Fact]
    public void APageOpenedBeforeTheRecipesIsMadeAgainNextTime()
    {
        ModRuntime.HandbookSession first = Begin();
        Until(first, () => first.Pages.Knows(codes[2]), "no names");
        Assert.True(first.Builder.Plan.Stage <= ModCore.HandbookBuildStage.Recipes);
        Assert.IsType<GuiHandbookItemStackPage>(first.Pages.Materialize(codes[2]));
        UntilAllPagesAreBuilt(first);
        End(first);

        ModRuntime.HandbookSession second = Begin();
        ModRuntime.HandbookStoreLoad load = Loaded(second);
        Assert.Equal(Codes(without: 2), Saved(load));
        Assert.Equal([codes[2]], load.Resumed.Names.Keys);
        End(second);
    }

    private static void NoPies() => throw new InvalidOperationException("no pies");

    [Fact]
    public void WithoutTheRecipesOnlyTheNamesAreKept()
    {
        foreign.Patch(AccessTools.Method(typeof(BlockPie), nameof(BlockPie.GetHandbookRecipes)), prefix: new HarmonyMethod(typeof(HandbookSessionSaveTests), nameof(NoPies)));
        cache.Remove("handbookpierecipes");
        ModRuntime.HandbookSession first = Begin();
        UntilAllPagesAreBuilt(first);
        Assert.Equal(Count, Of<int>(first, "constructedCount"));
        End(first);

        ModRuntime.HandbookSession second = Begin();
        ModRuntime.HandbookStoreLoad load = Loaded(second);
        Assert.Empty(load.Resumed.Pages);
        Assert.Equal(Count, load.Resumed.Names.Count);
        End(second);
    }

    [Fact]
    public void OfAFullRebuildNothingIsKept()
    {
        ModRuntime.HandbookSession first = Begin(full: true);
        string folder = Loaded(first).Directory;
        UntilAllPagesAreBuilt(first);
        End(first);
        Assert.False(Directory.Exists(folder) && Directory.GetFiles(folder, "*" + ModCore.HandbookPartialFormat.Extension).Length > 0);

        ModRuntime.HandbookSession second = Begin();
        ModRuntime.HandbookStoreLoad load = Loaded(second);
        Assert.Equal(ModCore.HandbookBuildState.Unknown, load.State);
        Assert.False(load.GoesOn);
        End(second);
    }

    private static string? changedPage;

    /// <summary>Another mod that writes into a page of the finished list.</summary>
    private static void ChangePage(List<GuiHandbookPage> __result)
    {
        foreach (GuiHandbookItemStackPage page in __result.OfType<GuiHandbookItemStackPage>().Where(p => p.PageCode == changedPage))
        {
            page.TextCacheAll = "written by another mod";
        }
    }

    [Fact]
    public void AResumedPageAnotherModChangesAfterwardsIsNotTakenFromTheCacheAgain()
    {
        foreign.Patch(AccessTools.Method(typeof(ModSystemSurvivalHandbook), "onCreatePagesAsync"), postfix: new HarmonyMethod(typeof(HandbookSessionSaveTests), nameof(ChangePage)));
        ModRuntime.HandbookSession first = Begin();
        Until(first, () => Of<int>(first, "constructedCount") == Count, "no item pages");
        End(first);

        changedPage = codes[4];
        ModRuntime.HandbookSession second = Begin();
        ModRuntime.HandbookStoreLoad load = Loaded(second);
        Assert.Equal(Count, load.Resumed.Pages.Count);
        Finish(second, load);
        Assert.Equal(Count, Of<int>(second, "resumedPages"));

        ModRuntime.HandbookSession third = Begin();
        load = Loaded(third);
        Assert.Equal(ModCore.HandbookBuildState.Complete, load.State);
        ModCore.HandbookShardEntry changed = load.Shards.SelectMany(s => s.Entries).Single(e => e.PageCode == codes[4]);
        Assert.Contains("written by another mod", changed.Entry.Body);
        Assert.Null(changed.Fingerprint);
        for (int i = 0; i < Count; i++)
        {
            Assert.True(load.Plan.TryGetDecision(codes[i], out ModCore.HandbookPageDecision decision));
            Assert.Equal(i != 4, decision.Action == ModCore.HandbookReuseAction.Reuse);
        }
        End(third);
    }

    // ---------- a save that fails ----------

    [Fact]
    public void WhatCouldNotBeSavedIsSavedLaterOnceAndNotAtEveryFrame()
    {
        ModRuntime.HandbookSession session = Begin();
        // The recipe worker saves to the same folder.
        session.Builder.HoldRecipes = () => true;
        string folder = Loaded(session).Directory;
        Until(session, () => Of<int>(session, "titled") >= 4, "no names");
        int named = Of<int>(session, "titled");
        ModRuntime.HandbookShardStore store = Store(session);
        MethodInfo save = AccessTools.Method(typeof(ModRuntime.HandbookSession), "MaybeSaveProgress");
        void At(long now)
        {
            save.Invoke(session, [now, false]);
            Written();
        }
        string[] Segments() => Directory.Exists(folder) ? Directory.GetFiles(folder, "*" + ModCore.HandbookPartialFormat.Extension) : [];

        // A file where the folder belongs.
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        File.WriteAllText(folder, "");
        At(10_000);
        Assert.Equal(1, store.FailedSaves);
        Assert.False(session.Builder.HasUnsaved);
        // Twice as long until the next one, then four times.
        At(29_999);
        Assert.Equal(1, store.FailedSaves);
        Assert.True(session.Builder.HasUnsaved);
        At(30_000);
        Assert.Equal(2, store.FailedSaves);
        File.Delete(folder);
        At(69_999);
        Assert.Empty(Segments());
        At(70_000);
        Assert.Equal(0, store.FailedSaves);
        Assert.Contains("saving the results", Assert.Single(log));

        ModCore.HandbookPartialReadResult read;
        using (FileStream stream = File.OpenRead(Assert.Single(Segments())))
        {
            read = ModCore.HandbookPartialFormat.Read(stream, session.Builder.StoreLoad!.Context.Hash);
        }
        Assert.Equal(ModCore.HandbookPartialKind.Names, read.Kind);
        Assert.Equal(codes.Take(named).Order(StringComparer.Ordinal), read.Entries.Select(e => e.PageCode).Order(StringComparer.Ordinal));
        // Nothing is left of it.
        At(1_000_000);
        Assert.Single(Segments());
        End(session);
    }

    [Fact]
    public void WhatAnEarlierBuildCouldNotSaveIsNotSavedForThisOne()
    {
        ModRuntime.HandbookSession session = Begin();
        ModRuntime.HandbookStoreLoad load = Loaded(session);
        session.Builder.TakeUnsaved();
        var page = new ModRuntime.HandbookUnsavedPage(0, new ModSearch.HandbookEntry { Key = codes[0], Title = "name", Body = "", IsItemPage = true }, NameOnly: true);
        session.Builder.KeepAgain(load.BuildId - 1, [page]);
        Assert.False(session.Builder.HasUnsaved);
        session.Builder.KeepAgain(load.BuildId, [page]);
        Assert.True(session.Builder.HasUnsaved);
        session.Builder.TakeUnsaved();
        // The whole build is on its way to the cache.
        session.Builder.ReleaseStoreLoad();
        session.Builder.KeepAgain(load.BuildId, [page]);
        Assert.False(session.Builder.HasUnsaved);
        End(session);
    }

    // ---------- the timing lines ----------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheTimingLinesTellAResumedBuildFromAColdAndAWarmOne(bool pages)
    {
        Assert.Equal("cold", CacheState());
        ModRuntime.HandbookSession left = Begin();
        Loaded(left);
        Until(left, () => Of<int>(left, pages ? "constructedCount" : "titled") > 0, "nothing is made");
        End(left);
        Assert.Equal("resumed", CacheState());
    }

    private static ModCore.HandbookValstacksCache Matches(ModRuntime.HandbookStoreLoad load)
        => new(load.ValstacksKey!.Value, [1, 2], [new ModCore.HandbookValstacksRecipe("meal", [])]);

    [Fact]
    public void WithOnlyRecipeIngredientsOfAnUnfinishedBuildItIsAResumedOne()
    {
        ModRuntime.HandbookSession left = Begin();
        left.Builder.HoldRecipes = () => true;
        ModRuntime.HandbookStoreLoad load = Loaded(left);
        Store(left).BeginSaveMatches(load.Directory, load.Context.Hash, ModCore.HandbookValstacksFormat.FileName, () => Matches(load));
        left.Builder.TakeUnsaved();
        End(left);
        Assert.Empty(Directory.GetFiles(load.Directory, "*" + ModCore.HandbookPartialFormat.Extension));
        Assert.Equal("resumed", CacheState());
    }

    [Fact]
    public void PartialMatchesLeftBehindAFinishedBuildDoNotMakeTheNextOneAResumedOne()
    {
        ModRuntime.HandbookSession whole = Begin();
        ModRuntime.HandbookStoreLoad load = Loaded(whole);
        Finish(whole, load);
        string left = Path.Combine(load.Directory, ModCore.HandbookValstacksFormat.PartialFileName(ModCore.HandbookValstacksFormat.FileName));
        using (FileStream stream = File.Create(left))
        {
            ModCore.HandbookValstacksFormat.Write(stream, load.Context.Hash, Matches(load), partial: true);
        }
        var store = new ModRuntime.HandbookShardStore(logger, new ModCore.HandbookOnceLog(), Path.GetDirectoryName(load.Directory)!);
        store.BeginLoad(99, 99, all, ModRuntime.HandbookFingerprinter.Capture(capi, logger, new ModCore.HandbookOnceLog()), load.Context, preview: true);
        ModRuntime.HandbookStoreLoad? next = null;
        Assert.True(SpinWait.SpinUntil(() => (next = store.TakeLoaded()) is not null, 30_000));
        // They are there and still hold.
        Assert.Equal(ModCore.HandbookBuildState.Complete, next!.State);
        Assert.Equal(next.ValstacksKey, next.PartialValstacks?.MatchingKey);
        Assert.False(next.GoesOn);
        Assert.Equal("warm", CacheState());
    }

    /// <summary>The cache state of the lines of a new session, which leaves nothing for the next one.</summary>
    private string CacheState()
    {
        object timings = AccessTools.GetDeclaredConstructors(typeof(ModRuntime.HandbookLoadTimings)).Single(c => !c.IsStatic).Invoke([capi, logger, "ebh", "test", "pending"]);
        AccessTools.Field(typeof(ModRuntime.HandbookLoadTimings), "current").SetValue(null, timings);
        ModRuntime.HandbookSession session = Begin();
        // As at the first build of a world.
        AccessTools.Field(typeof(ModRuntime.HandbookSession), "timingCachePending").SetValue(session, true);
        Loaded(session);
        string state = (string)AccessTools.Field(typeof(ModRuntime.HandbookLoadTimings), "cache").GetValue(timings)!;
        AccessTools.Field(typeof(ModRuntime.HandbookLoadTimings), "current").SetValue(null, null);
        session.Builder.TakeUnsaved();
        End(session);
        return state;
    }
}
