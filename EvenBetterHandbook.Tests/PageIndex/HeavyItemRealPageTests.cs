extern alias mod;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using Patches = mod::EvenBetterHandbook.PageIndex.PageBuilderPatches;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// The game's own item pages of a tool that hundreds of recipes take and of a shelf that takes hundreds of items show the same with the
/// quicker lists and with remembered outputs as without them, stack by stack with sizes and attributes.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class HeavyItemRealPageTests : HandbookTestWorld
{
    private const string Foreign = "ebh-tests-foreign";

    /// <summary>What an output with code of its own makes of itself.</summary>
    private static int now;

    private readonly Harmony foreign = new(Foreign);

    /// <summary>Its recipes make something else every time.</summary>
    private sealed class ItemLive : Item
    {
        public override void OnCreatedByCrafting(ItemSlot[] allInputslots, ItemSlot outputSlot, IRecipeBase byRecipe) => outputSlot.Itemstack!.Attributes.SetInt("now", now);
    }

    /// <summary>Equals every other item with an odd code.</summary>
    private sealed class ItemOdd : Item
    {
        public override bool Equals(ItemStack thisStack, ItemStack otherStack, params string[] ignoreAttributeSubTrees)
            => otherStack.Collectible.Code.Path.StartsWith("odd", StringComparison.Ordinal);
    }

    public HeavyItemRealPageTests() => now = 1;

    public override void Dispose()
    {
        foreign.UnpatchAll(Foreign);
        base.Dispose();
    }

    /// <param name="live">With recipes that have to be asked every time.</param>
    private ItemStack[] MakeWorld(bool live = true)
    {
        AddPots();
        Add("game:hammer", new Item { Tool = EnumTool.Hammer });
        Add("game:head", new Item());
        Add("game:live", new ItemLive());
        Add("game:shelf", new BlockShelf());
        for (int i = 0; i < 4; i++)
        {
            Add("game:odd-" + i, new ItemOdd());
        }
        for (int i = 0; i < 300; i++)
        {
            Add("game:in-" + i, new Item());
        }
        for (int i = 0; i < 90; i++)
        {
            // Single ones, groups of ten, some with a second pattern, some no slideshow shows on its own.
            Add("game:out-" + i / 10 + "-" + i % 10, new Item(), (i / 10) switch
            {
                < 4 => null,
                < 7 => "{\"handbook\":{\"groupBy\":[\"out-" + i / 10 + "-*\"]}}",
                7 => "{\"handbook\":{\"groupBy\":[\"out-7-*\",\"out-0-1\",\"*:out-8-3\"]}}",
                _ => "{\"handbook\":{\"isDuplicate\":true}}",
            });
        }
        for (int i = 0; i < 120; i++)
        {
            Add("game:jar-" + i / 20 + "-" + i % 20, new Item(), "{\"shelvable\":true" + (i < 60 ? ",\"handbook\":{\"groupBy\":[\"jar-" + i / 20 + "-*\"]}" : "") + "}");
        }
        for (int i = 0; i < 300; i++)
        {
            CraftingRecipeIngredient hammer = Exact("game:hammer");
            CraftingRecipeIngredient other = Exact("game:in-" + i);
            if (i % 50 == 7)
            {
                hammer.ReturnedStack = Out(i % 100 == 7 ? "game:head" : "game:out-1-1");
            }
            string output = live && i % 40 == 5 ? "game:live" : live && i % 60 == 11 ? "game:odd-" + i / 60 % 4 : "game:out-" + i * 7 % 90 / 10 + "-" + i * 7 % 90 % 10;
            GridRecipe recipe = Recipe(output, i % 3 == 0 ? [other, hammer] : [hammer, other]);
            if (i % 25 == 3)
            {
                recipe.Output!.ResolvedItemStack!.StackSize = 3;
            }
            if (i % 25 == 4)
            {
                recipe.Output!.ResolvedItemStack!.Attributes.SetString("kind", "k" + i % 2);
            }
            if (live && i % 70 == 9)
            {
                other.Id = "x";
                other.ResolvedItemStack!.Attributes.SetInt("copied", i);
                recipe.CopyAttributesFrom = "x";
            }
        }
        Add("game:dough", new Item());
        CookingRecipe Pie(string code, params CookingRecipeStack[] fillings)
            => Meal(code, ("dough", 2, 2, [Valid("game:dough")]), ("filling", 4, 4, fillings), ("crust", 0, 1, [Valid("game:dough")]));
        cache["handbookpierecipes"] = new[]
        {
            Pie("metalpie", Valid("game:in-1"), Valid("game:in-2")), Pie("hammerpie", Valid("game:in-2"), Valid("game:hammer")), Pie("otherpie", Valid("game:in-2")),
        };
        ItemStack[] all = stacks.ToArray();
        cache["handbookallstacks"] = all;
        return all;
    }

    private void Install(Game.PageIndexService service)
    {
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
        Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => service.Feed);
        Assert.True(Patches.UsesInstalled);
        Assert.True(Patches.OutputsFed);
        Assert.True(Patches.PiesFed);
    }

    private static Game.PageOutputs? Outputs(Game.PageIndexService service) => service.Feed.Uses!()!.Outputs;

    /// <summary>The index with what the last one saved.</summary>
    private Game.PageIndexService LoadSaved(ItemStack[] all)
    {
        Game.PageIndexService service = Load(all);
        Install(service);
        Game.PageOutputs outputs = Outputs(service)!;
        for (var watch = Stopwatch.StartNew(); outputs.Saved is null && watch.ElapsedMilliseconds < 30_000;)
        {
            Thread.Sleep(1);
        }
        Assert.NotNull(outputs.Saved);
        return service;
    }

    private List<string> Plain(string code, ItemStack[] all)
    {
        List<string> page = new();
        Patches.WithFullLists(() => page = Build(Of(code), all));
        return page;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryPageShowsTheSameFirstAndLater(bool live)
    {
        ItemStack[] all = MakeWorld(live);
        string[] pages = ["game:hammer", "game:shelf", "game:in-1", "game:in-2", "game:head", "game:odd-0", "game:in-9"];
        List<List<string>> plain = pages.Select(p => Build(Of(p), all)).ToList();

        // What is compared is really there.
        string hammer = string.Join("\n", plain[0]);
        Assert.All(new[] { "stacks out-0-0", "out-4-0,out-4-", "*3", "\"kind\"", "head", "meal hammerpie" }, t => Assert.Contains(t, hammer));
        Assert.All(new[] { "stacks odd-", "\"now\": 1", "\"copied\"" }, t => Assert.Equal(live, hammer.Contains(t)));
        Assert.DoesNotContain("metalpie", hammer);
        Assert.Contains("jar-0-0,jar-0-1", string.Join("\n", plain[1]));
        Assert.Contains("meal metalpie", string.Join("\n", plain[3]));
        Assert.Contains("meal otherpie", string.Join("\n", plain[3]));

        using Game.PageIndexService service = LoadSaved(all);
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < pages.Length; i++)
            {
                Assert.Equal(plain[i], Build(Of(pages[i]), all));
            }
            // Only the hammer is in enough recipes.
            Assert.Equal(round, Outputs(service)!.Reused);
        }

        // What recipes make of themselves is asked every time.
        now = 2;
        Assert.Equal(live, string.Join("\n", Build(Of("game:hammer"), all)).Contains("\"now\": 2"));
        Assert.Equal(Plain("game:hammer", all), Build(Of("game:hammer"), all));
        Assert.Empty(log);
    }

    [Fact]
    public void APageGetsStacksOfItsOwn()
    {
        ItemStack[] all = MakeWorld();
        using Game.PageIndexService service = LoadSaved(all);
        List<string> first = Build(Of("game:hammer"), all);
        foreach (int reused in new[] { 1, 2 })
        {
            var builder = new CollectibleBehaviorHandbookTextAndExtraInfo(Of("game:hammer").Collectible);
            builder.OnLoaded(capi);
            SlideshowItemstackTextComponent[] shown = builder.GetHandbookInfo(new DummySlot(Of("game:hammer")), capi, all, _ => true).OfType<SlideshowItemstackTextComponent>().ToArray();
            Assert.Equal(reused, Outputs(service)!.Reused);
            ItemStack plain = shown.SelectMany(s => s.Itemstacks).First(s => s!.Collectible.Code.Path == "out-0-0")!;
            Assert.DoesNotContain(recipes, r => ReferenceEquals(r.Output!.ResolvedItemStack, plain));
            // Whatever a mod does to it stays on this page.
            plain.StackSize = 40;
            plain.Attributes.SetInt("mine", 1);
        }
        Assert.Equal(first, Build(Of("game:hammer"), all));
    }

    [Fact]
    public async Task TheNextSessionUsesWhatWasSaved()
    {
        ItemStack[] all = MakeWorld();
        List<string> plain = Build(Of("game:hammer"), all);
        using (Game.PageIndexService service = LoadSaved(all))
        {
            Assert.Equal(plain, Build(Of("game:hammer"), all));
        }
        using (Game.PageIndexService service = LoadSaved(all))
        {
            Assert.Equal(plain, Build(Of("game:hammer"), all));
            Assert.Equal(1, Outputs(service)!.Reused);
        }

        // One recipe makes something else now.
        recipes[20].Output = Exact("game:out-3-3");
        plain = PlainWithoutPatches(all);
        using (Game.PageIndexService service = LoadSaved(all))
        {
            Assert.Equal(plain, Build(Of("game:hammer"), all));
            Assert.Equal(0, Outputs(service)!.Reused);
        }

        // A damaged file.
        await Written();
        string file = Assert.Single(Directory.GetFiles(root, "*.ebhuses", SearchOption.AllDirectories));
        byte[] bytes = File.ReadAllBytes(file);
        bytes[bytes.Length / 2] ^= 0x55;
        File.WriteAllBytes(file, bytes);
        Game.PageIndexService damaged = Load(all, mayWarn: true);
        using (damaged)
        {
            Install(damaged);
            Assert.True(SpinWait.SpinUntil(() => Outputs(damaged)!.Saved is not null, 30_000));
            Assert.Equal(plain, Build(Of("game:hammer"), all));
            Assert.Equal(0, Outputs(damaged)!.Reused);
        }
        log.Clear();
        using (Game.PageIndexService service = LoadSaved(all))
        {
            Assert.Equal(plain, Build(Of("game:hammer"), all));
            Assert.Equal(1, Outputs(service)!.Reused);
        }
    }

    private static Task Written() => (Task)AccessTools.Field(typeof(Game.PageIndexService), "tail").GetValue(null)!;

    /// <summary>Without leaving this thread, which is the game's main thread here.</summary>
    private static void WaitWritten() => Assert.True(SpinWait.SpinUntil(() => Written().IsCompleted, 30_000));

    [Fact]
    public void WhatIsUsedStaysSavedWithoutAWriteForEveryPage()
    {
        MakeWorld(live: false);
        string[] tools = ["game:hammer", "game:chisel", "game:saw", "game:unused"];
        foreach (string tool in tools.Skip(1))
        {
            Add(tool, new Item());
            for (int i = 0; i < 120; i++)
            {
                Recipe("game:out-" + i % 90 / 10 + "-" + i % 10, Exact(tool), Exact("game:in-" + i));
            }
        }
        ItemStack[] all = stacks.ToArray();
        cache["handbookallstacks"] = all;
        using (LoadSaved(all))
        {
            Array.ForEach(tools, t => Build(Of(t), all));
        }
        WaitWritten();

        // Nobody was there for a while.
        int today = Game.PageFactsCache.Day(DateTime.UtcNow);
        Game.PageIndexStore Store() => new(root, Game.PageFactHasher.FolderKey(), DateTime.UtcNow, (path, what) => Assert.Fail(path + ": " + what));
        // (Of the entries; reading them does not change the file.)
        Dictionary<string, int> Days() => Store().LoadOutputs().TakeChanges().ToDictionary(e => e.Key[7..], e => e.LastSeenDay - today);
        Assert.Equal(tools.Select(t => (t[5..], 0)).Order(), Days().Select(d => (d.Key, d.Value)).Order());
        Assert.True(Store().SaveOutputs(Store().LoadOutputs().TakeChanges().Select(e => e with { LastSeenDay = today - 29 }).ToArray()));

        string file = Assert.Single(Directory.GetFiles(root, "*.ebhuses", SearchOption.AllDirectories));
        using (Game.PageIndexService service = LoadSaved(all))
        {
            Build(Of("game:hammer"), all);
            WaitWritten();
            Assert.Equal((0, -29, -29), (Days()["hammer"], Days()["chisel"], Days()["saw"]));
            byte[] first = File.ReadAllBytes(file);
            File.SetLastWriteTimeUtc(file, DateTime.UnixEpoch);
            for (int round = 0; round < 3; round++)
            {
                Array.ForEach(tools[..3], t => Build(Of(t), all));
            }
            WaitWritten();
            Assert.Equal(DateTime.UnixEpoch, File.GetLastWriteTimeUtc(file));
            Assert.Equal(first, File.ReadAllBytes(file));
            Assert.Equal(10, Outputs(service)!.Reused);
        }
        WaitWritten();
        Assert.Equal(new[] { ("chisel", 0), ("hammer", 0), ("saw", 0), ("unused", -29) }, Days().Select(d => (d.Key, d.Value)).Order());

        // Days later there is nothing to write.
        File.SetLastWriteTimeUtc(file, DateTime.UnixEpoch);
        using (LoadSaved(all))
        {
            Array.ForEach(tools[..3], t => Build(Of(t), all));
        }
        WaitWritten();
        Assert.Equal(DateTime.UnixEpoch, File.GetLastWriteTimeUtc(file));
    }

    private List<string> PlainWithoutPatches(ItemStack[] all)
    {
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
        return Build(Of("game:hammer"), all);
    }

    private static void Rename(ItemSlot outputSlot) => outputSlot.Itemstack!.Attributes.SetInt("patched", 1);

    [Fact]
    public void AnotherModsPatchOnCraftingEndsIt()
    {
        ItemStack[] all = MakeWorld();
        using (Game.PageIndexService service = LoadSaved(all))
        {
            Build(Of("game:hammer"), all);
        }
        MethodInfo crafting = AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.OnCreatedByCrafting));
        foreign.Patch(crafting, postfix: new HarmonyMethod(AccessTools.Method(typeof(HeavyItemRealPageTests), nameof(Rename))));
        List<string> plain = PlainWithoutPatches(all);
        Assert.Contains("\"patched\"", string.Join("\n", plain));
        using (Game.PageIndexService service = Load(all))
        {
            Install(service);
            Assert.Null(Outputs(service));
            Assert.Equal(plain, Build(Of("game:hammer"), all));
        }

        // One that was reviewed: what was made without it does not count.
        foreign.UnpatchAll(Foreign);
        foreign.Patch(crafting, postfix: new HarmonyMethod(AccessTools.Method(typeof(CombatOverhaul.Integration.CraftedArmorQuenchStatePatch), "Postfix")));
        using (Game.PageIndexService service = LoadSaved(all))
        {
            Build(Of("game:hammer"), all);
            Assert.Equal(0, Outputs(service)!.Reused);
            Build(Of("game:hammer"), all);
            Assert.Equal(1, Outputs(service)!.Reused);
        }
    }

    // Another mod's code in "Ingredient for": hides recipes the player does not know yet, and looks at the pie recipes.
    private static readonly HashSet<GridRecipe> Hidden = new(ReferenceEqualityComparer.Instance);
    private static readonly List<int> Pies = new();

    private static GridRecipe? Learned(GridRecipe? recipe) => recipe is not null && Hidden.Contains(recipe) ? null : recipe;

    private static CookingRecipe[] SeePies(CookingRecipe[] pies)
    {
        Pies.Add(pies.Length);
        return pies;
    }

    private static IEnumerable<CodeInstruction> Learning(IEnumerable<CodeInstruction> code)
    {
        foreach (CodeInstruction step in code)
        {
            yield return step;
            if (step.opcode == OpCodes.Isinst && step.operand is Type type && type == typeof(GridRecipe))
            {
                yield return CodeInstruction.Call(typeof(HeavyItemRealPageTests), nameof(Learned));
            }
            else if (step.operand is MethodInfo method && method.ReturnType == typeof(CookingRecipe[]))
            {
                yield return CodeInstruction.Call(typeof(HeavyItemRealPageTests), nameof(SeePies));
            }
        }
    }

    private static void SeeFuels(List<ItemStack> fuels) => _ = fuels;

    private static readonly MethodInfo IngredientFor = AccessTools.Method(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "addIngredientForInfo");

    [Fact]
    public void AnotherModsCodeInTheSectionDecidesAtEveryPage()
    {
        ItemStack[] all = MakeWorld(live: false);
        using Game.PageIndexService service = LoadSaved(all);
        // Remembered before the mod patches.
        Build(Of("game:hammer"), all);
        Build(Of("game:hammer"), all);
        Assert.Equal(1, Outputs(service)!.Reused);
        foreign.Patch(IngredientFor, transpiler: new HarmonyMethod(AccessTools.Method(typeof(HeavyItemRealPageTests), nameof(Learning))));
        try
        {
            var pages = new HashSet<string>();
            foreach (System.Range hidden in new[] { 0..20, 0..150, 0..0 })
            {
                Hidden.Clear();
                Hidden.UnionWith(recipes.Take(hidden));
                List<string> plain = Plain("game:hammer", all);
                Pies.Clear();
                Assert.Equal(plain, Build(Of("game:hammer"), all));
                Assert.Equal(new[] { 3 }, Pies);
                Assert.Equal(Game.PageFullListReason.UnreviewedPagePatch, Patches.Last!.StackReason);
                pages.Add(string.Join("\n", plain));
            }
            Assert.Equal(3, pages.Count);
            Assert.Equal(1, Outputs(service)!.Reused);
        }
        finally
        {
            Hidden.Clear();
        }
        Assert.Empty(log);
    }

    [Theory]
    [InlineData("addIngredientForInfo", true, 0)]
    [InlineData("addIngredientForInfo", false, 0)]
    // Elsewhere it costs the whole page its short list, but what recipes make stays the same.
    [InlineData("addAlloyForInfo", true, 1)]
    public void OnlyCodeAroundTheSectionEndsRemembering(string section, bool prefix, int reused)
    {
        ItemStack[] all = MakeWorld();
        using Game.PageIndexService service = LoadSaved(all);
        var sees = new HarmonyMethod(AccessTools.Method(typeof(HeavyItemRealPageTests), nameof(SeeFuels)));
        foreign.Patch(AccessTools.Method(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), section), prefix ? sees : null, prefix ? null : sees);
        Assert.Equal(Plain("game:hammer", all), Build(Of("game:hammer"), all));
        Assert.Equal(Plain("game:hammer", all), Build(Of("game:hammer"), all));
        Assert.Equal(Game.PageFullListReason.UnreviewedPagePatch, Patches.Last!.StackReason);
        Assert.Equal(reused, Outputs(service)!.Reused);
        Assert.Empty(log);
    }

    [Fact]
    public void ARecipeThatMakesMoreThanBeforeIsForgotten()
    {
        ItemStack[] all = MakeWorld();
        using Game.PageIndexService service = LoadSaved(all);
        Build(Of("game:hammer"), all);
        // The recipe of a live output, changed in place: it is asked, and gives two stacks now.
        GridRecipe live = recipes[5];
        Assert.Equal("live", live.Output!.ResolvedItemStack!.Collectible.Code.Path);
        live.ResolvedIngredients!.First(i => i!.Code!.Path == "hammer")!.ReturnedStack = Out("game:in-250");
        List<string> plain = Plain("game:hammer", all);
        Assert.Contains("in-250", string.Join("\n", plain));
        Assert.Contains("in-250", string.Join("\n", Build(Of("game:hammer"), all)));
        Assert.Equal(0, Outputs(service)!.Reused);
        // Made anew now.
        Assert.Equal(plain, Build(Of("game:hammer"), all));
        Assert.Equal(plain, Build(Of("game:hammer"), all));
        Assert.Equal(1, Outputs(service)!.Reused);
    }

    [Fact]
    public void PieRecipesThatMayTakeAStackIncludeAllThatDo()
    {
        ItemStack[] all = MakeWorld();
        var pies = ((CookingRecipe[])cache["handbookpierecipes"]).ToList();
        pies.Add(Meal("wild", ("filling", 1, 2, [Valid("game:in-1*"), Valid("game:out-2-*", "game:head")]), ("extra", 0, 1, [Valid("game:shelf")])));
        pies.Add(Meal("others", ("filling", 1, 2, [Valid("game:jar-*")])));
        pies.Add(new CookingRecipe { Code = "none" });
        CookingRecipe[] recipes = pies.ToArray();
        foreach (ItemStack stack in all.Where(s => s.Collectible is not ItemOdd))
        {
            CookingRecipe[] may = Game.PageCookingItems.MayTake(recipes, stack);
            string[] takes = recipes.Where(r => r.Ingredients is null || r.Ingredients.Any(i => i.GetMatchingStack(stack) is not null)).Select(r => r.Code!).ToArray();
            Assert.Equal(takes, may.Select(r => r.Code));
        }
    }
}
