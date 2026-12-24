extern alias mod;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// The whole page index over a small game world of real items and recipes: load, ask, save, and what the next load does with the files. The
/// user's requirement is here: with nothing changed the second load asks no item anything.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageIndexServiceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ebh-pageindex-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> warnings = new();
    private readonly ILogger logger;

    public PageIndexServiceTests()
    {
        logger = GameStub.Make<ILogger>(("Warning", a =>
        {
            lock (warnings)
            {
                warnings.Add(string.Format((string)a[0]!, a.Length > 1 && a[1] is object[] args ? args : Array.Empty<object>()));
            }
            return null;
        }));
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A fuel whose stacks burn cooler than the item itself says.</summary>
    private sealed class DampItem : Item
    {
        public override CombustibleProperties GetCombustibleProperties(IWorldAccessor world, ItemStack itemstack, Vintagestory.API.MathTools.BlockPos? pos)
            => new() { BurnTemperature = 100 };
    }

    /// <summary>One start of the game: new objects, other numbers, everything else as the mods' assets say.</summary>
    private sealed class World
    {
        public readonly List<CollectibleObject> Collectibles = new();
        public readonly List<GridRecipe> Recipes = new();
        public readonly ICoreClientAPI Api;
        public ItemStack[] Stacks = Array.Empty<ItemStack>();

        /// <summary>How often the main thread asked for the world: a few times for every item whose facts are read.</summary>
        public int Questions;

        public readonly RecipeRegistrySystem Registry = new();

        public World(int firstId)
        {
            nextId = firstId;
            IClientWorldAccessor world = GameStub.Make<IClientWorldAccessor>(("get_Collectibles", _ => Collectibles), ("get_GridRecipes", _ => Recipes));
            ITagRegistry<TagSet> tags = PageGameTests.Tags();
            IModLoader mods = GameStub.Make<IModLoader>(("get_Mods", _ => Array.Empty<Mod>()), ("GetModSystem", _ => Registry));
            IClassRegistryAPI classes = GameStub.Make<IClassRegistryAPI>(
                ("GetCollectibleBehaviorClass", _ => typeof(CollectibleBehaviorSqueezable)), ("GetBlockBehaviorClass", _ => typeof(BlockBehaviorDisplay)));
            int mainThread = Environment.CurrentManagedThreadId;
            Api = GameStub.Make<ICoreClientAPI>(("get_World", _ =>
            {
                Questions += Environment.CurrentManagedThreadId == mainThread ? 1 : 0;
                return world;
            }), ("get_CollectibleTagRegistry", _ => tags), ("get_ModLoader", _ => mods),
                ("get_ClassRegistry", _ => classes));
        }

        private int nextId;

        public Item Add(string code, string? attributes = null, Action<Item>? with = null) => Take(new Item(), code, attributes, with);

        public Item Take(Item item, string code, string? attributes = null, Action<Item>? with = null)
        {
            item.ItemId = nextId++;
            item.Code = new AssetLocation(code);
            item.Attributes = attributes is null ? null : new JsonObject(JToken.Parse(attributes));
            item.CollectibleBehaviors = Array.Empty<CollectibleBehavior>();
            AccessTools.Field(typeof(CollectibleObject), "api").SetValue(item, Api);
            with?.Invoke(item);
            Collectibles.Add(item);
            Stacks = Stacks.Append(new ItemStack(item)).ToArray();
            return item;
        }

        public void AddRecipe(Item output, params (string Code, EnumRecipeMatchType Matching)[] ingredients)
            => Recipes.Add(new GridRecipe
            {
                Output = new CraftingRecipeIngredient { Type = EnumItemClass.Item, Code = output.Code, ResolvedItemStack = new ItemStack(output) },
                ResolvedIngredients = ingredients.Select(i => new CraftingRecipeIngredient { Type = EnumItemClass.Item, Code = new AssetLocation(i.Code), MatchingType = i.Matching }).ToArray(),
            });

        public ItemStack Stack(string code) => Stacks.First(s => s.Collectible.Code.ToString() == code);
    }

    private static World MakeWorld(int firstId = 1, Action<World>? more = null)
    {
        var world = new World(firstId);
        world.Add("game:pot", "{\"cookingContainerSlots\":4}");
        world.Add("game:stone-granite");
        world.Add("game:stone-basalt");
        world.Add("game:stick");
        world.Add("game:grain", with: i => i.GrindingProps = new GrindingProperties { GroundStack = new JsonItemStack { Type = EnumItemClass.Item, Code = new AssetLocation("game:flour") } });
        world.Add("game:flour");
        Item knife = world.Add("game:knife");
        world.Add("othermod:thing");
        world.AddRecipe(knife, ("game:stone-*", EnumRecipeMatchType.Wildcard), ("game:stick", EnumRecipeMatchType.Exact));
        world.AddRecipe((Item)world.Stack("game:stick").Collectible, ("game:knife", EnumRecipeMatchType.Exact));
        more?.Invoke(world);
        return world;
    }

    private Game.PageIndexService Load(World world, bool wait = true)
    {
        var service = new Game.PageIndexService(world.Api, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root);
        service.Begin(world.Stacks, 1, 0);
        if (wait)
        {
            var watch = Stopwatch.StartNew();
            while (!service.IsReady && watch.ElapsedMilliseconds < 30_000 && warnings.Count == 0)
            {
                service.Step(Stopwatch.Frequency / 1000, quiet: true);
                Thread.Sleep(1);
            }
            Assert.Empty(warnings);
            Assert.True(service.IsReady);
        }
        return service;
    }

    private static string[] Codes((ItemStack[]? Stacks, Game.PageFullListReason Reason) answer)
    {
        Assert.Equal(Game.PageFullListReason.None, answer.Reason);
        return answer.Stacks!.Select(s => s.Collectible.Code.ToString()).ToArray();
    }

    [Fact]
    public void AnUnchangedWorldAsksNothingAgain()
    {
        World first = MakeWorld();
        using (Game.PageIndexService service = Load(first))
        {
            Assert.Equal(0, service.Counts!.Restored);
            Assert.Equal(8, service.Counts.Recomputed);
            Assert.Equal(1, service.Counts.Matched);
        }
        World second = MakeWorld(firstId: 500);
        using (Game.PageIndexService service = Load(second))
        {
            Assert.Equal(8, service.Counts!.Restored);
            Assert.Equal(0, service.Counts.Recomputed);
            Assert.Equal(0, service.Counts.Matched);
            Assert.Equal(0, service.Counts.Tests);
            Assert.Equal(new[] { "game:pot", "game:grain", "game:flour" }, Codes(service.StacksFor(second.Stacks, second.Stack("game:flour"))));
        }
    }

    [Fact]
    public void ChangingOneModAsksOnlyItsItems()
    {
        Load(MakeWorld()).Dispose();
        World changed = MakeWorld(more: w => w.Stack("othermod:thing").Collectible.Attributes = new JsonObject(JToken.Parse("{\"rackable\":true}")));
        using (Game.PageIndexService service = Load(changed))
        {
            Assert.Equal(1, service.Counts!.Recomputed);
            Assert.Equal(0, service.Counts.Tests);
        }
        // A new item: it is asked, and whether it fits the one wildcard; the first world's facts are still there.
        World added = MakeWorld(more: w => w.Add("othermod:stone-new"));
        using (Game.PageIndexService service = Load(added))
        {
            Assert.Equal(1, service.Counts!.Recomputed);
            Assert.Equal(0, service.Counts.Matched);
            Assert.Equal(1, service.Counts.Tests);
        }
        Assert.Equal(0, Counts(MakeWorld()).Recomputed);
    }

    private ModCore.HandbookPageIndexCounts Counts(World world)
    {
        using Game.PageIndexService service = Load(world);
        return service.Counts!;
    }

    [Fact]
    public void APageGetsItsStacksInTheHandbooksOrderAndItsRecipes()
    {
        World world = MakeWorld();
        using Game.PageIndexService service = Load(world);
        Assert.Equal(new[] { "game:pot", "game:stone-granite", "game:stone-basalt", "game:knife" }, Codes(service.StacksFor(world.Stacks, world.Stack("game:knife"))));
        (List<GridRecipe>? recipes, Game.PageFullListReason reason) = service.RecipesFor(world.Recipes, world.Stack("game:stick"));
        Assert.Equal(Game.PageFullListReason.None, reason);
        Assert.Same(world.Recipes[1], Assert.Single(recipes!));
        Assert.Empty(service.RecipesFor(world.Recipes, world.Stack("game:pot")).Recipes!);
    }

    [Fact]
    public void WhateverItWasNotMadeForGetsTheFullList()
    {
        World world = MakeWorld();
        using (Game.PageIndexService early = Load(world, wait: false))
        {
            Assert.Equal(Game.PageFullListReason.NotReady, early.StacksFor(world.Stacks, world.Stack("game:pot")).Reason);
            Assert.Equal(Game.PageFullListReason.NotReady, early.RecipesFor(world.Recipes, world.Stack("game:pot")).Reason);
        }
        using Game.PageIndexService service = Load(world);
        ItemStack pot = world.Stack("game:pot");
        Assert.Equal(Game.PageFullListReason.OtherList, service.StacksFor(world.Stacks.ToArray(), pot).Reason);
        Assert.Equal(Game.PageFullListReason.OtherList, service.RecipesFor(world.Recipes.ToList(), pot).Reason);
        ItemStack variant = pot.Clone();
        variant.Attributes.SetString("type", "red");
        Assert.Equal(Game.PageFullListReason.NotListed, service.StacksFor(world.Stacks, variant).Reason);
    }

    private static void WaitFor(Game.PageIndexService service)
    {
        for (var watch = Stopwatch.StartNew(); !service.IsReady && watch.ElapsedMilliseconds < 30_000; Thread.Sleep(1))
        {
            service.Step(Stopwatch.Frequency / 1000, quiet: true);
        }
        Assert.True(service.IsReady);
    }

    [Fact]
    public void RecipesAModAddsLaterAreNoticedByWhicheverIsAskedFirst()
    {
        World world = MakeWorld();
        using Game.PageIndexService service = Load(world);
        ItemStack thing = world.Stack("othermod:thing");
        Assert.DoesNotContain("game:stone-basalt", Codes(service.StacksFor(world.Stacks, thing)));
        // Without the new recipe's stones its slideshow would show every item of the game.
        world.AddRecipe((Item)thing.Collectible, ("game:stone-*", EnumRecipeMatchType.Wildcard));
        Assert.Equal(Game.PageFullListReason.NotReady, service.StacksFor(world.Stacks, thing).Reason);
        WaitFor(service);
        Assert.Contains("game:stone-basalt", Codes(service.StacksFor(world.Stacks, thing)));
        Assert.Same(world.Recipes[^1], Assert.Single(service.RecipesFor(world.Recipes, thing).Recipes!));
        // The same number of recipes, but another one.
        world.Recipes[^1] = new GridRecipe { Output = world.Recipes[0].Output, ResolvedIngredients = Array.Empty<CraftingRecipeIngredient>() };
        Assert.Equal(Game.PageFullListReason.NotReady, service.RecipesFor(world.Recipes, thing).Reason);
        WaitFor(service);
        Assert.Empty(service.RecipesFor(world.Recipes, thing).Recipes!);
    }

    [Fact]
    public void KnappingRecipesAModAddsLaterAreNoticed()
    {
        World world = MakeWorld();
        using Game.PageIndexService service = Load(world);
        ItemStack knife = world.Stack("game:knife");
        Assert.DoesNotContain("othermod:thing", Codes(service.StacksFor(world.Stacks, knife)));
        world.Registry.KnappingRecipes.Add(new KnappingRecipe
        {
            Output = new JsonItemStack { Type = EnumItemClass.Item, Code = knife.Collectible.Code, ResolvedItemstack = knife },
            // A mod made the ingredient another item than it names: both count.
            Ingredient = new CraftingRecipeIngredient { Type = EnumItemClass.Item, Code = new AssetLocation("game:grain"), ResolvedItemStack = world.Stack("othermod:thing") },
        });
        Assert.Equal(Game.PageFullListReason.NotReady, service.StacksFor(world.Stacks, knife).Reason);
        WaitFor(service);
        string[] codes = Codes(service.StacksFor(world.Stacks, knife));
        Assert.Contains("othermod:thing", codes);
        Assert.Contains("game:grain", codes);
    }

    private static void SomePostfix()
    {
    }

    [Fact]
    public void AModThatPatchesTheFactsLaterIsNoticedAndOneThatNeverStopsEndsIt()
    {
        World world = MakeWorld();
        using Game.PageIndexService service = Load(world);
        ItemStack flour = world.Stack("game:flour");
        string[] before = Codes(service.StacksFor(world.Stacks, flour));
        var harmony = new Harmony("ebh-tests-late");
        var method = AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetGrindingProperties));
        try
        {
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(PageIndexServiceTests), nameof(SomePostfix)));
            Assert.Equal(Game.PageFullListReason.NotReady, service.StacksFor(world.Stacks, flour).Reason);
            WaitFor(service);
            // Now anything may be ground to anything.
            Assert.Equal(world.Stacks.Length, Codes(service.StacksFor(world.Stacks, flour)).Length);
        }
        finally
        {
            harmony.UnpatchAll("ebh-tests-late");
        }
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(Game.PageFullListReason.NotReady, service.StacksFor(world.Stacks, flour).Reason);
            WaitFor(service);
            Assert.Equal(before, Codes(service.StacksFor(world.Stacks, flour)));
            world.Recipes.Add(new GridRecipe { Output = world.Recipes[0].Output, ResolvedIngredients = Array.Empty<CraftingRecipeIngredient>() });
        }
        Assert.Equal(Game.PageFullListReason.Unavailable, service.StacksFor(world.Stacks, flour).Reason);
        Assert.Equal(Game.PageFullListReason.Unavailable, service.RecipesFor(world.Recipes, flour).Reason);
    }

    [Fact]
    public void AModThatPatchesAnOverrideLaterIsNoticed()
    {
        World world = MakeWorld(more: w => w.Take(new DampItem(), "othermod:damp"));
        using Game.PageIndexService service = Load(world);
        ItemStack flour = world.Stack("game:flour");
        Codes(service.StacksFor(world.Stacks, flour));
        var harmony = new Harmony("ebh-tests-late");
        try
        {
            // An override of a class no item has does not matter.
            harmony.Patch(AccessTools.DeclaredMethod(typeof(UnreviewedItem), nameof(CollectibleObject.GetGrindingProperties)),
                postfix: new HarmonyMethod(typeof(PageIndexServiceTests), nameof(SomePostfix)));
            Codes(service.StacksFor(world.Stacks, flour));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(DampItem), nameof(CollectibleObject.GetCombustibleProperties)),
                postfix: new HarmonyMethod(typeof(PageIndexServiceTests), nameof(SomePostfix)));
            Assert.Equal(Game.PageFullListReason.NotReady, service.StacksFor(world.Stacks, flour).Reason);
            WaitFor(service);
            Codes(service.StacksFor(world.Stacks, flour));
        }
        finally
        {
            harmony.UnpatchAll("ebh-tests-late");
        }
        Assert.Equal(Game.PageFullListReason.NotReady, service.StacksFor(world.Stacks, flour).Reason);
    }

    [Fact]
    public void TheHottestFuelByTheItemsOwnFieldIsOnEveryPage()
    {
        // A Culinary Artillery reads the item's field and keeps what it finds for the whole session; the game asks the method.
        World world = MakeWorld(more: w =>
        {
            w.Add("game:peat", with: i => i.CombustibleProps = new CombustibleProperties { BurnTemperature = 900 });
            w.Add("game:coke", with: i => i.CombustibleProps = new CombustibleProperties { BurnTemperature = 1300 });
            w.Take(new DampItem(), "game:coal", with: i => i.CombustibleProps = new CombustibleProperties { BurnTemperature = 1500 });
        });
        var stacks = new List<ItemStack>(world.Stacks);
        using Game.PageIndexService service = Load(world);
        string[] codes = Codes(service.StacksFor(world.Stacks, world.Stack("othermod:thing")));
        Assert.Contains("game:coke", codes);
        Assert.Contains("game:coal", codes);
        Assert.DoesNotContain("game:peat", codes);
        Assert.Equal(stacks, world.Stacks);
    }

    [Fact]
    public void DamagedFilesAreMadeAgain()
    {
        Load(MakeWorld()).Dispose();
        Settle();
        foreach (string path in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            byte[] bytes = File.ReadAllBytes(path);
            File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
        }
        var service = new Game.PageIndexService(MakeWorld().Api, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root);
        World world = MakeWorld();
        service.Begin(world.Stacks, 1, 0);
        service.Dispose();
        warnings.Clear();
        using var again = new Game.PageIndexService(world.Api, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root);
        again.Begin(world.Stacks, 1, 0);
        for (var watch = Stopwatch.StartNew(); !again.IsReady && watch.ElapsedMilliseconds < 30_000; Thread.Sleep(1))
        {
            again.Step(Stopwatch.Frequency / 1000, quiet: true);
        }
        Assert.Equal(8, again.Counts!.Recomputed);
        Assert.Contains("is made again", Assert.Single(warnings));
        again.Dispose();
        warnings.Clear();
        Assert.Equal(0, Counts(MakeWorld()).Recomputed);
    }

    [Fact]
    public void AnItemWhoseQuestionAlwaysFailsDoesNotMakeEveryLoadWait()
    {
        // The game takes the ore from the variant, and this one has none.
        World Broken() => MakeWorld(more: w => w.Take(new ItemOre(), "othermod:badore"));
        World world = Broken();
        using (var service = new Game.PageIndexService(world.Api, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root))
        {
            service.Begin(world.Stacks, 1, 0);
            for (var watch = Stopwatch.StartNew(); !service.IsReady && watch.ElapsedMilliseconds < 30_000; Thread.Sleep(1))
            {
                service.Step(Stopwatch.Frequency / 1000, quiet: true);
            }
            Assert.Contains("othermod:badore (Smashed)", Assert.Single(warnings));
            // Unknown, so it is on every page.
            Assert.Contains("othermod:badore", Codes(service.StacksFor(world.Stacks, world.Stack("game:flour"))));
        }
        warnings.Clear();
        world = Broken();
        using (var service = new Game.PageIndexService(world.Api, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root))
        {
            service.Begin(world.Stacks, 1, 0);
            // The handbook's build goes through its stacks meanwhile.
            for (var watch = Stopwatch.StartNew(); !service.IsReady && watch.ElapsedMilliseconds < 30_000; Thread.Sleep(1))
            {
                service.Step(Stopwatch.Frequency / 1000, quiet: false);
            }
            Assert.True(service.IsReady);
            Assert.Equal(0, service.Counts!.Recomputed);
            Assert.Contains("othermod:badore", Codes(service.StacksFor(world.Stacks, world.Stack("game:flour"))));
        }
        Assert.Empty(warnings);
    }

    /// <summary>Steps without a quiet moment until the worker has read what is saved. False: the index got ready.</summary>
    private static bool WaitForQuestions(Game.PageIndexService service)
    {
        int asking = 0;
        for (var watch = Stopwatch.StartNew(); !service.IsReady && asking < 20 && watch.ElapsedMilliseconds < 30_000; Thread.Sleep(1))
        {
            Assert.False(service.Step(Stopwatch.Frequency, quiet: false));
            // Reading a few files does not take this long.
            asking = watch.ElapsedMilliseconds > 1000 ? asking + 1 : 0;
        }
        return !service.IsReady;
    }

    [Fact]
    public void AColdIndexIsReadyLongBeforeTheHandbookIsBuilt()
    {
        World world = MakeWorld();
        using var service = new Game.PageIndexService(world.Api, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root);
        Assert.False(service.WantsQuiet);
        service.Begin(world.Stacks, 1, 0);
        // From the start: a worker that began now would have to end first.
        Assert.True(service.WantsQuiet);
        // While a worker goes through the stacks it only waits.
        Assert.True(WaitForQuestions(service));
        Assert.True(service.WantsQuiet);
        // It never hears of the build being done: a quiet moment is enough, and it says when it used the frame.
        int frames = 0;
        for (var watch = Stopwatch.StartNew(); !service.IsReady && watch.ElapsedMilliseconds < 30_000; Thread.Sleep(1))
        {
            frames += service.Step(0, quiet: true) ? 1 : 0;
        }
        Assert.True(service.IsReady);
        Assert.InRange(frames, 8, 9);
        Assert.False(service.WantsQuiet);
        Assert.False(service.Step(Stopwatch.Frequency, quiet: true));
        Assert.Empty(warnings);
    }

    [Fact]
    public void AWarmIndexWaitsForNothing()
    {
        Load(MakeWorld()).Dispose();
        World world = MakeWorld();
        using var service = new Game.PageIndexService(world.Api, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root);
        service.Begin(world.Stacks, 1, 0);
        for (var watch = Stopwatch.StartNew(); !service.IsReady && watch.ElapsedMilliseconds < 30_000; Thread.Sleep(1))
        {
            service.Step(Stopwatch.Frequency / 1000, quiet: false);
        }
        Assert.True(service.IsReady);
        Assert.False(service.WantsQuiet);
        Assert.Equal(0, service.Counts!.Recomputed);
    }

    [Fact]
    public void LeavingWhileItAsksKeepsWhatWasAsked()
    {
        World world = MakeWorld();
        Game.PageIndexService service = Load(world, wait: false);
        world.Questions = 0;
        // One question a frame: leave when some items were asked, but not all.
        for (var watch = Stopwatch.StartNew(); world.Questions < 10 && watch.ElapsedMilliseconds < 30_000;)
        {
            service.Step(0, quiet: true);
            Thread.Sleep(1);
        }
        service.Dispose();
        int restored = Counts(MakeWorld()).Restored;
        Assert.InRange(restored, 1, 7);
    }

    /// <summary>Waits until the workers are done (a load after them would wait too).</summary>
    private void Settle() => Counts(MakeWorld());
}
