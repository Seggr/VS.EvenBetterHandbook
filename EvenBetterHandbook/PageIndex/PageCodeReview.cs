using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Runtime;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;
using Vintagestory.GameContent;
using Builder = Vintagestory.GameContent.CollectibleBehaviorHandbookTextAndExtraInfo;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What the review of one item's code found.</summary>
/// <param name="Unknown">What code nobody reviewed decides about it.</param>
/// <param name="Codes">Other mods' reviewed patches that decide something about it (sorted): part of its fingerprint.</param>
/// <param name="Reviewed">Every reviewed patch on the methods its facts come from (sorted): part of its fingerprint too. That a patch decides
/// nothing about an item was read in one version of its mod; with another version the item is asked again.</param>
internal readonly record struct PageReviewResult(PageUnknown Unknown, IReadOnlyCollection<string> Codes, IReadOnlyCollection<string> Reviewed);

/// <summary>
/// Decides what the page index may believe about an item (DES-0005 section 3 "Unknown facts"). A fact is known when the game's own code gives
/// it, or other mods' code that was read and found to give the same answer every time: overrides and Harmony patches are looked up by name
/// in the lists below. Everything else is unknown, which costs time and never content. Used by one thread at a time (it memoizes).
/// </summary>
internal sealed class PageCodeReview
{
    /// <summary>What a reviewed patch depends on.</summary>
    private enum Effect
    {
        /// <summary>It changes nothing the index asks for.</summary>
        None,

        /// <summary>It acts on items with AttributeRenderingLibrary's behaviours or attributes only.</summary>
        AttributeRendering,

        /// <summary>It acts on stacks with VintageStoryFoodOverhaul's attribute for dry aged meat only.</summary>
        DryAged,
    }

    private const string DryAgedAttribute = "vsfoDryAged";
    private const string AttributeRenderingAssembly = "AttributeRenderingLibrary";

    /// <summary>
    /// Reviewed patches on the methods the facts come from: <c>type.method</c> of the patch, or <c>type.*</c>. Read in
    /// the versions in <see cref="PageReviewedMods"/>.
    /// </summary>
    private static readonly Dictionary<string, Effect> ReviewedPatches = new(StringComparer.Ordinal)
    {
        ["AttributeRenderingLibrary.HarmonyPatches.AttributeRedirectionPatch.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Handbook.Block_GetDropsForHandbook_Patch.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Properties.CollectibleObject_GetCombustibleProperties_Patch.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Properties.CollectibleObject_GetCrushingProperties_Patch.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Properties.CollectibleObject_GetGrindingProperties_Patch.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Properties.CollectibleObject_GetTransitionableProperties_Patch.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Properties.CollectibleObject_GetTags_Patch.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Properties.CollectibleObject_GetTool_Patch.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Properties.DistillationProperties_Patches.*"] = Effect.AttributeRendering,
        ["AttributeRenderingLibrary.HarmonyPatches.Properties.JuiceableProperties_Patches.*"] = Effect.AttributeRendering,
        // They change the attributes of what comes out, or how long it takes, never which item comes out.
        ["VindheimNutrition.MushroomProcessing.Combustible"] = Effect.None,
        ["VindheimNutrition.MushroomProcessing.Grinding"] = Effect.None,
        ["VintageStoryFoodOverhaul.Rustic.DryAging.Preserve"] = Effect.None,
        // It lets the comparison of two chains or scales, still of the same item, leave out more attributes.
        ["CombatOverhaul.Integration.ChainQuenchStackMatchPatch.Prefix"] = Effect.None,
        // The game's own test of a cooking ingredient, leaving out two more attributes: the same items fit.
        ["ACulinaryArtillery.CookingRecipeIngredientPatcher.IgnoreMadeWithAndExpandedSats"] = Effect.None,
        ["VintageStoryFoodOverhaul.Rustic.SeasoningFinish.CookedResult"] = Effect.DryAged,
        // On what comes out of a recipe: they work from the stacks, the recipe and OverhaulLib's settings only.
        ["CombatOverhaul.Integration.CraftedArmorQuenchStatePatch.Postfix"] = Effect.None,
        ["CombatOverhaul.Integration.SplitMaterialWeaponCraftingPatch.Postfix"] = Effect.None,
        // They change what comes out of recipes that make some items only: see ChangesOutput.
        ["VindheimNutrition.MushroomProcessing.Crafted"] = Effect.None,
        ["VintageStoryFoodOverhaul.Bacon.BaconProcessing.CraftAfter"] = Effect.None,
        ["VintageStoryFoodOverhaul.Compatibility.TrimmingAggregationAge.AfterGenerateOutput"] = Effect.None,
        ["VintageStoryFoodOverhaul.Rustic.FeastKitchen.PreserveBottledDrink"] = Effect.None,
        ["VintageStoryFoodOverhaul.Rustic.FlowerGarnish.Stamp"] = Effect.None,
        ["VintageStoryFoodOverhaul.Rustic.SeasoningFinish.StampNativeOutput"] = Effect.None,
        ["VintageStoryFoodOverhaul.RusticIntegration.StewMeatCompatibility.CraftingPostfix"] = Effect.None,
        // On the test of a cooking ingredient. The first two only turn items down; the third asks the game's test again for the same item
        // without three attributes. No other item fits because of them.
        ["VindheimNutrition.WildcraftProcessing.WholeMealPrefix"] = Effect.None,
        ["VintageStoryFoodOverhaul.DietaryIntegration.LegacyFoodRemainders.CookingIngredientPrefix"] = Effect.None,
        ["VintageStoryFoodOverhaul.Rustic.CookingInputCompatibility.MatchHarvestedIngredient"] = Effect.None,
        // On what a broken block drops. The first two do something while an animal is cut up only; the third lets grass drop nothing.
        ["VintageStoryFoodOverhaul.Fauna.SinewHarvestCompatibility.ApplyFieldCondition"] = Effect.None,
        ["VintageStoryFoodOverhaul.VanillaHides.VanillaHideCompatibility.GeneratedStack"] = Effect.None,
        ["LTOFarmingPlus.LTOGrassSuppressVanillaDrop.Suppress"] = Effect.None,
    };

