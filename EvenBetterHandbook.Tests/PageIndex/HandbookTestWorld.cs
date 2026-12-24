extern alias mod;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using Patches = mod::EvenBetterHandbook.PageIndex.PageBuilderPatches;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// A small handbook without the game: real items, blocks and recipes in a world of stubs, the game's own page builders and the page index
/// over it. Every page is described as text, to compare one way of building it with another.
/// </summary>
public abstract class HandbookTestWorld : IDisposable
{
    protected readonly string root = Path.Combine(Path.GetTempPath(), "ebh-pagebuild-" + Guid.NewGuid().ToString("N"));
    protected readonly Harmony harmony = new("evenbetterhandbook");
    protected readonly List<string> log = new();
    protected readonly ILogger logger;
    protected readonly List<CollectibleObject> collectibles = new();
    protected readonly List<ItemStack> stacks = new();
    protected readonly List<GridRecipe> recipes = new();
    protected readonly RecipeRegistrySystem registry = new();
    protected readonly List<EntityProperties> creatures = new();
    protected readonly ICoreClientAPI capi;
    protected readonly IClientWorldAccessor world;
    protected readonly Dictionary<string, object> cache = new() { ["handbookpierecipes"] = Array.Empty<CookingRecipe>() };
    protected readonly System.Collections.Generic.OrderedDictionary<IRecipeIngredientBase, List<IRecipeBase>> byIngredient = new();
    private readonly object? fluxTag = FluxTag.GetValue(null);

    private static readonly System.Reflection.FieldInfo FluxTag = AccessTools.Field(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "fluxTag");

    protected HandbookTestWorld()
    {
        System.Func<object?[], object?> note = a =>
        {
            lock (log)
            {
                log.Add((string)a[0]! + " " + string.Join(" ", a.Skip(1).Select(v => v is object[] list ? string.Join(" ", list) : v)));
            }
            return null;
        };
        logger = GameStub.Make<ILogger>(("Warning", note), ("Error", note));
        // Fonts measure with the game's cairo.
        NativeLibrary.Load(Path.Combine(ModAssembly.GameDir, "Lib", "libcairo-2.dll"));
        // The components read the language's line breaks while they are made.
        if (Lang.CurrentLocale is null)
        {
            Lang.AvailableLanguages["en"] = GameStub.Make<ITranslationService>(("Get", a => a[0]), ("GetMatching", a => a[0]), ("GetUnformatted", a => a[0]),
                ("GetAllEntries", _ => new Dictionary<string, string>()));
            Lang.ChangeLanguage("en");
        }
        ITagRegistry<TagSet> tags = PageGameTests.Tags();
        IModLoader mods = GameStub.Make<IModLoader>(("get_Mods", _ => Array.Empty<Mod>()), ("GetModSystem", _ => registry));
        IClassRegistryAPI classes = GameStub.Make<IClassRegistryAPI>(("GetCollectibleBehaviorClass", _ => typeof(CollectibleBehaviorSqueezable)),
            ("GetBlockBehaviorClass", _ => typeof(BlockBehaviorDisplay)));
        var profiler = new FrameProfilerUtil(_ => { });
        ISettingsClass<bool> flags = GameStub.Make<ISettingsClass<bool>>();
        ISettings settings = GameStub.Make<ISettings>(("get_Bool", _ => flags));
        var random = new Random(1);
        IClientGameCalendar calendar = GameStub.Make<IClientGameCalendar>(("get_HoursPerDay", _ => 24f));
        IGuiAPI gui = GameStub.Make<IGuiAPI>();
        // A player without an entity: a stub cannot implement the interface, it has internal members.
        System.Type playerType = AccessTools.TypeByName("Vintagestory.Client.NoObf.ClientPlayer");
        object player = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(playerType);
        System.Reflection.FieldInfo data = AccessTools.Field(playerType, "worlddata");
        data.SetValue(player, System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(data.FieldType));
        IBlockAccessor blocks = GameStub.Make<IBlockAccessor>(("GetBlock",
            a => collectibles.OfType<Block>().FirstOrDefault(b => b.Code.Equals(a[0] as AssetLocation ?? new AssetLocation(a[0]!.ToString()!)))));
        ICoreClientAPI? api = null;
        world = GameStub.Make<IClientWorldAccessor>(("get_Collectibles", _ => collectibles), ("get_GridRecipes", _ => recipes),
            ("get_FastSearchRecipesByIngredient", _ => byIngredient), ("get_FrameProfiler", _ => profiler), ("get_Api", _ => api), ("get_Rand", _ => random), ("get_Calendar", _ => calendar), ("get_EntityTypes", _ => creatures), ("get_Logger", _ => logger),
            ("get_Player", _ => player), ("get_BlockAccessor", _ => blocks), ("get_Items", _ => collectibles.OfType<Item>().ToList()), ("get_Blocks", _ => collectibles.OfType<Block>().ToList()),
            ("GetItem", a => a[0] is AssetLocation code ? collectibles.OfType<Item>().FirstOrDefault(i => i.Code.Equals(code)) : collectibles[(int)a[0]! - 1] as Item),
            ("GetBlock", a => a[0] is AssetLocation code ? collectibles.OfType<Block>().FirstOrDefault(b => b.Code.Equals(code)) : collectibles[(int)a[0]! - 1] as Block));
        capi = api = GameStub.Make<ICoreClientAPI>(("get_World", _ => world), ("get_ModLoader", _ => mods), ("get_ObjectCache", _ => cache),
            ("get_CollectibleTagRegistry", _ => tags), ("get_ClassRegistry", _ => classes), ("get_Settings", _ => settings), ("get_Gui", _ => gui), ("get_Logger", _ => logger));
    }

