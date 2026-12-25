extern alias mod;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using Parts = mod::EvenBetterHandbook.Vanilla.PagePartTimings;
using Patches = mod::EvenBetterHandbook.PageIndex.PageBuilderPatches;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Where the time of a page of the game's own builder goes (<c>LogPageTimings</c>): sections, and other mods by their Harmony id.</summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PagePartTimingsTests : HandbookTestWorld
{
    private const string Slow = "ebh-tests-slowmod";
    private readonly Harmony foreign = new(Slow);

    public override void Dispose()
    {
        foreign.UnpatchAll(Slow);
        Parts.OnUnpatched();
        base.Dispose();
    }

    private static void SlowPostfix() => Thread.Sleep(30);

    private static bool slowBefore;

    private static void SlowPrefix() => slowBefore = Thread.Yield() || !slowBefore;

    private static void Throwing() => throw new InvalidOperationException("a mod failed");

    private ItemStack[] MakeWorld()
    {
        for (int i = 0; i < 20; i++)
        {
            Add("game:thing-" + i, new Item());
        }
        Recipe("game:thing-1", Exact("game:thing-2"));
        return stacks.ToArray();
    }

    private Dictionary<string, (double Ms, int Calls)> Time(ItemStack stack, ItemStack[] all)
    {
        Parts.Open();
        Build(stack, all);
        return Parts.Close().ToDictionary(e => e.Part + "|" + e.Owner, e => (e.Ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, e.Calls));
    }

    [Fact]
    public void AnotherModsTimeIsCountedForItAndItsSection()
    {
        ItemStack[] all = MakeWorld();
        List<string> plain = Build(all[1], all);
        using Game.PageIndexService service = Load(all);
        Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => service.Feed);
        Parts.Start(harmony, logger);
        // Patches that come after the timings are found too.
        foreign.Patch(AccessTools.Method(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "addProcessesIntoInfo"),
            new HarmonyMethod(typeof(PagePartTimingsTests), nameof(SlowPrefix)), new HarmonyMethod(typeof(PagePartTimingsTests), nameof(SlowPostfix)));
        Parts.Cover();
        Dictionary<string, (double Ms, int Calls)> times = Time(all[1], all);
        Assert.InRange(times["addProcessesIntoInfo|" + Slow].Ms, 25, 2000);
        Assert.Equal(2, times["addProcessesIntoInfo|" + Slow].Calls);
        Assert.Equal(1, times["addProcessesIntoInfo|"].Calls);
        Assert.True(times["addCreatedByInfo|evenbetterhandbook"].Calls > 0);
        Assert.True(times["(start)|evenbetterhandbook"].Calls > 0);
        Assert.All(new[] { "(start)|", "(stack loop)|", "(other)|", "addIngredientForInfo|", "addEatenByInfo|", "addStoredInInfo|" }, part => Assert.Contains(part, times.Keys));
        Assert.DoesNotContain(times.Keys, key => key.EndsWith("|" + Slow, StringComparison.Ordinal) && !key.StartsWith("addProcessesIntoInfo", StringComparison.Ordinal));
        Assert.Empty(Parts.Close());

        // Measuring changes no page, and the index is used as without it.
        Assert.Equal(plain, Build(all[1], all));
        Game.PageBuildUse use = Patches.Last!;
        Assert.Equal(Game.PageFullListReason.None, use.StackReason);
        Assert.Equal("all:notRememberedYet", use.Outputs);
        Assert.Equal(0, use.Pies);
        Assert.Empty(use.FullSectionMethods);
        Assert.Empty(log);
    }

    private static void Nothing()
    {
    }

    /// <summary>
    /// Build workers and the page index read these methods, now or at a later rebuild. Patching one again could lose the other mod's patch, and
    /// what they read then would be saved.
    /// </summary>
    [Fact]
    public void MethodsThatWorkersOrTheIndexAskAreNeverPatchedAgain()
    {
        ItemStack[] all = MakeWorld();
        MethodBase[] asked =
        [
            AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetHeldItemInfo)),
            AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetTransitionableProperties)),
            AccessTools.Method(typeof(Block), nameof(Block.GetDropsForHandbook)),
            AccessTools.DeclaredMethod(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "GetHeldItemInfo"),
            AccessTools.DeclaredMethod(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "getjuiceableProps"),
            AccessTools.DeclaredMethod(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "getDistillationProps"),
            AccessTools.Method(typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.GetMatchingStack)),
            AccessTools.DeclaredMethod(typeof(GuiHandbookItemStackPage), nameof(GuiHandbookItemStackPage.GetPageText), Type.EmptyTypes),
        ];
        foreach (MethodBase method in asked)
        {
            foreign.Patch(method, postfix: new HarmonyMethod(typeof(PagePartTimingsTests), nameof(Nothing)));
        }
        foreign.Patch(AccessTools.Method(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "addProcessesIntoInfo"),
            postfix: new HarmonyMethod(typeof(PagePartTimingsTests), nameof(SlowPostfix)));
        // The same object as long as nobody patches the method.
        HarmonyLib.Patches[] before = asked.Select(m => Game.PagePatchInfo.Of(m)!).ToArray();
        Assert.True(Game.PagePatchInfo.Remembers);

        Parts.Start(harmony, logger);
        Parts.Cover();
        using (Game.PageSectionProbe.Install(logger))
        {
            Parts.Cover();
        }
        Assert.All(asked.Zip(before), pair => Assert.Same(pair.Second, Game.PagePatchInfo.Of(pair.First)));
        Assert.Null(Harmony.GetPatchInfo(AccessTools.Method(typeof(PagePartTimingsTests), nameof(Nothing))));

        // The log line names the mod; its patches on the page builder are still counted for it.
        Assert.Equal(new[] { Slow }, Parts.NotTimed);
        Assert.Equal(1, Time(all[1], all)["addProcessesIntoInfo|" + Slow].Calls);
        foreign.UnpatchAll(Slow);
        Parts.Cover();
        Assert.Empty(Parts.NotTimed);
        Assert.Empty(log);
    }

    [Fact]
    public void APatchThatThrowsLeavesTheNextPageRight()
    {
        ItemStack[] all = MakeWorld();
        Parts.Start(harmony, logger);
        var method = AccessTools.Method(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "addEatenByInfo");
        foreign.Patch(method, new HarmonyMethod(typeof(PagePartTimingsTests), nameof(Throwing)));
        Parts.Cover();
        Parts.Open();
        Assert.ThrowsAny<Exception>(() => Build(all[1], all));
        Assert.Contains(Parts.Close(), e => e.Owner == Slow);
        foreign.UnpatchAll(Slow);
        Parts.Cover();
        Dictionary<string, (double Ms, int Calls)> times = Time(all[1], all);
        Assert.Equal(1, times["addEatenByInfo|"].Calls);
        Assert.DoesNotContain(times.Keys, key => key.EndsWith(Slow, StringComparison.Ordinal));
    }

    [Fact]
    public void FindingThePageOfAClickedStackIsMeasured()
    {
        ItemStack[] all = MakeWorld();
        Parts.Start(harmony, logger);
        Assert.Null(Parts.TakeLink());
        foreign.Patch(AccessTools.Method(typeof(GuiHandbookItemStackPage), nameof(GuiHandbookItemStackPage.PageCodeForStack)),
            postfix: new HarmonyMethod(typeof(PagePartTimingsTests), nameof(SlowPostfix)));
        Assert.Equal("item-game:thing-1", GuiHandbookItemStackPage.PageCodeForStack(all[1]).Replace("item-thing", "item-game:thing"));
        Assert.InRange(Parts.TakeLink()!.Value, 25, 2000);
        Assert.Null(Parts.TakeLink());
    }

    [Fact]
    public void WithoutAStartNothingIsPatched()
    {
        ItemStack[] all = MakeWorld();
        foreign.Patch(AccessTools.Method(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "addCreatedByInfo"), postfix: new HarmonyMethod(typeof(PagePartTimingsTests), nameof(SlowPostfix)));
        Parts.Cover();
        Parts.Open();
        Build(all[1], all);
        Assert.Empty(Parts.Close());
        Assert.Null(Harmony.GetPatchInfo(AccessTools.Method(typeof(PagePartTimingsTests), nameof(SlowPostfix))));
    }
}