    /// <summary>
    /// The items whose stacks VintageStoryFoodOverhaul (0.4.34) may change when a recipe makes them: it writes what they were made from into
    /// their attributes. Nothing is remembered of recipes that make them, with that mod or without. Its two recipes that finish any dish
    /// (<c>season-prepared-food</c>, <c>garnish-prepared-food</c>) exist in the crafting grid only, never among the game's recipes.
    /// </summary>
    internal static bool ChangesOutput(AssetLocation code)
    {
        string path = code.Path;
        bool Starts(params string[] starts) => Array.Exists(starts, s => path.StartsWith(s, StringComparison.Ordinal));
        return code.Domain switch
        {
            "aldiclasses" or "pemmican" or "baconbaconbacon" => true,
            "deartibusrusticis" when Starts("blend-simple", "seasonedsausage-") => true,
            "vsfoodoverhaul" when Starts("stewmeat-") => true,
            "game" when Starts("claybottle", "clayflask") || (path.EndsWith("-raw", StringComparison.Ordinal) && Starts("redmeat-", "bushmeat-", "poultry-", "fish-")) => true,
            _ => path.Split('-').Contains("seasoned"),
        };
    }

    /// <summary>
    /// Reviewed overrides of other mods: <c>declaring type::method</c>. The comparisons still need the same item; the drops are the block
    /// itself, nothing, or fixed by the stack's attributes.
    /// </summary>
    private static readonly HashSet<string> ReviewedOverrides = new(StringComparer.Ordinal)
    {
        "LTOFarmingPlus.ItemLTODirtyTurnip::Equals",
        "LTOFarmingPlus.ItemLTODryGrass::Equals",
        "LTOFarmingPlus.ItemLTODryFlax::Equals",
        "LTOFarmingPlus.ItemLTORehydratedFlaxNoCereal::Equals",
        "LTOFarmingPlus.ItemLTOFreshGrass::Equals",
        "ACulinaryArtillery.ItemExpandedRawFood::Satisfies",
        "CombatOverhaul.Implementations.HandbookAntlerMount::Satisfies",
        "CombatOverhaul.Implementations.MeleeWeapon::Satisfies",
        "CombatOverhaul.Implementations.VanillaShield::Satisfies",
        "CombatOverhaul.Implementations.TextureAttributedItem::Satisfies",
        "PrimitiveSurvival.ModSystem.BlockFuse::GetDropsForHandbook",
        "PrimitiveSurvival.ModSystem.BlockStakeInWater::GetDropsForHandbook",
        "PrimitiveSurvival.ModSystem.BlockTreeHollowPlaced::GetDropsForHandbook",
        "ArtOfCooking.Blocks.BlockDoughForm::GetDropsForHandbook",
        // They let the handbook find a behaviour derived from the game's, and pass everything else on.
        "Pisciculture.ItemPiscicultureCreature::GetBehavior",
        "Pisciculture.ItemPiscicultureFemale::GetBehavior",
    };

