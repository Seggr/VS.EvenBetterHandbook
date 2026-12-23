extern alias mod;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;
using Xunit;
using Xunit.Abstractions;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using Patches = mod::EvenBetterHandbook.PageIndex.PageBuilderPatches;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>What "Ingredient for" costs for a tool that thousands of grid recipes take. Runs like <see cref="PageIndexBenchmark"/>.</summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class HeavyItemBenchmark(ITestOutputHelper output) : HandbookTestWorld
{
    private static readonly MethodInfo IngredientFor = AccessTools.Method(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "addIngredientForInfo");

    [BenchmarkTheory]
    [InlineData(5000, 5000, false)]
    [InlineData(5000, 5000, true)]
    [InlineData(5000, 1000, false)]
    public void Hammer(int count, int distinct, bool grouped)
    {
        Add("game:hammer", new Item { Tool = EnumTool.Hammer });
        for (int i = 0; i < count; i++)
        {
            Add("game:in-" + i, new Item());
        }
        for (int i = 0; i < distinct; i++)
        {
            Add("game:out-" + i / 10 + "-" + i % 10, new Item(), grouped ? "{\"handbook\":{\"groupBy\":[\"out-" + i / 10 + "-*\"]}}" : null);
        }
        var byCode = collectibles.ToDictionary(c => c.Code.ToString());
        for (int i = 0; i < count; i++)
        {
            int o = i % distinct;
            Recipe("game:out-" + o / 10 + "-" + o % 10, Exact("game:hammer"), Exact("game:in-" + i));
        }
        ItemStack[] all = stacks.ToArray();
        ItemStack hammer = Of("game:hammer");
        void Report(string how, int times)
        {
            for (int i = 0; i < times; i++)
            {
                output.WriteLine($"B: {count} recipes, {distinct} outputs, grouped {grouped}: {how} {i} {Time(hammer, all):0} ms: {string.Join(", ", Marks.Select(m => $"{m.What} {m.Ms:0}"))}");
            }
        }
        Report("1 vanilla", 3);
        using Game.PageIndexService service = Load(all);
        Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => service.Feed);
        Assert.True(Patches.UsesInstalled);
        Report("2 index", 5);
    }

    /// <summary>"Stored in" of a cabinet: everything that fits, in many groups.</summary>
    [BenchmarkTheory]
    [InlineData(670, 1)]
    [InlineData(670, 8)]
    public void Cabinet(int groups, int each)
    {
        Add("game:shelf", new BlockShelf());
        for (int i = 0; i < 20_000; i++)
        {
            Add("game:other-" + i, new Item());
        }
        for (int i = 0; i < groups * each; i++)
        {
            Add("game:jar-" + i / each + "-" + i % each, new Item(), "{\"shelvable\":true" + (each > 1 ? ",\"handbook\":{\"groupBy\":[\"jar-" + i / each + "-*\"]}}" : "}"));
        }
        ItemStack[] all = stacks.ToArray();
        void Report(string how, int times)
        {
            for (int i = 0; i < times; i++)
            {
                long started = Stopwatch.GetTimestamp();
                int count = Build(Of("game:shelf"), all).Count;
                output.WriteLine($"B: cabinet, {groups} groups of {each}: {how} {i} {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms, {count} components");
            }
        }
        Report("1 vanilla", 3);
        using Game.PageIndexService service = Load(all);
        Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => service.Feed);
        Report("2 index", 4);
    }

    private static readonly List<(string What, double Ms)> Marks = new();
    private static long mark;

    /// <summary>The builder tells the game's profiler where it is.</summary>
    private static void Mark(string code)
    {
        long now = Stopwatch.GetTimestamp();
        Marks.Add((code[(code.LastIndexOf('-') + 1)..], Stopwatch.GetElapsedTime(mark, now).TotalMilliseconds));
        mark = Stopwatch.GetTimestamp();
    }

    private double Time(ItemStack stack, ItemStack[] all)
    {
        var builder = new CollectibleBehaviorHandbookTextAndExtraInfo(stack.Collectible);
        builder.OnLoaded(capi);
        var components = new List<RichTextComponentBase>();
        var none = new List<ItemStack>();
        var profile = new Harmony("bench");
        profile.Patch(AccessTools.Method(typeof(FrameProfilerUtil), "Mark", [typeof(string)]), new HarmonyMethod(AccessTools.Method(typeof(HeavyItemBenchmark), nameof(Mark))));
        Marks.Clear();
        mark = Stopwatch.GetTimestamp();
        long started = Stopwatch.GetTimestamp();
        IngredientFor.Invoke(builder, [capi, all, (ActionConsumable<string>)(_ => true), stack, components, 7f, none, none, none, false]);
        double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        profile.UnpatchAll("bench");
        Assert.NotEmpty(components);
        return ms;
    }
}