    public virtual void Dispose()
    {
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
        FluxTag.SetValue(null, fluxTag);
        Delete(root);
    }

    /// <summary>Deletes a test's folder: a worker of an ended page index may still be writing there.</summary>
    internal static void Delete(string folder)
    {
        for (var watch = Stopwatch.StartNew(); Directory.Exists(folder); Thread.Sleep(20))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && watch.ElapsedMilliseconds < 10_000)
            {
            }
        }
    }

    protected void Add(string code, CollectibleObject collectible, string? attributes = null)
    {
        collectible.Code = new AssetLocation(code);
        collectible.Attributes = attributes is null ? null : new JsonObject(JToken.Parse(attributes));
        collectible.CollectibleBehaviors ??= Array.Empty<CollectibleBehavior>();
        if (collectible is Item item)
        {
            item.ItemId = collectibles.Count + 1;
        }
        else if (collectible is Block block)
        {
            block.BlockId = collectibles.Count + 1;
            block.BlockBehaviors ??= Array.Empty<BlockBehavior>();
        }
        AccessTools.Field(typeof(CollectibleObject), "api").SetValue(collectible, capi);
        collectibles.Add(collectible);
        stacks.Add(new ItemStack(collectible));
    }

    /// <summary>An item whose page the game's constructor makes without a running game.</summary>
    protected sealed class Described : Item
    {
        public override string GetHeldItemName(ItemStack itemStack) => "name of " + Code.Path;

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo) => dsc.Append("what " + Code.Path + " is for");
    }

    protected ItemStack Of(string code) => new(collectibles.First(c => c.Code.ToString() == code));

    protected JsonItemStack Out(string code) => new() { Type = EnumItemClass.Item, Code = new AssetLocation(code), ResolvedItemstack = Of(code) };

    protected CraftingRecipeIngredient Exact(string code) => new() { Type = EnumItemClass.Item, Code = new AssetLocation(code), ResolvedItemStack = Of(code) };

    protected static CraftingRecipeIngredient Any(string code) => new() { Type = EnumItemClass.Item, Code = new AssetLocation(code), MatchingType = EnumRecipeMatchType.Wildcard };

    /// <summary>A grid recipe, known to the game's search by ingredient too.</summary>
    protected GridRecipe Recipe(string output, params CraftingRecipeIngredient[] ingredients)
    {
        var recipe = new GridRecipe
        {
            Name = new AssetLocation("game:" + recipes.Count), Output = Exact(output), Width = ingredients.Length, Height = 1, ResolvedIngredients = ingredients,
        };
        foreach (CraftingRecipeIngredient ingredient in ingredients)
        {
            Assert.True(ingredient.Resolve(world, "test", recipe));
        }
        recipes.Add(recipe);
        return recipe;
    }

    /// <summary>What a meal and a pie are shown in.</summary>
    protected void AddPots()
    {
        var bowl = new BlockMeal { CollisionBoxes = [null] };
        Add("game:bowl-meal", bowl);
        cache["allMealBowls"] = new[] { bowl };
        Add("game:pie-perfect", new BlockPie());
        BlockPie.TopCrustTypes ??= [new PieTopCrustType { Code = "full", ShapeElement = "x" }];
    }

    protected static CookingRecipeStack Valid(string code, string? cooked = null) => new()
    {
        Type = EnumItemClass.Item, Code = new AssetLocation(code), StackSize = 1,
        CookedStack = cooked is null ? null : new JsonItemStack { Type = EnumItemClass.Item, Code = new AssetLocation(cooked) },
    };

    protected CookingRecipe Meal(string code, params (string Code, int Min, int Max, CookingRecipeStack[] Stacks)[] ingredients)
    {
        var recipe = new CookingRecipe
        {
            Code = code, Enabled = true,
            Ingredients = ingredients.Select(i => new CookingRecipeIngredient { Code = i.Code, TypeName = i.Code, MinQuantity = i.Min, MaxQuantity = i.Max, ValidStacks = i.Stacks }).ToArray(),
        };
        foreach (CookingRecipeIngredient ingredient in recipe.Ingredients)
        {
            AccessTools.Method(typeof(CookingRecipeIngredient), "Resolve").Invoke(ingredient, [world, "test"]);
        }
        return recipe;
    }

    private protected Game.PageIndexService Load(ItemStack[] all, bool mayWarn = false)
    {
        var service = new Game.PageIndexService(capi, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root);
        service.Begin(all, 1, 0);
        for (var watch = Stopwatch.StartNew(); !service.IsReady && watch.ElapsedMilliseconds < 30_000 && (mayWarn || log.Count == 0);)
        {
            service.Step(Stopwatch.Frequency / 1000, quiet: true);
            Thread.Sleep(1);
        }
        if (!mayWarn)
        {
            Assert.Empty(log);
        }
        Assert.True(service.IsReady);
        return service;
    }

    protected List<string> Build(ItemStack stack, ItemStack[] all)
    {
        var builder = new CollectibleBehaviorHandbookTextAndExtraInfo(stack.Collectible);
        builder.OnLoaded(capi);
        return builder.GetHandbookInfo(new DummySlot(stack), capi, all, _ => true).Select(Describe).ToList();
    }

    protected static string Describe(RichTextComponentBase component) => component switch
    {
        SlideshowItemstackTextComponent c => "stacks " + Paths(c.Itemstacks),
        SlideshowGridRecipeTextComponent c => "grid " + string.Join(" ", c.GridRecipesAndUnnamedIngredients.Select(r => r.Recipe!.Name!.Path + ":"
            + string.Join(";", (r.UnnamedIngredients ?? new Dictionary<int, ItemStack[]>()).OrderBy(p => p.Key).Select(p => p.Key + "=" + Paths(p.Value))))),
        ItemstackTextComponent c => "stack " + ((ItemSlot?)AccessTools.Field(typeof(ItemstackTextComponent), "slot").GetValue(c))!.Itemstack!.Collectible.Code.Path,
        RichTextComponent c => "text " + c.DisplayText,
        MealstackTextComponent c => "meal " + ((CookingRecipe?)AccessTools.Field(typeof(MealstackTextComponent), "recipe")?.GetValue(c))?.Code,
        _ => component.GetType().Name,
    };

    protected static string Paths(IEnumerable<ItemStack?> list) => string.Join(",", list.Select(s => s is null ? "none"
        : s.Collectible.Code.Path + (s.StackSize == 1 ? "" : "*" + s.StackSize) + Attributes(s)));

    /// <summary>The attributes, without the ones the game sets while it reads a stack.</summary>
    private static string Attributes(ItemStack stack)
    {
        var own = (TreeAttribute)stack.Attributes.Clone();
        own.RemoveAttribute("transitionstate");
        return own.Count == 0 ? "" : own.ToJsonToken();
    }
}
