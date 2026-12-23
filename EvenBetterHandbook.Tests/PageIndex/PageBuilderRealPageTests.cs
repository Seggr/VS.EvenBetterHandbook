extern alias mod;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
/// The game's own page builder (the real <c>GetHandbookInfo</c>, run without the game over a small world of real items, blocks and recipes)
/// makes the same page with the page index as without it. The nearest a unit test comes to <c>.ebh debug comparepages</c>: what a page shows
/// is compared, and the relations of the world must really show.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageBuilderRealPageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ebh-pagebuild-" + Guid.NewGuid().ToString("N"));
    private readonly Harmony harmony = new("evenbetterhandbook");
    private readonly List<string> log = new();
    private readonly ILogger logger;
    private readonly List<CollectibleObject> collectibles = new();
    private readonly List<ItemStack> stacks = new();
    private readonly List<GridRecipe> recipes = new();
    private readonly RecipeRegistrySystem registry = new();
    private readonly ICoreClientAPI capi;
    private readonly object? fluxTag = FluxTag.GetValue(null);

    private static readonly System.Reflection.FieldInfo FluxTag = AccessTools.Field(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "fluxTag");

    public PageBuilderRealPageTests()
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
            Lang.AvailableLanguages["en"] = GameStub.Make<ITranslationService>(("Get", a => a[0]), ("GetMatching", a => a[0]), ("GetUnformatted", a => a[0]));
            Lang.ChangeLanguage("en");
        }
        ITagRegistry<TagSet> tags = PageGameTests.Tags();
        IModLoader mods = GameStub.Make<IModLoader>(("get_Mods", _ => Array.Empty<Mod>()), ("GetModSystem", _ => registry));
        IClassRegistryAPI classes = GameStub.Make<IClassRegistryAPI>(("GetCollectibleBehaviorClass", _ => typeof(CollectibleBehaviorSqueezable)),
            ("GetBlockBehaviorClass", _ => typeof(BlockBehaviorDisplay)));
        var profiler = new FrameProfilerUtil(_ => { });
        var cache = new Dictionary<string, object> { ["handbookpierecipes"] = Array.Empty<CookingRecipe>() };
        ISettingsClass<bool> flags = GameStub.Make<ISettingsClass<bool>>();
        ISettings settings = GameStub.Make<ISettings>(("get_Bool", _ => flags));
        var random = new Random(1);
        IClientGameCalendar calendar = GameStub.Make<IClientGameCalendar>(("get_HoursPerDay", _ => 24f));
        IGuiAPI gui = GameStub.Make<IGuiAPI>();
        ICoreClientAPI? api = null;
        object byIngredient = Activator.CreateInstance(typeof(IWorldAccessor).GetProperty("FastSearchRecipesByIngredient")!.PropertyType)!;
        IClientWorldAccessor world = GameStub.Make<IClientWorldAccessor>(("get_Collectibles", _ => collectibles), ("get_GridRecipes", _ => recipes),
            ("get_FastSearchRecipesByIngredient", _ => byIngredient), ("get_FrameProfiler", _ => profiler), ("get_Api", _ => api), ("get_Rand", _ => random), ("get_Calendar", _ => calendar), ("get_EntityTypes", _ => new List<EntityProperties>()), ("get_Logger", _ => logger),
            ("get_Items", _ => collectibles.OfType<Item>().ToList()), ("get_Blocks", _ => collectibles.OfType<Block>().ToList()),
            ("GetItem", a => a[0] is AssetLocation code ? collectibles.OfType<Item>().FirstOrDefault(i => i.Code.Equals(code)) : null),
            ("GetBlock", a => a[0] is AssetLocation code ? collectibles.OfType<Block>().FirstOrDefault(b => b.Code.Equals(code)) : null));
        capi = api = GameStub.Make<ICoreClientAPI>(("get_World", _ => world), ("get_ModLoader", _ => mods), ("get_ObjectCache", _ => cache),
            ("get_CollectibleTagRegistry", _ => tags), ("get_ClassRegistry", _ => classes), ("get_Settings", _ => settings), ("get_Gui", _ => gui), ("get_Logger", _ => logger));
    }

    public void Dispose()
    {
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
        FluxTag.SetValue(null, fluxTag);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private void Add(string code, CollectibleObject collectible, string? attributes = null)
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

    private ItemStack Of(string code) => new(collectibles.First(c => c.Code.ToString() == code));

    private JsonItemStack Out(string code) => new() { Type = EnumItemClass.Item, Code = new AssetLocation(code), ResolvedItemstack = Of(code) };

    private CraftingRecipeIngredient Exact(string code) => new() { Type = EnumItemClass.Item, Code = new AssetLocation(code), ResolvedItemStack = Of(code) };

    private static CraftingRecipeIngredient Any(string code) => new() { Type = EnumItemClass.Item, Code = new AssetLocation(code), MatchingType = EnumRecipeMatchType.Wildcard };

    private void Recipe(string output, params CraftingRecipeIngredient[] ingredients) => recipes.Add(new GridRecipe
    {
        Name = new AssetLocation("game:" + recipes.Count), Output = Exact(output), Width = ingredients.Length, Height = 1, ResolvedIngredients = ingredients,
    });

    /// <summary>A pot that melts anything.</summary>
    private sealed class Crucible : Block
    {
        public override bool CanSmelt(IWorldAccessor world, ISlotProvider cookingSlotsProvider, ItemStack inputStack, ItemStack? outputStack) => true;
    }

    private void Metal(string metal)
    {
        var variant = new Vintagestory.API.Util.RelaxedReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["metal"] = metal });
        Add("game:ingot-" + metal, new ItemIngot { Variant = variant });
        Add("game:metalbit-" + metal, new Item
        {
            CombustibleProps = new CombustibleProperties { MeltingPoint = 1310, SmeltedRatio = 20, SmeltingType = EnumSmeltType.Smelt, SmeltedStack = Out("game:ingot-" + metal) },
        });
    }

    private void MakeWorld()
    {
        for (int i = 0; i < 30; i++)
        {
            Add("game:filler-" + i, new Item());
        }
        foreach (string code in new[]
                 {
                     "flour", "nail", "stone-granite", "stone-basalt", "stick", "knife", "leather", "gravel", "bowl", "clay", "arrowhead",
                     "flint", "crushed",
                 })
        {
            Add("game:" + code, new Item());
        }
        Add("game:pot", new Crucible(), "{\"cookingContainerSlots\":4,\"maxContentDimensions\":null}");
        foreach (string metal in new[] { "copper", "tin", "tinbronze" })
        {
            Metal(metal);
        }
        registry.MetalAlloys.Add(new AlloyRecipe
        {
            Output = Out("game:ingot-tinbronze"),
            Ingredients = new[] { "copper", "tin" }.Select(m => new MetalAlloyIngredient
            {
                Type = EnumItemClass.Item, Code = new AssetLocation("game:ingot-" + m), ResolvedItemstack = Of("game:ingot-" + m), MinRatio = 0.1f, MaxRatio = 0.9f,
            }).ToArray(),
        });
        Add("game:shelf", new BlockShelf());
        Add("game:toolrack", new BlockToolRack());
        Add("game:moldrack", new BlockMoldRack());
        Add("game:crock", new BlockCrock());
        Add("game:jar", new Item(), "{\"shelvable\":true,\"crockable\":true}");
        Add("game:mold", new Item(), "{\"moldrackable\":true}");
        Add("game:hammer", new Item { Tool = EnumTool.Hammer });
        Add("game:flask", new Item(), "{\"rackable\":true}");
        Add("game:peat", new Item { CombustibleProps = new CombustibleProperties { BurnTemperature = 900, BurnDuration = 10 } });
        Add("game:coke", new Item { CombustibleProps = new CombustibleProperties { BurnTemperature = 1340, BurnDuration = 10 } });
        Add("game:charcoal", new Item { CombustibleProps = new CombustibleProperties { BurnTemperature = 1300, BurnDuration = 10 } });
        Add("game:dough", new Item
        {
            // Only the hottest fuel is hot enough.
            CombustibleProps = new CombustibleProperties { MeltingPoint = 1310, SmeltedRatio = 1, SmeltingType = EnumSmeltType.Bake, SmeltedStack = Out("game:bowl") },
        });
        Add("game:grain", new Item { GrindingProps = new GrindingProperties { GroundStack = Out("game:flour") } });
        Add("game:quern", new BlockQuern());
        Add("game:ore", new Item { CrushingProps = new CrushingProperties { CrushedStack = Out("game:crushed"), HardnessTier = 1, Quantity = NatFloat.One } });
        Add("game:hide", new Item
        {
            TransitionableProps = new[]
            {
                new TransitionableProperties { Type = EnumTransitionType.Dry, TransitionedStack = Out("game:leather"), FreshHours = NatFloat.One, TransitionHours = NatFloat.One },
            },
        });
        Add("game:path", new Block
        {
            Drops = new[] { new BlockDropItemStack { Type = EnumItemClass.Item, Code = new AssetLocation("game:gravel"), ResolvedItemstack = Of("game:gravel"), Quantity = NatFloat.One } },
        });
        Recipe("game:knife", Any("game:stone-*"), Exact("game:stick"));
        Recipe("game:stick", Exact("game:knife"));
        Recipe("game:nail", Exact("game:ingot-copper"));
        for (int i = 0; i < 20; i++)
        {
            Recipe("game:filler-" + i, Any("game:filler-2*"));
        }
        registry.KnappingRecipes.Add(new KnappingRecipe { Output = Out("game:arrowhead"), Ingredient = Exact("game:flint") });
        registry.ClayFormingRecipes.Add(new ClayFormingRecipe { Output = Out("game:bowl"), Ingredient = Any("game:cla*") });
    }

    private Game.PageIndexService Load(ItemStack[] all)
    {
        var service = new Game.PageIndexService(capi, logger, new ModCore.HandbookOnceLog(), new ModCore.HandbookConfig(), root);
        service.Begin(all, 1, 0);
        for (var watch = Stopwatch.StartNew(); !service.IsReady && watch.ElapsedMilliseconds < 30_000 && log.Count == 0;)
        {
            service.Step(Stopwatch.Frequency / 1000, idle: true);
            Thread.Sleep(1);
        }
        Assert.Empty(log);
        Assert.True(service.IsReady);
        return service;
    }

    private List<string> Build(ItemStack stack, ItemStack[] all)
    {
        var builder = new CollectibleBehaviorHandbookTextAndExtraInfo(stack.Collectible);
        builder.OnLoaded(capi);
        return builder.GetHandbookInfo(new DummySlot(stack), capi, all, _ => true).Select(Describe).ToList();
    }

    private static string Describe(RichTextComponentBase component) => component switch
    {
        SlideshowItemstackTextComponent c => "stacks " + Paths(c.Itemstacks),
        SlideshowGridRecipeTextComponent c => "grid " + string.Join(" ", c.GridRecipesAndUnnamedIngredients.Select(r => r.Recipe!.Name!.Path + ":"
            + string.Join(";", (r.UnnamedIngredients ?? new Dictionary<int, ItemStack[]>()).OrderBy(p => p.Key).Select(p => p.Key + "=" + Paths(p.Value))))),
        ItemstackTextComponent c => "stack " + ((ItemSlot?)AccessTools.Field(typeof(ItemstackTextComponent), "slot").GetValue(c))!.Itemstack!.Collectible.Code.Path,
        RichTextComponent c => "text " + c.DisplayText,
        _ => component.GetType().Name,
    };

    private static string Paths(IEnumerable<ItemStack?> list) => string.Join(",", list.Select(s => s?.Collectible.Code.Path ?? "none"));

    [Fact]
    public void EveryPageShowsTheSame()
    {
        MakeWorld();
        ItemStack[] all = stacks.ToArray();
        List<List<string>> plain = all.Select(s => Build(s, all)).ToList();
        using Game.PageIndexService service = Load(all);
        Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => service.Feed);
        Assert.True(Patches.RecipesFed);
        for (int i = 0; i < all.Length; i++)
        {
            Assert.Equal(plain[i], Build(all[i], all));
            Game.PageBuildUse use = Patches.Last!;
            Assert.Equal((Game.PageFullListReason.None, Game.PageFullListReason.None), (use.StackReason, use.RecipeReason));
            Assert.InRange(use.Stacks, 1, all.Length - 10);
            Assert.InRange(use.Recipes!.Value, 0, 1);
        }
        Assert.Empty(log);

        // The comparison would notice a stack that is missing.
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
        Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => service.Feed with { Stacks = (_, stack) => (new[] { stack! }, Game.PageFullListReason.None) });
        Assert.InRange(Enumerable.Range(0, all.Length).Count(i => !plain[i].SequenceEqual(Build(all[i], all))), 10, all.Length);

        // What is compared is really there.
        void Shows(string page, params string[] texts)
        {
            string content = string.Join("\n", plain[Array.FindIndex(all, s => s.Collectible.Code.Path == page)]);
            Assert.All(texts, t => Assert.Contains(t, content));
        }
        Shows("knife", "grid 0:0=stone-");
        Shows("flour", "grain", "quern");
        Shows("bowl", "dough", "clay");
        Shows("leather", "hide");
        Shows("gravel", "path");
        Shows("arrowhead", "flint");
        Shows("crushed", "ore");
        Shows("dough", "bowl");
        Shows("metalbit-tinbronze", "stacks metalbit-copper", "stacks metalbit-tin");
        Shows("quern", "flour");
        Shows("shelf", "jar");
        Shows("jar", "shelf", "crock");
        Shows("toolrack", "hammer", "flask");
        Shows("hammer", "toolrack");
        Shows("moldrack", "mold");
    }
}