    /// <summary>
    /// The game's own overrides of <c>GetDropsForHandbook</c> that give a fixed answer (VS 1.22.7, read one by one): the block itself,
    /// nothing, or something decided by its assets and the stack. Of the others <see cref="PageRolledDrops"/> knows what may come out, or they
    /// look at the player's position (tool molds, traps) and are on every page anyway. One no list knows, after a game update, is unknown.
    /// </summary>
    private static readonly HashSet<string> FixedDrops = new(StringComparer.Ordinal)
    {
        "BlockChute", "BlockClutter", "BlockCrate", "BlockFence", "BlockLantern", "BlockMushroom", "BlockSlab", "BlockStairs", "BlockMeal",
        "BlockGenericTypedContainer", "BlockClayForm", "BlockCoalPile", "BlockKnappingSurface", "BlockFirewoodPile", "BlockIngotPile",
        "BlockPeatPile", "BlockPlankPile", "BlockPlatePile", "BlockIngotMold", "BlockReeds", "BlockRockTyped", "BlockShapeMaterialFromAttributes",
        "BlockLootVessel", "BlockFruitTreeBranch",
        // Broken as if it stood at the player's feet, but another of its variants or nothing comes out whatever is there.
        "BlockBed", "BlockFenceGate", "BlockFenceGateRoughHewn", "BlockGroundAndSideAttachable", "BlockHangingLichen", "BlockSimpleCoating",
        "BlockTroughDoubleBlock", "BlockVines",
    };

    /// <summary>The game's other overrides (VS 1.22.7): they compare the contents of containers on top of the same item.</summary>
    private static readonly HashSet<string> GameOverrides = new(StringComparer.Ordinal) { "BlockContainer::Equals", "BlockMicroBlock::Equals" };

    /// <summary>Reviewed transpilers and prefixes on the "Created by" section: they do not change which recipes it lists, apart from
    /// OverhaulLib's, which the index knows about (<see cref="PageGroupedItems"/>).</summary>
    private static readonly HashSet<string> ReviewedCreatedBy = new(StringComparer.Ordinal)
    {
        "AttributeRenderingLibrary.HarmonyPatches.AttributeRedirectionPatch.*",
        "LTOCookingPlus.HandbookGrindFix.Transpiler",
        PageGroupedItems.Transpiler,
    };

    private static readonly HashSet<string> GameAssemblies = new(StringComparer.Ordinal)
    {
        "VintagestoryAPI", "VintagestoryLib", "VSEssentials", "VSSurvivalMod", "VSCreativeMod",
    };

