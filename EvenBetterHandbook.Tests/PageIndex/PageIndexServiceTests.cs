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

    /// <summary>One start of the game: new objects, other numbers, everything else as the mods' assets say.</summary>
    private sealed class World
    {
        public readonly List<CollectibleObject> Collectibles = new();
        public readonly List<GridRecipe> Recipes = new();
        public readonly ICoreClientAPI Api;
        public ItemStack[] Stacks = Array.Empty<ItemStack>();

        /// <summary>How often the main thread asked for the world: a few times for every item whose facts are read.</summary>
        public int Questions;

        public World(int firstId)
        {
            nextId = firstId;
            IClientWorldAccessor world = GameStub.Make<IClientWorldAccessor>(("get_Collectibles", _ => Collectibles), ("get_GridRecipes", _ => Recipes));
            ITagRegistry<TagSet> tags = PageGameTests.Tags();
            var registry = new RecipeRegistrySystem();
            IModLoader mods = GameStub.Make<IModLoader>(("get_Mods", _ => Array.Empty<Mod>()), ("GetModSystem", _ => registry));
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

        public Item Add(string code, string? attributes = null, Action<Item>? with = null)
        {
            var item = new Item
            {
                ItemId = nextId++,
                Code = new AssetLocation(code),
                Attributes = attributes is null ? null : new JsonObject(JToken.Parse(attributes)),
                CollectibleBehaviors = Array.Empty<CollectibleBehavior>(),
            };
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
                service.Step(Stopwatch.Frequency / 1000, idle: true);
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
        world.Recipes.Add(world.Recipes[0]);
        Assert.Equal(Game.PageFullListReason.OtherList, service.RecipesFor(world.Recipes, pot).Reason);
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
            again.Step(Stopwatch.Frequency / 1000, idle: true);
        }
        Assert.Equal(8, again.Counts!.Recomputed);
        Assert.Contains("is made again", Assert.Single(warnings));
        again.Dispose();
        warnings.Clear();
        Assert.Equal(0, Counts(MakeWorld()).Recomputed);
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
            service.Step(0, idle: true);
            Thread.Sleep(1);
        }
        service.Dispose();
        int restored = Counts(MakeWorld()).Restored;
        Assert.InRange(restored, 1, 7);
    }

    /// <summary>Waits until the workers are done (a load after them would wait too).</summary>
    private void Settle() => Counts(MakeWorld());
}
