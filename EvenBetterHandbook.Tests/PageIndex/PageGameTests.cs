extern alias mod;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using EvenBetterHandbook.PageIndex;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using ModRuntime = mod::EvenBetterHandbook.Runtime;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Stands in for a game interface: answers the members the test names, everything else gives the default value.</summary>
public class GameStub : DispatchProxy
{
    public Dictionary<string, System.Func<object?[], object?>> Answers { get; } = new();

    public static T Make<T>(params (string Member, System.Func<object?[], object?> Answer)[] answers) where T : class
    {
        T proxy = Create<T, GameStub>();
        foreach ((string member, System.Func<object?[], object?> answer) in answers)
        {
            ((GameStub)(object)proxy).Answers[member] = answer;
        }
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
        => Answers.TryGetValue(method!.Name, out System.Func<object?[], object?>? answer) ? answer(args ?? Array.Empty<object?>())
            : method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
}

/// <summary>An item of a mod nobody reviewed.</summary>
public sealed class UnreviewedItem : Item
{
    public override GrindingProperties? GetGrindingProperties(IWorldAccessor world, ItemStack itemstack) => null;

    public override bool Equals(ItemStack thisStack, ItemStack otherStack, params string[] ignoreAttributeSubTrees) => true;
}

/// <summary>
/// The page index's game side on real items and blocks of the game's classes, without a running game: the fingerprint changes with every
/// input of the facts (DES-0005 section 7) and with nothing else, the reader reads what the page builder reads, the review knows its own
/// from other mods' code.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageGameTests
{
    private readonly List<CollectibleObject> collectibles = new();
    private readonly IWorldAccessor world;
    private readonly ICoreClientAPI capi;

    public PageGameTests()
    {
        world = GameStub.Make<IClientWorldAccessor>(
            ("GetItem", a => a[0] is AssetLocation code ? collectibles.OfType<Item>().FirstOrDefault(i => i.Code.Equals(code)) : null),
            ("get_Collectibles", _ => collectibles),
            ("GetBlock", a => a[0] is AssetLocation code ? collectibles.OfType<Block>().FirstOrDefault(b => b.Code.Equals(code)) : null));
        ITagRegistry<TagSet> tags = Tags();
        IClassRegistryAPI classes = GameStub.Make<IClassRegistryAPI>(
            ("GetCollectibleBehaviorClass", _ => typeof(CollectibleBehaviorSqueezable)), ("GetBlockBehaviorClass", _ => typeof(BlockBehaviorDisplay)));
        capi = GameStub.Make<ICoreClientAPI>(("get_World", _ => world), ("get_CollectibleTagRegistry", _ => tags), ("get_ClassRegistry", _ => classes));
    }

    /// <summary>The game's own registry, with a few tags in the given order.</summary>
    internal static ITagRegistry<TagSet> Tags(params string[] names)
    {
        Type type = typeof(ITagRegistry<>).Assembly.GetTypes()
            .Concat(AccessTools.GetTypesFromAssembly(typeof(Vintagestory.Client.NoObf.ClientMain).Assembly))
            .First(t => !t.IsAbstract && !t.IsInterface && typeof(ITagRegistry<TagSet>).IsAssignableFrom(t));
        ConstructorInfo constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)[0];
        var registry = (ITagRegistry<TagSet>)constructor.Invoke(constructor.GetParameters()
            .Select(p => p.ParameterType == typeof(string) ? "test"
                : p.ParameterType == typeof(ILogger) ? GameStub.Make<ILogger>()
                : p.HasDefaultValue ? p.DefaultValue
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
        ((ITagRegistry<TagSet>)registry).TryRegister((IEnumerable<string>)(names.Length > 0 ? names : new[] { "flux", "hide", "leather" }));
        return registry;
    }

    private static TagSet TagsOf(ITagRegistry<TagSet> registry, params string[] names)
    {
        registry.TryCreateTagSet(out TagSet set, (IEnumerable<string>)names);
        return set;
    }

    private T Known<T>(T collectible, string code, string? attributes = null, int id = 0) where T : CollectibleObject
    {
        collectible.Code = new AssetLocation(code);
        collectible.Attributes = attributes is null ? null : new JsonObject(JToken.Parse(attributes));
        collectible.CollectibleBehaviors ??= Array.Empty<CollectibleBehavior>();
        if (collectible is Item item)
        {
            item.ItemId = id == 0 ? collectibles.Count + 1 : id;
        }
        else if (collectible is Block block)
        {
            block.BlockId = id == 0 ? collectibles.Count + 1 : id;
            block.BlockBehaviors ??= Array.Empty<BlockBehavior>();
        }
        AccessTools.Field(typeof(CollectibleObject), "api").SetValue(collectible, capi);
        collectibles.Add(collectible);
        return collectible;
    }

    private static JsonItemStack Output(string code, EnumItemClass type = EnumItemClass.Item) => new() { Type = type, Code = new AssetLocation(code) };

    private Game.PageFactHasher Hasher(ITagRegistry<TagSet>? tags = null)
        => new(world, Identity(), ModRuntime.HandbookTagTable.Create(tags ?? capi.CollectibleTagRegistry));

    private static ModRuntime.HandbookCodeIdentity Identity()
        => (ModRuntime.HandbookCodeIdentity)Activator.CreateInstance(typeof(ModRuntime.HandbookCodeIdentity), nonPublic: true)!;

    private ulong Hash(CollectibleObject collectible, ITagRegistry<TagSet>? tags = null, params ItemStack[] stacks)
    {
        var fp = new ModCore.HandbookFingerprint();
        IReadOnlyList<ItemStack> list = stacks.Length > 0 ? stacks : new[] { new ItemStack(collectible) };
        string text = Game.PageFactHasher.Text(collectible);
        Hasher(tags).Add(fp, collectible, list, new Game.PageCodeReview(Identity()).Review(collectible, list, text), text);
        return fp.GetHash();
    }

    // ---------- the fingerprint ----------

    private static readonly Dictionary<string, Action<Item>> Inputs = new()
    {
        { "attributes", i => i.Attributes = new JsonObject(JToken.Parse("{\"isFlux\":true}")) },
        { "burn temperature", i => i.CombustibleProps = new CombustibleProperties { BurnTemperature = 700 } },
        { "smelted stack", i => i.CombustibleProps = new CombustibleProperties { SmeltedStack = Output("game:ingot-iron") } },
        { "ground stack", i => i.GrindingProps = new GrindingProperties { GroundStack = Output("game:flour-rye") } },
        { "crushed stack", i => i.CrushingProps = new CrushingProperties { CrushedStack = Output("game:crushed-ilmenite") } },
        { "transitioned stack", i => i.TransitionableProps = new[] { new TransitionableProperties { Type = EnumTransitionType.Perish, TransitionedStack = Output("game:rot") } } },
        { "tool", i => i.Tool = EnumTool.Knife },
        { "behaviour", i => i.CollectibleBehaviors = new CollectibleBehavior[] { new CollectibleBehaviorSqueezable(i) } },
        { "behaviour properties", i => i.CollectibleBehaviors = new CollectibleBehavior[] { new CollectibleBehaviorSqueezable(i) { propertiesAtString = "{\"a\":1}" } } },
    };

    public static TheoryData<string> InputNames => new(Inputs.Keys);

    [Theory]
    [MemberData(nameof(InputNames))]
    public void EveryInputOfAnItemsFactsChangesItsFingerprint(string what)
    {
        Item item = Known(new Item(), "game:thing");
        ulong before = Hash(item);
        Inputs[what](item);
        Assert.NotEqual(before, Hash(item));
    }

    [Fact]
    public void TheKindOfTransitionAndTheOutputsCodeChangeTheFingerprint()
    {
        Item item = Known(new Item(), "game:thing");
        item.TransitionableProps = new[] { new TransitionableProperties { Type = EnumTransitionType.Perish, TransitionedStack = Output("game:rot") } };
        ulong perish = Hash(item);
        item.TransitionableProps[0].Type = EnumTransitionType.None;
        ulong none = Hash(item);
        item.TransitionableProps[0].TransitionedStack = Output("game:rot2");
        Assert.Equal(3, new[] { perish, none, Hash(item) }.Distinct().Count());
    }

    /// <summary>Other mods write into the behaviours after they read their JSON.</summary>
    [Fact]
    public void WhatAModWritesIntoABehaviourChangesTheFingerprint()
    {
        Item item = Known(new Item(), "game:thing");
        var squeezable = new CollectibleBehaviorSqueezable(item);
        var processable = new CollectibleBehaviorGroundStoredProcessable(item);
        item.CollectibleBehaviors = new CollectibleBehavior[] { squeezable, processable };
        var hashes = new List<ulong> { Hash(item) };
        void Changed(Action change)
        {
            change();
            hashes.Add(Hash(item));
        }

        Changed(() => squeezable.ReturnStacks = new[] { Output("game:rind") });
        Changed(() => squeezable.ReturnStacks![0].Code = new AssetLocation("game:peel"));
        Changed(() => squeezable.SqueezedLiquid = Known(new Item(), "game:juice"));
        Changed(() => processable.ProcessedStacks = new[] { new BlockDropItemStack { Type = EnumItemClass.Item, Code = new AssetLocation("game:seeds") } });
        Changed(() => processable.ProcessedStacks![0].Code = new AssetLocation("game:husk"));
        Changed(() => processable.RemainingItem = Output("game:stalk"));
        Changed(() => processable.RemainingItem = null);
        // The last one is as it was before the last but one.
        Assert.Equal(hashes[^3], hashes[^1]);
        Assert.Equal(hashes.Count - 1, hashes.Distinct().Count());
    }

    [Fact]
    public void WhatAModWritesIntoADisplayOrAFruitTreeChangesTheFingerprint()
    {
        Block shelf = Known(new Block(), "game:shelf");
        var display = new BlockBehaviorDisplay(shelf) { PlacementSurfaces = new[] { new PlacementSurface { DisplayCategory = "shelf" } } };
        shelf.BlockBehaviors = new BlockBehavior[] { display };
        ulong before = Hash(shelf);
        display.PlacementSurfaces[0].DisplayCategory = "table";
        Assert.NotEqual(before, Hash(shelf));

        BlockFruitTreeBranch tree = Known(new BlockFruitTreeBranch(), "game:branch");
        FruitTreeTypeProperties Fruit(string code) => new() { FruitStacks = new[] { new BlockDropItemStack { Type = EnumItemClass.Item, Code = new AssetLocation(code) } } };
        tree.TypeProps = new() { ["pear"] = Fruit("game:pear"), ["apple"] = Fruit("game:apple") };
        before = Hash(tree);
        tree.TypeProps = new() { ["apple"] = Fruit("game:apple"), ["pear"] = Fruit("game:pear") };
        Assert.Equal(before, Hash(tree));
        tree.TypeProps["pear"] = Fruit("game:quince");
        Assert.NotEqual(before, Hash(tree));
    }

    [Fact]
    public void TheClassTheCodeAndTheStacksChangeTheFingerprint()
    {
        Item item = Known(new Item(), "game:thing");
        Item other = Known(new Item(), "game:thing2");
        Item ore = Known(new ItemIngot(), "game:thing");
        var red = new ItemStack(item);
        red.Attributes.SetString("color", "red");
        Assert.Equal(4, new[] { Hash(item), Hash(other), Hash(ore), Hash(item, null, red) }.Distinct().Count());
    }

    [Fact]
    public void ABlocksDropsChangeItsFingerprint()
    {
        Block block = Known(new Block(), "game:rock");
        ulong none = Hash(block);
        block.Drops = new[] { new BlockDropItemStack { Type = EnumItemClass.Item, Code = new AssetLocation("game:stone") } };
        ulong stone = Hash(block);
        block.Drops[0].Type = EnumItemClass.Block;
        Assert.Equal(3, new[] { none, stone, Hash(block) }.Distinct().Count());
    }

    [Fact]
    public void TagsEnterByNameNotByNumber()
    {
        ITagRegistry<TagSet> one = Tags("hide", "leather", "flux"), two = Tags("other", "flux", "leather", "hide");
        Item item = Known(new Item(), "game:thing");
        ulong untagged = Hash(item, one);
        item.Tags = TagsOf(one, "hide", "leather");
        ulong first = Hash(item, one);
        item.Tags = TagsOf(two, "leather", "hide");
        Assert.Equal(first, Hash(item, two));
        Assert.NotEqual(untagged, first);
    }

    [Fact]
    public void WhatDiffersBetweenTwoStartsDoesNotChangeTheFingerprint()
    {
        Item item = Known(new Item(), "game:thing", "{\"a\":{\"b\":1}}", id: 5);
        item.CombustibleProps = new CombustibleProperties { SmeltedStack = Output("game:ingot-iron") };
        var a = new ItemStack(item);
        a.Attributes.SetString("x", "1");
        a.Attributes.SetString("y", "2");
        var b = new ItemStack(item);
        b.Attributes.SetString("y", "2");
        b.Attributes.SetString("x", "1");
        ulong before = Hash(item, null, new ItemStack(item), a);

        // Another number, an output that is resolved by now, attributes and stacks in another order, a temperature.
        item.ItemId = 77;
        item.CombustibleProps.SmeltedStack.ResolvedItemstack = new ItemStack(Known(new Item(), "game:ingot-iron"));
        b.Attributes.SetFloat("temperature", 20);
        Assert.Equal(before, Hash(item, null, b, new ItemStack(item)));
    }

    [Fact]
    public void TheBlockNumbersWorldgenWritesDoNotChangeTheFingerprint()
    {
        Block ore = Known(new Block(), "game:ore", "{\"a\":1}"), rock = Known(new Block(), "game:rock");
        ulong oreBefore = Hash(ore), rockBefore = Hash(rock);
        // As the game's DiscGenerator does, in two worlds.
        foreach (int[] ids in new[] { new[] { 5, 6 }, new[] { 105, 107 } })
        {
            ore.Attributes!.Token!["hostRock"] = JToken.FromObject(ids);
            rock.Attributes = new JsonObject(JToken.Parse("{}"));
            rock.Attributes.Token!["hostRockFor"] = JToken.FromObject(ids);
            Assert.Equal(oreBefore, Hash(ore));
            Assert.Equal(rockBefore, Hash(rock));
        }
        ore.Attributes!.Token!["a"] = 2;
        Assert.NotEqual(oreBefore, Hash(ore));
    }

    [Fact]
    public void BlockNumbersThatShowOnAPageBecomeCodes()
    {
        static string? Text(string json, int first) => ModRuntime.HandbookAttributeText.Of(new JsonObject(JToken.Parse(json)), id => id < first ? null : "game:rock-" + (id - first));
        string one = Text("{\"hostRock\":[10,12],\"b\":{\"c\":[10]},\"hostRockFor\":[11]}", 10)!;
        Assert.Equal(one, Text("{\"hostRock\":[500,502],\"b\":{\"c\":[10]},\"hostRockFor\":[501]}", 500));
        Assert.All(new[] { "game:rock-0", "game:rock-1", "game:rock-2", "10" }, t => Assert.Contains(t, one));
        Assert.NotEqual(one, Text("{\"hostRock\":[10,13],\"b\":{\"c\":[10]},\"hostRockFor\":[11]}", 10));
        Assert.Contains("?", Text("{\"hostRock\":[3]}", 10));
        // Others read as before, so what is saved for them still holds.
        var plain = new JsonObject(JToken.Parse("{\"b\":{\"c\":[10]}}"));
        Assert.Equal(plain.ToString(), ModRuntime.HandbookAttributeText.Of(plain, _ => "x"));
        Assert.Null(ModRuntime.HandbookAttributeText.Of(null, _ => "x"));
    }

    [Fact]
    public void TheFingerprintIsTheSameInEveryProcess()
    {
        // A fixed value: string.GetHashCode and the like would give another one in every process.
        Item item = Known(new Item(), "game:thing", "{\"isFlux\":true}");
        item.Tags = TagsOf(capi.CollectibleTagRegistry, "hide");
        item.GrindingProps = new GrindingProperties { GroundStack = Output("game:flour-rye") };
        Assert.Equal(GoldenItem, Hash(item).ToString("x16"));
    }

    private const string GoldenItem = "10d619ba46b5fe32";

    /// <summary>What crafting reads of an output, a returned stack or an ingredient: durability, spoiling, tags.</summary>
    public static readonly TheoryData<string, string> CraftingInputs = new()
    {
        { "game:made", "durability" }, { "game:made", "transition" }, { "game:made", "hours" }, { "game:made", "tags" }, { "game:made", "json" },
        { "game:back", "durability" }, { "game:back", "transition" }, { "game:back", "hours" }, { "game:back", "tags" },
        { "game:tool", "durability" }, { "game:tool", "transition" }, { "game:tool", "hours" }, { "game:tool", "tags" },
    };

    [Theory]
    [MemberData(nameof(CraftingInputs))]
    public void WhatCraftingReadsOfAnItemChangesTheHashOfItsRecipes(string code, string what)
    {
        foreach (string item in new[] { "game:made", "game:back", "game:tool", "game:other" })
        {
            Known(new Item(), item).TransitionableProps = new[] { new TransitionableProperties { Type = EnumTransitionType.Dry, TransitionedStack = Output("game:dust") } };
        }
        Item Of(string wanted) => collectibles.OfType<Item>().First(i => i.Code.ToString() == wanted);
        CraftingRecipeIngredient Exact(string wanted) => new()
        {
            Type = EnumItemClass.Item, Code = new AssetLocation(wanted), MatchingType = EnumRecipeMatchType.Exact, ResolvedItemStack = new ItemStack(Of(wanted)),
        };
        var ingredient = new CraftingRecipeIngredient
        {
            // Without its stack, as it is before a page asked for it.
            Type = EnumItemClass.Item, Code = new AssetLocation("game:tool"), MatchingType = EnumRecipeMatchType.Exact,
            ReturnedStack = new JsonItemStack { Type = EnumItemClass.Item, Code = new AssetLocation("game:back"), ResolvedItemstack = new ItemStack(Of("game:back")) },
        };
        var recipe = new GridRecipe { Output = Exact("game:made"), ResolvedIngredients = new[] { ingredient } };
        ulong Hash()
        {
            Game.PageFactHasher hasher = Hasher();
            return hasher.RecipeHash(recipe, hasher.ItemHash);
        }

        ulong before = Hash();
        Change(Of("game:other"));
        Assert.Equal(before, Hash());
        ulong alone = Hasher().ItemHash(Of(code));
        Change(Of(code));
        Assert.NotEqual(before, Hash());
        Assert.NotEqual(alone, Hasher().ItemHash(Of(code)));

        void Change(Item item)
        {
            switch (what)
            {
                case "durability": item.Durability = 77; break;
                case "transition": item.TransitionableProps![0].Type = EnumTransitionType.Perish; break;
                case "hours": item.TransitionableProps![0].FreshHours = Vintagestory.API.MathTools.NatFloat.createUniform(7, 0); break;
                case "tags": item.Tags = TagsOf(capi.CollectibleTagRegistry, "hide"); break;
                default: item.Attributes = new JsonObject(JToken.Parse("{\"a\":1}")); break;
            }
        }
    }

    [Fact]
    public void AVesselDependsOnWhichItemsTheGameHas()
    {
        Block vessel = Known(new BlockLootVessel(), "game:lootvessel");
        ulong before = Hash(vessel);
        Known(new Item(), "game:added");
        ulong added = Hash(vessel);
        Known(new Item(), "othermod:added");
        Assert.NotEqual(before, added);
        Assert.Equal(added, Hash(vessel));
    }

    // ---------- types of other mods ----------

    [Fact]
    public void ATypeOfAnotherModIsFoundByItsFullNameAlsoWhenItComesLater()
    {
        Assert.Equal(typeof(ACulinaryArtillery.GetHandbookCreatedByPatch), Game.ModTypes.Find("ACulinaryArtillery.GetHandbookCreatedByPatch"));
        Assert.Null(Game.ModTypes.Find("GetHandbookCreatedByPatch"));
        string name = "Late.Mod" + Guid.NewGuid().ToString("N");
        Assert.Null(Game.ModTypes.Find(name));
        Type late = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.Run).DefineDynamicModule("m").DefineType(name).CreateType();
        Assert.Equal(late, Game.ModTypes.Find(name));
    }

    /// <summary>For a type that is not there, <c>AccessTools.TypeByName</c> lists every type of every assembly, every time.</summary>
    [Fact]
    public void ThePageIndexDoesNotUseHarmonysSearchForTypes()
    {
        MethodInfo search = AccessTools.Method(typeof(AccessTools), nameof(AccessTools.TypeByName));
        var harmony = new Harmony("ebh-tests-search");
        harmony.Patch(search, prefix: new HarmonyMethod(AccessTools.Method(typeof(PageGameTests), nameof(NoteSearch))));
        try
        {
            Searches.Clear();
            _ = new Game.PageAttributes();
            Assert.False(Game.PageGroupedItems.Bind().Active);
            Assert.Empty(Searches);
        }
        finally
        {
            harmony.UnpatchAll("ebh-tests-search");
        }
    }

    private static readonly List<string> Searches = new();

    private static void NoteSearch(string name) => Searches.Add(name);

    // ---------- the review ----------

    [Fact]
    public void TheGamesOwnItemsAreKnown()
    {
        var review = new Game.PageCodeReview(Identity());
        Assert.False(review.MatchingUnknown);
        Assert.False(review.CreatedByUnknown);
        foreach (CollectibleObject collectible in new CollectibleObject[]
        {
            Known(new Item(), "game:a"), Known(new ItemOre(), "game:b"), Known(new Block(), "game:c"), Known(new BlockStairs(), "game:d"),
            Known(new BlockReeds(), "game:e"), Known(new ItemIngot(), "game:f"),
        })
        {
            Assert.Equal(PageUnknown.None, (PageUnknown)(uint)review.Review(collectible, new[] { new ItemStack(collectible) }, "").Unknown);
        }
        Assert.Empty(review.UnreviewedPatches);
    }

    private PageUnknown UnknownOf(CollectibleObject collectible)
        => (PageUnknown)(uint)new Game.PageCodeReview(Identity()).Review(collectible, new[] { new ItemStack(collectible) }, "").Unknown;

    [Fact]
    public void ABlockWhoseDropsDependOnThePlaceIsUnknown()
        => Assert.Equal(PageUnknown.Drops, UnknownOf(Known(new BlockToolMold(), "game:toolmold")));

    public static readonly TheoryData<Type> KnownDrops = new()
    {
        typeof(BlockVines), typeof(BlockBed), typeof(BlockFenceGate), typeof(BlockTroughDoubleBlock), typeof(BlockSimpleCoating),
        typeof(BlockFenceGateRoughHewn), typeof(BlockGroundAndSideAttachable), typeof(BlockHangingLichen), typeof(BlockBloomery), typeof(BlockFullCoating), typeof(BlockMetalPartPile), typeof(BlockSkep), typeof(BlockSmeltedContainer), typeof(BlockWateringCan),
    };

    [Theory]
    [MemberData(nameof(KnownDrops))]
    public void TheGamesBlocksWhoseDropsWereReadAreKnown(Type type)
        => Assert.Equal(PageUnknown.None, UnknownOf(Known((Block)Activator.CreateInstance(type)!, "game:thing")));

    private sealed class BehaviorDropsMore(Block block) : BlockBehavior(block)
    {
        public override ItemStack[] GetDrops(IWorldAccessor world, Vintagestory.API.MathTools.BlockPos pos, IPlayer byPlayer, ref float dropChanceMultiplier, ref EnumHandling handling)
            => Array.Empty<ItemStack>();
    }

    [Fact]
    public void ABehaviourThatMayDropMoreMakesThemUnknownWhereTheBlockAsksIt()
    {
        Block can = Known(new BlockWateringCan(), "game:can"), plain = Known(new Block(), "game:plain");
        can.BlockBehaviors = new BlockBehavior[] { new BehaviorDropsMore(can) };
        plain.BlockBehaviors = new BlockBehavior[] { new BehaviorDropsMore(plain) };
        Assert.Equal(PageUnknown.Drops, UnknownOf(can));
        Assert.Equal(PageUnknown.None, UnknownOf(plain));
    }

    /// <summary>A mod's block that inherits what the handbook asks and changes what that asks.</summary>
    private sealed class VinesThatDropMore : BlockVines
    {
        public override ItemStack[] GetDrops(IWorldAccessor world, Vintagestory.API.MathTools.BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1f)
            => Array.Empty<ItemStack>();
    }

    private sealed class BlockThatDropsMore : Block
    {
        public override ItemStack[] GetDrops(IWorldAccessor world, Vintagestory.API.MathTools.BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1f)
            => Array.Empty<ItemStack>();
    }

    [Fact]
    public void AModsBlockThatBreaksInItsOwnWayIsUnknownOnlyWhereTheHandbookBreaksIt()
    {
        Assert.Equal(PageUnknown.Drops, UnknownOf(Known(new VinesThatDropMore(), "game:vines")));
        // The game's own method lists the block's drops and breaks nothing.
        Assert.Equal(PageUnknown.None, UnknownOf(Known(new BlockThatDropsMore(), "game:block")));
    }

    [Fact]
    public void APatchOnTheDiceMakesRolledDropsUnknown()
    {
        Block bloomery = Known(new BlockBloomery(), "game:bloomery"), plain = Known(new Block(), "game:plain");
        MethodInfo method = AccessTools.Method(typeof(BlockDropItemStack), nameof(BlockDropItemStack.GetNextItemStack));
        var harmony = new Harmony("ebh-tests-page-index");
        harmony.Patch(method, postfix: new HarmonyMethod(typeof(PageGameTests), nameof(SomePostfix)));
        try
        {
            Assert.Equal(PageUnknown.Drops, UnknownOf(bloomery));
            Assert.Equal(PageUnknown.None, UnknownOf(plain));
        }
        finally
        {
            harmony.UnpatchAll("ebh-tests-page-index");
        }
    }

    [Fact]
    public void RolledDropsAreEverythingThatMayComeOut()
    {
        BlockDropItemStack Drop(string code, float chance) => new()
        {
            Type = EnumItemClass.Item, Code = new AssetLocation(code), ResolvedItemstack = new ItemStack(Known(new Item(), code)),
            Quantity = Vintagestory.API.MathTools.NatFloat.createUniform(chance, 0),
        };
        Block pile = Known(new BlockMetalPartPile(), "game:pile");
        pile.Drops = new[] { Drop("game:gear", 0.001f), Drop("game:scrap", 0f) };
        Block coating = Known(new BlockFullCoating(), "game:coating");
        coating.Drops = new[] { Drop("game:moss", 1), Drop("game:never", 1) };
        Assert.Equal(new[] { "Drops i:game:gear", "Drops i:game:scrap" }, Read(pile).Outputs);
        Assert.Equal(new[] { "Drops i:game:moss" }, Read(coating).Outputs);
        Assert.Contains("Drops b:game:can", Read(Known(new BlockWateringCan(), "game:can")).Outputs);
    }

    [Theory]
    [InlineData("vsfoodoverhaul:stewmeat-redmeat-raw", true)]
    [InlineData("game:redmeat-vintage-raw", true)]
    [InlineData("game:claybottle-red", true)]
    [InlineData("pemmican:anything", true)]
    [InlineData("expandedfoods:sausage-seasoned-raw", true)]
    [InlineData("game:redmeat-cooked", false)]
    [InlineData("game:knife-generic-copper", false)]
    [InlineData("vsfoodoverhaul:board", false)]
    public void OutputsAModWritesIntoAreNotRemembered(string code, bool changes)
    {
        Assert.Equal(changes, Game.PageCodeReview.ChangesOutput(new AssetLocation(code)));
        Assert.Equal(!changes, new Game.PageCodeReview(Identity()).CraftsPlainly(Known(new Item(), code)));
    }

    [Fact]
    public void ReviewedPatchesOnCookingAndCraftingLeaveTheFactsKnown()
    {
        Item item = Known(new Item(), "game:thing");
        MethodInfo cooking = AccessTools.Method(typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.GetMatchingStack));
        MethodInfo crafting = AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.OnCreatedByCrafting));
        var harmony = new Harmony("ebh-tests-page-index");
        try
        {
            harmony.Patch(cooking, prefix: new HarmonyMethod(typeof(VindheimNutrition.WildcraftProcessing), "WholeMealPrefix"));
            harmony.Patch(cooking, prefix: new HarmonyMethod(typeof(VintageStoryFoodOverhaul.DietaryIntegration.LegacyFoodRemainders), "CookingIngredientPrefix"));
            harmony.Patch(crafting, postfix: new HarmonyMethod(typeof(VindheimNutrition.MushroomProcessing), "Crafted"));
            var review = new Game.PageCodeReview(Identity());
            Assert.False(review.CookingUnknown);
            Assert.False(review.CraftingUnknown);
            Assert.Empty(review.UnreviewedPatches);
            Assert.Equal(PageUnknown.None, UnknownOf(item));
            // Another method of the same class was not read.
            harmony.Patch(cooking, prefix: new HarmonyMethod(typeof(VindheimNutrition.WildcraftProcessing), "SomethingNew"));
            Assert.True(new Game.PageCodeReview(Identity()).CookingUnknown);
        }
        finally
        {
            harmony.UnpatchAll("ebh-tests-page-index");
        }
    }

    [Fact]
    public void PatchesAreReadAgainAsSoonAsTheyChange()
    {
        Assert.True(Game.PagePatchInfo.Remembers);
        MethodInfo method = AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetCrushingProperties));
        Assert.Null(Game.PagePatchInfo.Of(null));
        int before = Game.PagePatchInfo.Of(method)?.Postfixes.Count ?? 0;
        var harmony = new Harmony("ebh-tests-page-index");
        try
        {
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(PageGameTests), nameof(SomePostfix)));
            Assert.Equal(before + 1, Game.PagePatchInfo.Of(method)!.Postfixes.Count);
            Assert.Same(Game.PagePatchInfo.Of(method), Game.PagePatchInfo.Of(method));
        }
        finally
        {
            harmony.UnpatchAll("ebh-tests-page-index");
        }
        Assert.Equal(before, Game.PagePatchInfo.Of(method)?.Postfixes.Count ?? 0);
    }

    [Fact]
    public void OnlyAnotherVersionOfAReviewedModIsSaid()
    {
        Assert.Null(Game.PageReviewedMods.Others([]));
        Assert.Null(Game.PageReviewedMods.Others(Game.PageReviewedMods.Versions.Select(m => ((string?)m.Key, (string?)m.Value)).Append(("game", "1.22.7")).Append((null, null))));
        Assert.Equal("attributerenderinglibrary 3.3.0 (reviewed: 3.2.0), dairyplus ? (reviewed: 2.0.0)",
            Game.PageReviewedMods.Others([("dairyplus", null), ("someothermod", "9.9.9"), ("attributerenderinglibrary", "3.3.0"), ("ltocookingplus", "0.0.10")]));
    }

    /// <summary>
    /// A reviewed patch that changes no fact was read in one version of its mod: facts read with that version are not used with another one.
    /// </summary>
    [Theory]
    [InlineData("VindheimNutrition.MushroomProcessing", "Grinding")]
    [InlineData("AttributeRenderingLibrary.HarmonyPatches.Properties.CollectibleObject_GetGrindingProperties_Patch", "Postfix")]
    public void AnotherVersionOfAModWithAReviewedPatchChangesTheFingerprint(string type, string patch)
    {
        Item item = Known(new Item(), "game:thing");
        ulong without = Hash(item);
        MethodInfo method = AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetGrindingProperties));
        var harmony = new Harmony("ebh-tests-page-index");
        ulong With(Type mod)
        {
            harmony.Patch(method, postfix: new HarmonyMethod(mod, patch));
            try
            {
                Assert.Equal(PageUnknown.None, UnknownOf(item));
                Assert.Equal(Hash(item), Hash(item));
                return Hash(item);
            }
            finally
            {
                harmony.UnpatchAll("ebh-tests-page-index");
            }
        }

        Type one = TestMods.Compile("reviewedmod", type, staticMethod: patch), two = TestMods.Compile("reviewedmod", type, staticMethod: patch);
        ulong first = With(one), second = With(two);
        Assert.Equal(3, new[] { without, first, second }.Distinct().Count());
        Assert.Equal(first, With(one));
    }

    private sealed class ShapeBehavior(CollectibleObject item) : CollectibleBehavior(item), AttributeRenderingLibrary.IShapeTexturesFromAttributes;

    private sealed class PropertiesBehavior(CollectibleObject item) : CollectibleBehavior(item), AttributeRenderingLibrary.IPropertiesSupplier;

    [Fact]
    public void AnItemIsUnknownWhenAModGivesItsPropertiesButNotWhenItGivesItsShape()
    {
        Item plain = Known(new Item(), "game:plain"), shape = Known(new Item(), "game:shape"), properties = Known(new Item(), "game:properties");
        shape.CollectibleBehaviors = new CollectibleBehavior[] { new ShapeBehavior(shape) };
        properties.CollectibleBehaviors = new CollectibleBehavior[] { new PropertiesBehavior(properties) };
        var harmony = new Harmony("ebh-tests-page-index");
        harmony.Patch(AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetGrindingProperties)),
            postfix: new HarmonyMethod(typeof(AttributeRenderingLibrary.HarmonyPatches.Properties.CollectibleObject_GetGrindingProperties_Patch), "Postfix"));
        try
        {
            Assert.Equal(PageUnknown.None, UnknownOf(plain));
            Assert.Equal(PageUnknown.None, UnknownOf(shape));
            Assert.Equal(PageUnknown.Ground, UnknownOf(properties));
        }
        finally
        {
            harmony.UnpatchAll("ebh-tests-page-index");
        }
    }

    [Fact]
    public void PisciculturesReviewedWayToFindABehaviourLeavesItsFishKnown()
    {
        Assert.Equal(PageUnknown.None, UnknownOf(Known(new Pisciculture.ItemPiscicultureCreature(), "game:creature-fish")));
        Assert.Equal(PageUnknown.None, UnknownOf(Known(new Pisciculture.ItemPiscicultureFemale(), "game:fishraw")));
        Assert.NotEqual(PageUnknown.None, UnknownOf(Known(new Pisciculture.ItemPiscicultureNew(), "game:new")));
    }

    [Fact]
    public void AnotherModsOverridesAreUnknown()
    {
        Item item = Known(new UnreviewedItem(), "game:thing");
        var review = new Game.PageCodeReview(Identity());
        Assert.Equal(PageUnknown.Ground | PageUnknown.Equality, (PageUnknown)(uint)review.Review(item, new[] { new ItemStack(item) }, "").Unknown);
        Assert.True(review.EqualityUnknown(item));
        Assert.Equal(2, review.UnreviewedOverrides.Count);
    }

    /// <summary>A patch like a mod's.</summary>
    private static void SomePostfix()
    {
    }

    [Fact]
    public void AnotherModsPatchIsUnknownForEveryItemAndSeenAsAChange()
    {
        Item item = Known(new Item(), "game:thing");
        MethodInfo method = AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetCrushingProperties));
        string before = Game.PageCodeReview.PatchState();
        var harmony = new Harmony("ebh-tests-page-index");
        harmony.Patch(method, postfix: new HarmonyMethod(typeof(PageGameTests), nameof(SomePostfix)));
        try
        {
            var review = new Game.PageCodeReview(Identity());
            Assert.Equal(PageUnknown.Crushed, (PageUnknown)(uint)review.Review(item, new[] { new ItemStack(item) }, "").Unknown);
            Assert.StartsWith("ebh-tests-page-index: ", Assert.Single(review.UnreviewedPatches));
            Assert.NotEqual(before, Game.PageCodeReview.PatchState());
        }
        finally
        {
            harmony.Unpatch(method, HarmonyPatchType.Postfix, "ebh-tests-page-index");
        }
        Assert.Equal(before, Game.PageCodeReview.PatchState());
    }

    // ---------- the reader ----------

    private PageFactsView Read(CollectibleObject collectible)
    {
        var errors = new List<string>();
        var reader = new Game.PageFactReader(capi, (what, ex) => errors.Add(what + ": " + ex));
        var found = new Game.PageFactReader.Collected(0);
        reader.Read(found, new ItemStack(collectible));
        Assert.True(found.Failed == 0, string.Join("\n", errors));
        Game.PageFacts facts = found.ToFacts();
        return new PageFactsView((PageTraits)(uint)facts.Traits, (PageStorage)(uint)facts.Fits, facts.BurnTemperature,
            facts.Outputs.Select(o => (PageRelation)(byte)o.Relation + " " + o.Target).ToArray());
    }

    private sealed record PageFactsView(PageTraits Traits, PageStorage Fits, int Burn, string[] Outputs);

    [Fact]
    public void TheReaderReadsAnItemsProperties()
    {
        Item item = Known(new Item(), "game:thing", "{\"isFlux\":true,\"rackable\":true,\"beehivekiln\":{\"0\":{\"type\":\"block\",\"code\":\"game:brick\"}}}");
        item.CombustibleProps = new CombustibleProperties { BurnTemperature = 800, SmeltedStack = Output("game:ingot-iron") };
        item.GrindingProps = new GrindingProperties { GroundStack = Output("game:flour-rye") };
        item.CrushingProps = new CrushingProperties { CrushedStack = Output("game:crushed") };
        item.TransitionableProps = new[]
        {
            new TransitionableProperties { Type = EnumTransitionType.Perish, TransitionedStack = Output("game:rot") },
            new TransitionableProperties { Type = EnumTransitionType.None, TransitionedStack = Output("game:never") },
        };
        PageFactsView facts = Read(item);
        Assert.Equal(PageTraits.Always, facts.Traits);
        Assert.Equal(PageStorage.ToolRack, facts.Fits);
        Assert.Equal(800, facts.Burn);
        Assert.Equal(new[] { "Smelted i:game:ingot-iron", "KilnFired b:game:brick", "Ground i:game:flour-rye", "Crushed i:game:crushed", "Transitioned i:game:rot" },
            facts.Outputs);
    }

    [Fact]
    public void AFluxIsFoundByTheNameOfItsTag()
    {
        Item item = Known(new Item(), "game:thing");
        Assert.Equal(PageTraits.None, Read(item).Traits);
        item.Tags = TagsOf(capi.CollectibleTagRegistry, "flux");
        Assert.Equal(PageTraits.Always, Read(item).Traits);
    }

    [Fact]
    public void ABlocksDropsAreRead()
    {
        Block block = Known(new Block(), "game:rock");
        block.Drops = new[] { new BlockDropItemStack { Type = EnumItemClass.Item, Code = new AssetLocation("game:stone"), ResolvedItemstack = new ItemStack(Known(new Item(), "game:stone")) } };
        Assert.Contains("Drops i:game:stone", Read(block).Outputs);
    }
}