    /// <summary>The virtual methods the facts come from.</summary>
    private static readonly (MethodInfo? Base, PageUnknown Fact)[] Virtuals =
    {
        (AccessTools.Method(typeof(Block), nameof(Block.GetDropsForHandbook)), PageUnknown.Drops),
        (AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetCombustibleProperties)), PageUnknown.Smelted),
        (AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetGrindingProperties)), PageUnknown.Ground),
        (AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetCrushingProperties)), PageUnknown.Crushed),
        (AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetTransitionableProperties)), PageUnknown.Transitioned),
        (AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetTags)), PageUnknown.Tags),
        (AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.GetTool)), PageUnknown.Tool),
        (AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.Equals), new[] { typeof(ItemStack), typeof(ItemStack), typeof(string[]) }), PageUnknown.Equality),
        (AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.Satisfies)), PageUnknown.Equality),
    };

    /// <summary>What the game's overrides of <c>GetDropsForHandbook</c> hand on to.</summary>
    private static readonly MethodInfo?[] Breaking =
    {
        AccessTools.Method(typeof(Block), nameof(Block.GetDrops)),
        AccessTools.Method(typeof(Block), nameof(Block.OnPickBlock)),
        AccessTools.Method(typeof(Block), "GetHandbookDropsFromBreakDrops"),
    };

    /// <summary>What turns an entry of <see cref="Block.Drops"/> into a stack.</summary>
    private static readonly MethodInfo?[] Rolling =
    {
        AccessTools.Method(typeof(BlockDropItemStack), nameof(BlockDropItemStack.GetNextItemStack)),
        AccessTools.Method(typeof(BlockDropItemStack), nameof(BlockDropItemStack.ToRandomItemstackForPlayer)),
    };

    private static readonly MethodInfo? Juice = AccessTools.Method(typeof(Builder), "getjuiceableProps");
    private static readonly MethodInfo? Distillation = AccessTools.Method(typeof(Builder), "getDistillationProps");
    private static readonly MethodInfo? CreatedBy = AccessTools.Method(typeof(Builder), "addCreatedByInfo");

    /// <summary>The methods every item is asked with.</summary>
    private static readonly (MethodInfo? Method, PageUnknown Fact)[] Helpers =
    {
        (AccessTools.PropertyGetter(typeof(ItemStack), nameof(ItemStack.ItemAttributes)), PageUnknown.Role),
        (AccessTools.Method(typeof(ItemStack), nameof(ItemStack.Equals), new[] { typeof(IWorldAccessor), typeof(ItemStack), typeof(string[]) }), PageUnknown.Equality),
        (AccessTools.Method(typeof(ItemStack), nameof(ItemStack.Satisfies)), PageUnknown.Equality),
        (AccessTools.Method(typeof(BlockEntityShelf), nameof(BlockEntityShelf.GetShelvableLayout)), PageUnknown.Shelf),
        (AccessTools.Method(typeof(BlockBehaviorDisplay), nameof(BlockBehaviorDisplay.GetDisplayableAttributes)), PageUnknown.Display),
        (AccessTools.Method(typeof(BlockLiquidContainerBase), nameof(BlockLiquidContainerBase.GetContainableProps)), PageUnknown.Liquid),
        (Juice, PageUnknown.Juiced),
        (Distillation, PageUnknown.Distilled),
    };

    /// <summary>What decides which items fit an ingredient. The code match is asked with codes only: its patches go into the key.</summary>
    private static readonly MethodInfo?[] Matching =
    {
        AccessTools.Method(typeof(CraftingRecipeIngredient), nameof(CraftingRecipeIngredient.SatisfiesAsIngredient)),
        AccessTools.Method(typeof(CraftingRecipeIngredient), nameof(CraftingRecipeIngredient.CheckTags), new[] { typeof(ItemStack), typeof(CollectibleObject) }),
        AccessTools.Method(typeof(CraftingRecipeIngredient), nameof(CraftingRecipeIngredient.CheckTags),
            new[] { typeof(ComplexTagCondition<TagSet>), typeof(ItemStack), typeof(CollectibleObject) }),
    };

    /// <summary>What decides which stacks fit an ingredient of a meal or pie, besides comparing stacks.</summary>
    private static readonly MethodInfo?[] Cooking =
    {
        AccessTools.Method(typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.GetMatchingStack)),
        AccessTools.Method(typeof(RegistryObject), nameof(RegistryObject.WildCardMatch), new[] { typeof(AssetLocation) }),
        AccessTools.Method(typeof(WildcardUtil), nameof(WildcardUtil.Match), new[] { typeof(AssetLocation), typeof(AssetLocation) }),
    };

    /// <summary>What a grid recipe makes its output with.</summary>
    private static readonly MethodInfo?[] Crafting =
    {
        AccessTools.Method(typeof(RecipeBase), nameof(RecipeBase.GenerateOutputStack)),
        AccessTools.Method(typeof(CollectibleObject), nameof(CollectibleObject.OnCreatedByCrafting)),
        AccessTools.Method(typeof(CollectibleBehavior), nameof(CollectibleBehavior.OnCreatedByCrafting)),
    };

    /// <summary>
    /// The classes whose <c>OnCreatedByCrafting</c> leaves a declared output alone in the handbook (VS 1.22.7 and the mods in
    /// <see cref="ReviewedPatches"/>), or whose effect <see cref="PageOutputs"/> looks for itself (buffs). The others make stacks of their own.
    /// </summary>
    private static readonly HashSet<string> PlainCrafting = new(StringComparer.Ordinal)
    {
        "Vintagestory.API.Common.CollectibleObject", "Vintagestory.API.Common.Block", "Vintagestory.API.Common.CollectibleBehavior",
        "Vintagestory.API.Common.BlockBehavior", "Vintagestory.GameContent.CollectibleBehaviorWearable",
        "Vintagestory.GameContent.CollectibleBehaviorBuffable", "AttributeRenderingLibrary.CollectibleBehaviorWearable",
    };

    /// <summary>All of the above that every item's facts depend on.</summary>
    private static readonly MethodInfo[] Watched = Virtuals.Select(v => v.Base).Concat(Helpers.Select(h => h.Method)).Concat(Matching).Concat(Cooking)
        .Concat(Crafting).Concat(Rolling).Append(CreatedBy).OfType<MethodInfo>().ToArray();

    private static readonly HashSet<MethodBase> WatchedMethods = new(Watched);

    /// <summary>Whether a patch on <paramref name="method"/> matters to the index.</summary>
    public static bool Watches(MethodBase method) => WatchedMethods.Contains(method);

    private sealed record Scoped(Effect Effect, PageUnknown Fact, string Code);

    private sealed record TypeReview(PageUnknown Unknown, List<Scoped> Patches, List<string> Overrides, IReadOnlyCollection<string> Reviewed);

    private readonly HandbookCodeIdentity codes;
    private readonly Dictionary<Type, TypeReview> types = new();
    private readonly Dictionary<Type, (bool Known, List<Scoped> Patches)> dressTypes = new();
    private readonly Dictionary<Type, bool> plainCrafting = new();
    private readonly Dictionary<MethodInfo, string> overridePatches = new();
    private readonly List<Scoped> helperPatches = new();
    private readonly List<Scoped> rollingPatches = new();
    private readonly PageUnknown helperUnknown;
    private readonly bool juiceUnknown;
    private readonly bool distillationUnknown;
    private readonly bool rollingUnknown;
    private readonly SortedSet<string> unreviewedPatches = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, PageUnknown> unreviewedOverrides = new(StringComparer.Ordinal);

    /// <summary>Throws when this game version does not have the methods this class knows.</summary>
    public PageCodeReview(HandbookCodeIdentity codes)
    {
        this.codes = codes;
        if (Virtuals.Any(v => v.Base is null) || Helpers.Any(h => h.Method is null) || Matching.Any(m => m is null) || Cooking.Any(m => m is null)
            || Crafting.Any(m => m is null) || Breaking.Any(m => m is null) || Rolling.Any(m => m is null) || CreatedBy is null)
        {
            throw new InvalidOperationException("the game's handbook is not the known one (methods the page index asks are missing)");
        }
        foreach ((MethodInfo? method, PageUnknown fact) in Helpers)
        {
            PageUnknown unknown = Patches(method!, fact, helperPatches);
            // These two only act on items with the attribute they read.
            juiceUnknown |= (unknown & PageUnknown.Juiced) != 0;
            distillationUnknown |= (unknown & PageUnknown.Distilled) != 0;
            helperUnknown |= unknown & ~(PageUnknown.Juiced | PageUnknown.Distilled);
        }
        MatchingUnknown = Matching.Count(m => Patches(m!, PageUnknown.Tags, new List<Scoped>()) != 0) > 0;
        CookingUnknown = Cooking.Count(m => Patches(m!, PageUnknown.Tags, new List<Scoped>()) != 0) > 0;
        CraftingUnknown = Crafting.Count(m => Patches(m!, PageUnknown.Tags, new List<Scoped>()) != 0) > 0;
        rollingUnknown = Rolling.Count(m => Patches(m!, PageUnknown.Drops, rollingPatches) != 0) > 0;
        CreatedByUnknown = PagePatchInfo.Of(CreatedBy!) is { } info
            && info.Transpilers.Concat(info.Prefixes).Concat(info.InnerPrefixes).Concat(info.InnerPostfixes).Where(IsForeign).Where(p => !ReviewedCreatedBy.Contains(NameOf(p)) && !ReviewedCreatedBy.Contains(TypeOf(p) + ".*"))
                .Select(p => Note(p, CreatedBy!)).ToList().Count > 0;
    }

    /// <summary>Whether another mod changed how ingredients are matched, in a way nobody reviewed.</summary>
    public bool MatchingUnknown { get; }

    /// <summary>Whether another mod changed which stacks fit an ingredient of a meal or pie, in a way nobody reviewed.</summary>
    public bool CookingUnknown { get; }

    /// <summary>Whether another mod changed what recipes make, in a way nobody reviewed.</summary>
    public bool CraftingUnknown { get; }

    /// <summary>Whether another mod rewrote "Created by", in a way nobody reviewed.</summary>
    public bool CreatedByUnknown { get; }

    /// <summary>Every patch met that nobody reviewed: <c>mod's Harmony id: patch on method</c>.</summary>
    public IReadOnlyCollection<string> UnreviewedPatches => unreviewedPatches;

    /// <summary>Every override met that nobody reviewed, and what is unknown because of it.</summary>
    public IReadOnlyDictionary<string, PageUnknown> UnreviewedOverrides => unreviewedOverrides;

    public static bool IsGame(Assembly assembly) => GameAssemblies.Contains(assembly.GetName().Name ?? "");

    /// <summary>The hash part for the code that decides what fits an ingredient: the patches on the game's matching, by identity.</summary>
    public List<string> MatchingCodes()
    {
        var list = new List<string>();
        foreach (MethodBase method in Harmony.GetAllPatchedMethods())
        {
            if (method.DeclaringType == typeof(WildcardUtil) || method.DeclaringType == typeof(CraftingRecipeIngredient)
                || (method.Name is "CheckTags" or "GetTags" or "Matches" && method.DeclaringType is { } type && IsGame(type.Assembly)))
            {
                list.AddRange(codes.Patches(method).Select(code => method.DeclaringType!.FullName + "." + method.Name + "@" + code));
            }
        }
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>
    /// The overrides of those methods that the items' classes have, each with other mods' patches on it when it was read (see
    /// <see cref="PatchState"/>). Complete when every item was reviewed.
    /// </summary>
    public IReadOnlyDictionary<MethodInfo, string> OverridePatches => overridePatches;

    /// <summary>Whether nobody patched one of these overrides since. Main thread.</summary>
    public static bool AreCurrent(IReadOnlyDictionary<MethodInfo, string> overridePatches)
    {
        foreach ((MethodInfo method, string then) in overridePatches)
        {
            if (!string.Equals(PatchState(new[] { method }), then, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Every other mod's patch on the methods the facts come from, as one text: when it changed while the index was made, a mod patched late
    /// and the index is not to be believed. For the overrides of these methods see <see cref="OverridePatches"/>.
    /// </summary>
    public static string PatchState() => PatchState(Watched);

    private static string PatchState(IEnumerable<MethodInfo> methods)
    {
        List<string>? list = null;
        foreach (MethodInfo method in methods)
        {
            if (PagePatchInfo.Of(method) is { } info)
            {
                (list ??= new List<string>()).AddRange(All(info).Where(IsForeign).Select(p => method.Name + "@" + p.owner + ":" + NameOf(p)));
            }
        }
        list?.Sort(StringComparer.Ordinal);
        return list is null ? "" : string.Join("\n", list);
    }

    /// <summary>Notes an override before its patches are read, so one that comes in between is noticed.</summary>
    private void Watch(MethodInfo method) => overridePatches.TryAdd(method, PatchState(new[] { method }));

    /// <summary>What is known about <paramref name="collectible"/>, whose handbook stacks are <paramref name="stacks"/>.</summary>
    /// <param name="text">The item's JSON (attributes and the properties of its behaviours).</param>
    public PageReviewResult Review(CollectibleObject collectible, IReadOnlyList<ItemStack> stacks, string text)
    {
        TypeReview type = OfType(collectible.GetType());
        PageUnknown unknown = type.Unknown | helperUnknown;
        if (juiceUnknown && text.Contains("juiceableProperties", StringComparison.OrdinalIgnoreCase))
        {
            unknown |= PageUnknown.Juiced;
        }
        if (distillationUnknown && text.Contains("distillationProps", StringComparison.OrdinalIgnoreCase))
        {
            unknown |= PageUnknown.Distilled;
        }
        if (juiceUnknown && collectible is BlockFruitPress)
        {
            // Its page lists whatever that code says it takes, whether the item says so itself or not.
            unknown |= PageUnknown.Role;
        }
        if ((collectible as Block)?.Drops?.Any(d => d?.ResolvedItemstack?.Collectible is IResolvableCollectible random && !IsGame(random.GetType().Assembly)) == true)
        {
            // What a random item can become is asked from its own class.
            unknown |= PageUnknown.Drops;
        }
        IReadOnlyCollection<string> reviewed = type.Reviewed;
        if ((unknown & PageUnknown.Drops) == 0 && collectible is Block block && PageRolledDrops.ClassOf(block) is { } rolled)
        {
            reviewed = CodesOf(reviewed, rollingPatches);
            if (rollingUnknown || !PageRolledDrops.IsComplete(block, rolled))
            {
                unknown |= PageUnknown.Drops;
            }
        }
        SortedSet<string>? used = null;
        bool? rendering = null;
        object? supplier = null;
        foreach (Scoped patch in type.Patches.Concat(helperPatches))
        {
            if (patch.Effect == Effect.AttributeRendering)
            {
                supplier ??= Supplier(collectible);
                rendering ??= supplier is not null || text.Contains("ARL_attributes", StringComparison.OrdinalIgnoreCase);
                if (rendering == true)
                {
                    (used ??= new SortedSet<string>(StringComparer.Ordinal)).Add(patch.Code);
                    // Another mod's own supplier gives the properties: nobody read it.
                    unknown |= supplier is null || IsAttributeRendering(supplier.GetType()) ? 0 : patch.Fact;
                }
            }
            else if (patch.Effect == Effect.DryAged && stacks.Any(s => s.Attributes?.HasAttribute(DryAgedAttribute) == true))
            {
                (used ??= new SortedSet<string>(StringComparer.Ordinal)).Add(patch.Code);
            }
        }
        // Tags that differ per stack: the index looks at items.
        if ((rendering == true || type.Overrides.Count > 0)
            && (text.Contains("tagsByType", StringComparison.OrdinalIgnoreCase) || text.Contains("tagsCombineByType", StringComparison.OrdinalIgnoreCase)))
        {
            unknown |= PageUnknown.Tags;
        }
        if (collectible.GetCollectibleInterface<IWearableStatsSupplier>() is { } wearable)
        {
            (bool known, List<Scoped> patches) = DressType(wearable.GetType());
            reviewed = CodesOf(reviewed, patches);
            unknown |= known ? 0 : PageUnknown.Dress;
        }
        return new PageReviewResult(unknown, used ?? (IReadOnlyCollection<string>)Array.Empty<string>(), reviewed);
    }

    /// <summary><paramref name="codes"/> and those of <paramref name="patches"/>, sorted, each once.</summary>
    private static IReadOnlyCollection<string> CodesOf(IReadOnlyCollection<string> codes, IReadOnlyCollection<Scoped> patches)
        => patches.Count == 0 ? codes : new SortedSet<string>(codes.Concat(patches.Select(p => p.Code)), StringComparer.Ordinal);

    /// <summary>Whether <paramref name="collectible"/> compares stacks with code nobody reviewed.</summary>
    public bool EqualityUnknown(CollectibleObject collectible) => ((OfType(collectible.GetType()).Unknown | helperUnknown) & PageUnknown.Equality) != 0;

    /// <summary>
    /// Whether a recipe's output of this item comes out as the recipe declares it, or changed by nothing but the recipe and settings: then a
    /// recipe that made the declared stack once makes it every time.
    /// </summary>
    public bool CraftsPlainly(CollectibleObject collectible)
        => !CraftingUnknown && !ChangesOutput(collectible.Code) && CraftsPlainly(collectible.GetType())
            && (collectible.CollectibleBehaviors ?? Array.Empty<CollectibleBehavior>()).Concat((collectible as Block)?.BlockBehaviors ?? Array.Empty<BlockBehavior>())
                .All(b => b is not null && CraftsPlainly(b.GetType()));

    private bool CraftsPlainly(Type type)
    {
        if (!plainCrafting.TryGetValue(type, out bool plain))
        {
            plain = true;
            for (Type? t = type; t is not null && plain; t = t.BaseType)
            {
                foreach (MethodInfo own in t.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                             .Where(m => m.Name == nameof(CollectibleObject.OnCreatedByCrafting)))
                {
                    if (!PlainCrafting.Contains(t.FullName ?? ""))
                    {
                        plain = false;
                        break;
                    }
                    Watch(own);
                    plain &= Patches(own, PageUnknown.Tags, new List<Scoped>()) == 0;
                }
            }
            plainCrafting[type] = plain;
        }
        return plain;
    }

    /// <summary>The hash part for the code that makes outputs and tells them apart: other mods' patches on it, by identity.</summary>
    public List<string> OutputCodes()
    {
        List<string> list = MatchingCodes();
        foreach (MethodInfo method in Crafting.Concat(Helpers.Select(h => h.Method)).Concat(Virtuals.Select(v => v.Base))
                     .Append(AccessTools.Method(typeof(Builder), "addIngredientForInfo")).OfType<MethodInfo>())
        {
            list.AddRange(codes.Patches(method).Select(code => method.DeclaringType!.FullName + "." + method.Name + "@" + code));
        }
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private TypeReview OfType(Type type)
    {
        if (types.TryGetValue(type, out TypeReview? known))
        {
            return known;
        }
        PageUnknown unknown = PageUnknown.None;
        var patches = new List<Scoped>();
        var overrides = new List<string>();
        foreach ((MethodInfo? method, PageUnknown fact) in Virtuals)
        {
            if (!method!.DeclaringType!.IsAssignableFrom(type))
            {
                continue;
            }
            Type[] parameters = method.GetParameters().Select(p => p.ParameterType).ToArray();
            // Every override down to the game's base method: one may call the next.
            for (Type? t = type; t is not null && method.DeclaringType.IsAssignableFrom(t); t = t.BaseType)
            {
                MethodInfo? own = t.GetMethod(method.Name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, parameters);
                if (own is null)
                {
                    continue;
                }
                if (t != method.DeclaringType && !OverrideKnown(t, own, fact))
                {
                    unknown |= fact;
                    string name = t.FullName + "::" + own.Name;
                    unreviewedOverrides[name] = unreviewedOverrides.GetValueOrDefault(name) | fact;
                }
                if (IsAttributeRendering(t))
                {
                    overrides.Add(own.Name);
                }
                if (t != method.DeclaringType)
                {
                    Watch(own);
                }
                unknown |= Patches(own, fact, patches);
            }
        }
        if (typeof(Block).IsAssignableFrom(type) && !BreaksAsReviewed(type, patches))
        {
            unknown |= PageUnknown.Drops;
        }
        for (Type? t = type; t is not null && !IsGame(t.Assembly); t = t.BaseType)
        {
            foreach (MethodInfo own in t.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (own.IsVirtual && own.GetBaseDefinition() != own && own.Name is "GetCollectibleInterface" or "GetBehavior" or "HasBehavior"
                    && !ReviewedOverrides.Contains(t.FullName + "::" + own.Name))
                {
                    unknown |= PageUnknown.Role;
                    unreviewedOverrides[t.FullName + "::" + own.Name] = PageUnknown.Role;
                }
            }
        }
        return types[type] = new TypeReview(unknown, patches, overrides, CodesOf(CodesOf(Array.Empty<string>(), helperPatches), patches));
    }

    private static bool OverrideKnown(Type type, MethodInfo method, PageUnknown fact)
    {
        if (IsGame(type.Assembly))
        {
            return fact == PageUnknown.Drops ? FixedDrops.Contains(type.Name) || PageRolledDrops.Knows(type) : GameOverrides.Contains(type.Name + "::" + method.Name);
        }
        return IsAttributeRendering(type) || ReviewedOverrides.Contains(type.FullName + "::" + method.Name);
    }

    /// <summary>
    /// Whether the blocks the game's reviewed overrides of <c>GetDropsForHandbook</c> break are broken by the game's code too: another mod's
    /// class may inherit the one and override the other.
    /// </summary>
    private bool BreaksAsReviewed(Type type, List<Scoped> scoped)
    {
        // The game's base method does not break anything; what another mod's does was read with it.
        if (AccessTools.Method(type, nameof(Block.GetDropsForHandbook))?.DeclaringType is not { } asked || asked == typeof(Block) || !IsGame(asked.Assembly))
        {
            return true;
        }
        bool known = true;
        foreach (MethodInfo breaking in Breaking.OfType<MethodInfo>())
        {
            Type[] parameters = breaking.GetParameters().Select(p => p.ParameterType).ToArray();
            for (Type? t = type; t is not null && typeof(Block).IsAssignableFrom(t); t = t.BaseType)
            {
                if (t.GetMethod(breaking.Name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, parameters) is not { } own)
                {
                    continue;
                }
                string name = t.FullName + "::" + own.Name;
                if (!IsGame(t.Assembly) && !ReviewedOverrides.Contains(name))
                {
                    unreviewedOverrides[name] = PageUnknown.Drops;
                    known = false;
                }
                Watch(own);
                known &= Patches(own, PageUnknown.Drops, scoped) == PageUnknown.None;
            }
        }
        return known;
    }

    /// <summary>Whether what <paramref name="type"/> says it is worn as is known, and the reviewed patches there.</summary>
    private (bool Known, List<Scoped> Patches) DressType(Type type)
    {
        if (!dressTypes.TryGetValue(type, out (bool Known, List<Scoped> Patches) dress))
        {
            var patches = new List<Scoped>();
            MethodInfo? method = AccessTools.Method(type, nameof(IWearableStatsSupplier.GetDressType));
            if (method is not null)
            {
                Watch(method);
            }
            bool known = method?.DeclaringType is { } declaring && IsGame(declaring.Assembly) && Patches(method, PageUnknown.Dress, patches) == 0;
            if (!known)
            {
                unreviewedOverrides[(method?.DeclaringType ?? type).FullName + "::" + nameof(IWearableStatsSupplier.GetDressType)] = PageUnknown.Dress;
            }
            dressTypes[type] = dress = (known, patches);
        }
        return dress;
    }

    /// <summary>Sorts the other mods' patches on <paramref name="method"/>: reviewed ones into <paramref name="scoped"/>; returns <paramref name="fact"/> when there is any other.</summary>
    private PageUnknown Patches(MethodInfo method, PageUnknown fact, List<Scoped> scoped)
    {
        if (PagePatchInfo.Of(method) is not { } info)
        {
            return PageUnknown.None;
        }
        PageUnknown unknown = PageUnknown.None;
        foreach (Patch patch in All(info).Where(IsForeign))
        {
            if (!ReviewedPatches.TryGetValue(NameOf(patch), out Effect effect) && !ReviewedPatches.TryGetValue(TypeOf(patch) + ".*", out effect))
            {
                Note(patch, method);
                unknown |= fact;
            }
            else
            {
                scoped.Add(new Scoped(effect, fact, method.Name + "@" + NameOf(patch) + "@" + codes.Of(patch.PatchMethod.DeclaringType!.Assembly)));
            }
        }
        return unknown;
    }

    private bool Note(Patch patch, MethodInfo method)
        => unreviewedPatches.Add((patch.owner ?? "?") + ": " + NameOf(patch) + " on " + method.DeclaringType?.Name + "." + method.Name);

    internal static IEnumerable<Patch> All(Patches info) => info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)
        .Concat(info.InnerPrefixes).Concat(info.InnerPostfixes);

    internal static bool IsForeign(Patch patch) => !string.Equals(patch.owner, EvenBetterHandbookModSystem.HarmonyId, StringComparison.Ordinal);

    internal static string NameOf(Patch patch) => TypeOf(patch) + "." + patch.PatchMethod?.Name;

    /// <summary>The full name of the patch's class; with its assembly when it has no namespace (such names are not unique).</summary>
    internal static string TypeOf(Patch patch)
        => patch.PatchMethod?.DeclaringType is not { } type ? "?"
            : string.IsNullOrEmpty(type.Namespace) ? type.Assembly.GetName().Name + "!" + type.FullName
            : type.FullName ?? type.Name;

    /// <summary>The interfaces AttributeRenderingLibrary's patches ask an item for (3.2.0). Its others are about shapes and textures.</summary>
    private static readonly HashSet<string> SupplierInterfaces = new(StringComparer.Ordinal)
    {
        "AttributeRenderingLibrary.IPropertiesSupplier", "AttributeRenderingLibrary.ICollectiblePropertiesSupplier",
        "AttributeRenderingLibrary.IBlockPropertiesSupplier", "AttributeRenderingLibrary.IBlockShapeTexturesFromAttributes",
    };

    /// <summary>What gives AttributeRenderingLibrary the properties of an item (its <c>IPropertiesSupplier</c> and the like), or null.</summary>
    private static object? Supplier(CollectibleObject collectible)
        => IsSupplier(collectible) ? collectible
            : collectible.CollectibleBehaviors?.FirstOrDefault(IsSupplier) ?? (object?)(collectible as Block)?.BlockBehaviors?.FirstOrDefault(IsSupplier);

    private static bool IsSupplier(object value)
        => value.GetType().GetInterfaces().Any(i => i.FullName is { } name && SupplierInterfaces.Contains(name));

    private static bool IsAttributeRendering(Type type) => type.Assembly.GetName().Name == AttributeRenderingAssembly;
}
