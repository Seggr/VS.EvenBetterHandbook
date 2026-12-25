extern alias mod;

using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Vintagestory.API.Common;
using Xunit;
using Xunit.Abstractions;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>What the worker does before the page index can ask or answer anything, cold and warm. Runs like <see cref="PageIndexBenchmark"/>.</summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageRestoreBenchmark(ITestOutputHelper output) : HandbookTestWorld
{
    [BenchmarkTheory]
    [InlineData(17_000, 27_000, 433)]
    public void Restore(int items, int grid, int wildcards)
    {
        string json = "{\"handbook\":{\"groupBy\":[\"thing-*\"]},\"inFirepitProps\":{\"transform\":{\"scale\":0.9}},\"onDisplayTransform\":{\"translation\":{\"x\":0,\"y\":0.1,\"z\":0},"
            + "\"rotation\":{\"x\":0,\"y\":0,\"z\":0},\"origin\":{\"x\":0.5,\"y\":0,\"z\":0.5},\"scale\":0.6},\"shelvable\":true,\"displaycaseable\":true}";
        for (int i = 0; i < items; i++)
        {
            Add("mod" + i % 40 + ":group" + i % wildcards + "/thing-" + i, new Item(), json);
        }
        for (int i = 0; i < grid; i++)
        {
            CraftingRecipeIngredient wildcard = Any("mod" + i % 40 + ":group" + i % wildcards + "/thing-*");
            CollectibleObject made = collectibles[i % items];
            recipes.Add(new GridRecipe
            {
                Output = new CraftingRecipeIngredient { Type = EnumItemClass.Item, Code = made.Code, ResolvedItemStack = new ItemStack(made) },
                ResolvedIngredients = [wildcard, new CraftingRecipeIngredient { Type = EnumItemClass.Item, Code = made.Code, ResolvedItemStack = new ItemStack(made) }],
            });
        }
        ItemStack[] all = stacks.ToArray();
        for (int run = 0; run < 4; run++)
        {
            var store = new Game.PageIndexStore(root, 1, DateTime.UtcNow, (_, _) => { });
            var build = new Game.PageIndexBuild(capi, logger, new ModCore.HandbookOnceLog(), store, all, false, CancellationToken.None);
            var worker = new Thread(build.Restore);
            worker.Start();
            worker.Join();
            long asked = Stopwatch.GetTimestamp();
            while (build.HasQuestions && !build.Ask(long.MaxValue))
            {
            }
            double askMs = Stopwatch.GetElapsedTime(asked).TotalMilliseconds;
            build.Finish();
            build.Save();
            output.WriteLine($"B: load {run}: restoring {build.RestoreMs} ms ({build.RestoreParts}), asking {askMs:0} ms, maps {build.MapsMs}, read {build.Counts.Recomputed}, tests {build.Counts.Tests}");
        }
        Assert.Empty(log);
        Assert.Equal(items, all.Distinct().Count());
    }
}
