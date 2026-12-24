extern alias mod;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Xunit;
using Xunit.Abstractions;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using Patches = mod::EvenBetterHandbook.PageIndex.PageBuilderPatches;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>What asking for other mods' patches adds to every page, with as many patches as a large mod list has. Runs like
/// <see cref="PageIndexBenchmark"/>.</summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageChecksBenchmark(ITestOutputHelper output) : HandbookTestWorld
{
    private static void SomePostfix()
    {
    }

    [BenchmarkTheory]
    [InlineData(4)]
    public void Checks(int patches)
    {
        Add("game:thing", new Item());
        Add("game:other", new Item());
        ItemStack[] all = stacks.ToArray();
        var foreign = new Harmony("ebh-tests-checks");
        var watched = (IEnumerable<MethodInfo>)AccessTools.Field(typeof(Game.PageCodeReview), "Watched").GetValue(null)!;
        try
        {
            foreach (MethodInfo method in watched.Distinct())
            {
                for (int i = 0; i < patches; i++)
                {
                    foreign.Patch(method, postfix: new HarmonyMethod(AccessTools.Method(typeof(PageChecksBenchmark), nameof(SomePostfix))));
                }
            }
            using Game.PageIndexService service = Load(all);
            Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => service.Feed);
            for (int i = 0; i < 8; i++)
            {
                output.WriteLine($"B: patches of the watched methods {Time(() => Game.PageCodeReview.PatchState()):0.00} ms, the page's stacks {Time(() => service.StacksFor(all, all[0])):0.00} ms, a whole page {Time(() => Build(all[0], all)):0.00} ms");
            }
        }
        finally
        {
            foreign.UnpatchAll("ebh-tests-checks");
        }
    }

    private static double Time(Action work)
    {
        long started = Stopwatch.GetTimestamp();
        work();
        return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }
}
