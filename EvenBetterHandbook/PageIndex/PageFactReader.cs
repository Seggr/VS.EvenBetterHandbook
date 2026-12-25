using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Builder = Vintagestory.GameContent.CollectibleBehaviorHandbookTextAndExtraInfo;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// Asks an item once what the game's page builder asks every stack for every page (VS 1.22.7
/// <c>CollectibleBehaviorHandbookTextAndExtraInfo</c>; DES-0005 sections 3 and 4). Outputs are read as codes, whether they exist in this
/// world or not, so saved facts hold in any world. Main thread: the game's helpers cache and resolve as they go.
/// </summary>
internal sealed class PageFactReader
{
    private static readonly FieldInfo? VanillaFluxTag = AccessTools.Field(typeof(Builder), "fluxTag");

    private readonly ICoreClientAPI capi;
    private readonly PageAttributes attributes = new();
    private readonly TagSet flux;
    private readonly Action<string, Exception> fail;

    /// <param name="capi">The client API.</param>
    /// <param name="fail">Gets every question that failed: the item and the question, the exception.</param>
    public PageFactReader(ICoreClientAPI capi, Action<string, Exception> fail)
    {
        this.capi = capi;
        this.fail = fail;
        // By name, as the answer is saved. Not registered: no item has it.
        flux = capi.CollectibleTagRegistry.TryCreateTagSet(out TagSet tag, (IEnumerable<string>)new[] { "flux" }) == TagRegistryError.None ? tag : TagSet.Empty;
    }

    /// <summary>
    /// The tag the page builder takes for "flux" right now. It is kept in a static field and never renewed, so in the second world of a
    /// game session it can be the number of another tag: what has it is on every page then, and that is never saved.
    /// </summary>
    public static TagSet FluxNow => VanillaFluxTag?.GetValue(null) is TagSet tag ? tag : throw new InvalidOperationException("the handbook's flux tag was not found");

    /// <summary>What one item's stacks do, collected.</summary>
    /// <param name="unknown">What the review found (<see cref="PageCodeReview"/>); it is not asked for.</param>
    public sealed class Collected(PageUnknown unknown)
    {
        public PageTraits Traits;
        public PageUnknown Unknown = unknown;

        /// <summary>The questions that failed, for one stack at least; all of them are unknown.</summary>
        public PageUnknown Failed;

        public PageStorage Fits;
        public PageStorage Stores;
        public int Burn;
        public readonly HashSet<PageOutput> Outputs = new();
        public readonly SortedSet<string> Displays = new(StringComparer.Ordinal);
        public readonly SortedSet<string> Surfaces = new(StringComparer.Ordinal);
        public readonly SortedSet<string> DressTypes = new(StringComparer.Ordinal);
        public readonly SortedSet<string> HoldsDress = new(StringComparer.Ordinal);

        public void Add(PageRelation relation, bool isBlock, AssetLocation? code)
        {
            if (code is not null)
            {
                Outputs.Add(new PageOutput(relation, PageKey.Of(isBlock, code.ToString())));
            }
        }

        public void Add(PageRelation relation, ItemStack? stack)
        {
            if (stack?.Collectible is { } collectible)
            {
                Add(relation, collectible.ItemClass == EnumItemClass.Block, collectible.Code);
            }
        }

        public void Add(PageRelation relation, JsonItemStack? stack)
        {
            if (stack is not null)
            {
                Add(relation, stack.Type == EnumItemClass.Block, stack.Code);
                Add(relation, stack.ResolvedItemstack);
            }
        }

        public void Add(PageRelation relation, BlockDropItemStack? stack)
        {
            if (stack is not null)
            {
                Add(relation, stack.Type == EnumItemClass.Block, stack.Code);
                Add(relation, stack.ResolvedItemstack);
            }
        }

        public PageFacts ToFacts() => new()
        {
            Traits = Traits,
            Unknown = Unknown | Failed,
            Failed = Failed,
            Fits = Fits,
            Stores = Stores,
            BurnTemperature = Burn,
            Outputs = Outputs.OrderBy(o => o.Relation).ThenBy(o => o.Target, StringComparer.Ordinal).ToArray(),
            Displays = Displays.ToArray(),
            Surfaces = Surfaces.ToArray(),
            DressTypes = DressTypes.ToArray(),
            HoldsDress = HoldsDress.ToArray(),
        };
    }

    /// <summary>Asks one of the item's handbook stacks (an item can have hundreds: the caller watches the time between them).</summary>
    public void Read(Collected found, ItemStack original)
    {
        // Some of the game's helpers write to the stack they are asked about.
        ItemStack stack = original.Clone();
        void Ask(PageUnknown fact, Action question)
        {
            if ((found.Unknown & fact) != 0)
            {
                return;
            }
            try
            {
                question();
            }
            catch (Exception ex)
            {
                found.Unknown |= fact;
                found.Failed |= fact;
                fail(stack.Collectible.Code + " (" + fact + ")", ex);
            }
        }

        Ask(PageUnknown.Role, () => Role(found, stack));
        Ask(PageUnknown.Tags, () =>
        {
            if (stack.Collectible.GetTags(stack).Overlaps(flux))
            {
                found.Traits |= PageTraits.Always;
            }
        });
        Ask(PageUnknown.Drops, () =>
        {
            IEnumerable<BlockDropItemStack?>? drops = stack.Block is { } block && PageRolledDrops.ClassOf(block) is { } rolled
                ? PageRolledDrops.Of(block, rolled, capi) : stack.Block?.GetDropsForHandbook(stack, capi.World.Player);
            foreach (BlockDropItemStack? drop in drops ?? Array.Empty<BlockDropItemStack>())
            {
                found.Add(PageRelation.Drops, drop);
            }
        });
        Ask(PageUnknown.Harvest, () => Harvest(found, stack));
        Ask(PageUnknown.Smelted, () =>
        {
            if (stack.Collectible.GetCombustibleProperties(capi.World, stack, null) is { } heat)
            {
                found.Burn = Math.Max(found.Burn, heat.BurnTemperature);
                found.Add(PageRelation.Smelted, heat.SmeltedStack);
            }
        });
        Ask(PageUnknown.KilnFired, () =>
        {
            foreach (JsonItemStack? fired in attributes.Get(stack, "beehivekiln")?.AsObject<Dictionary<string, JsonItemStack>>()?.Values
                ?? Enumerable.Empty<JsonItemStack>())
            {
                found.Add(PageRelation.KilnFired, fired);
            }
        });
        Ask(PageUnknown.Carburized, () => found.Add(PageRelation.Carburized,
            attributes.Get(stack, "carburizableProps")?["carburizedOutput"].AsObject<JsonItemStack>(null, stack.Collectible.Code.Domain)));
        Ask(PageUnknown.Ground, () => found.Add(PageRelation.Ground, stack.Collectible.GetGrindingProperties(capi.World, stack)?.GroundStack));
        Ask(PageUnknown.Crushed, () => found.Add(PageRelation.Crushed, stack.Collectible.GetCrushingProperties(capi.World, stack)?.CrushedStack));
        Ask(PageUnknown.Smashed, () =>
        {
            if (stack.Collectible is ItemOre ore)
            {
                found.Add(PageRelation.Smashed, false,
                    new AssetLocation("nugget-" + ore.Variant["ore"].Replace("quartz_", "").Replace("galena_", "")));
            }
        });
        Ask(PageUnknown.Juiced, () =>
        {
            if (stack.Collectible.GetBehavior<Builder>()?.getjuiceableProps(stack) is { } juice)
            {
                found.Traits |= PageTraits.Juiceable;
                found.Add(PageRelation.Juiced, juice.LiquidStack);
                found.Add(PageRelation.Juiced, juice.PressedStack);
                found.Add(PageRelation.Juiced, juice.ReturnStack);
            }
        });
        Ask(PageUnknown.Distilled, () => found.Add(PageRelation.Distilled,
            stack.Collectible.GetBehavior<Builder>()?.getDistillationProps(stack)?.DistilledStack));
        Ask(PageUnknown.Squeezed, () =>
        {
            // Without return stacks the builder does not look at the liquid; adding it is harmless.
            if (stack.Collectible.GetCollectibleBehavior<CollectibleBehaviorSqueezable>(true) is { } squeezable)
            {
                foreach (JsonItemStack? returned in squeezable.ReturnStacks ?? Array.Empty<JsonItemStack>())
                {
                    found.Add(PageRelation.Squeezed, returned);
                }
                found.Add(PageRelation.Squeezed, false, squeezable.SqueezedLiquid?.Code);
            }
        });
        Ask(PageUnknown.Processed, () =>
        {
            if (stack.Collectible.GetCollectibleBehavior<CollectibleBehaviorGroundStoredProcessable>(true) is { } processable)
            {
                foreach (BlockDropItemStack? processed in processable.ProcessedStacks ?? Array.Empty<BlockDropItemStack>())
                {
                    found.Add(PageRelation.Processed, processed);
                }
                found.Add(PageRelation.Processed, processable.RemainingItem);
            }
        });
        Ask(PageUnknown.Transitioned, () =>
        {
            foreach (TransitionableProperties? change in stack.Collectible.GetTransitionableProperties(capi.World, stack, null)
                ?? Array.Empty<TransitionableProperties>())
            {
                if (change is not null && change.Type != EnumTransitionType.None)
                {
                    found.Add(PageRelation.Transitioned, change.TransitionedStack);
                }
            }
        });
        Storage(found, stack, Ask);
    }

    /// <summary>What the item is: whether every page needs it, and what its own page asks for.</summary>
    private void Role(Collected found, ItemStack stack)
    {
        CollectibleObject collectible = stack.Collectible;
        void Is(bool so, PageTraits traits)
        {
            if (so)
            {
                found.Traits |= traits;
            }
        }
        void Holds(bool so, PageStorage place)
        {
            if (so)
            {
                found.Stores |= place;
                found.Traits |= PageTraits.Always;
            }
        }

        Is(stack.ItemAttributes?.KeyExists("cookingContainerSlots") == true || attributes.Get(stack, "cookingContainerSlots") is not null, PageTraits.Always);
        Is(attributes.IsTrue(stack, "isFlux"), PageTraits.Always);
        Is(collectible is BlockToolMold or BlockAnvil, PageTraits.Always);
        Is(collectible is BlockIngotMold, PageTraits.Always | PageTraits.IngotMoldPage);
        Is(collectible is BlockFruitPress, PageTraits.Always | PageTraits.FruitPressPage);
        Is(collectible is BlockQuern, PageTraits.Always | PageTraits.QuernPage);
        Is(collectible is BlockPlantContainer or BlockTroughBase or BlockAnimalTrap, PageTraits.Always | PageTraits.AsksEveryStack);
        Is(collectible is ItemIngot, PageTraits.Ingot);
        Is(collectible.FirstCodePart() == "metalbit", PageTraits.MetalBit);
        Is(collectible.GetCollectibleInterface<IAnvilWorkable>() is not null, PageTraits.AnvilWorkable);

        Holds(collectible is BlockShelf, PageStorage.Shelf);
        Holds(collectible is BlockToolRack, PageStorage.ToolRack);
        Holds(collectible is BlockMoldRack, PageStorage.MoldRack);
        Holds(collectible is BlockBookshelf, PageStorage.Bookshelf);
        Holds(collectible is BlockScrollRack, PageStorage.ScrollRack);
        Holds(collectible is BlockDisplayCase, PageStorage.DisplayCase);
        Holds(collectible is BlockAntlerMount, PageStorage.AntlerMount);
        Holds(collectible is BlockOmokTable, PageStorage.OmokTable);
        Holds(collectible is BlockCrock, PageStorage.Crock);
        Holds(collectible.GetCollectibleInterface<ILiquidInterface>() is not null, PageStorage.Liquid);
        foreach (PlacementSurface? surface in stack.Block?.GetBehavior<BlockBehaviorDisplay>()?.PlacementSurfaces ?? Array.Empty<PlacementSurface>())
        {
            found.Traits |= PageTraits.Always;
            found.Surfaces.Add((surface?.DisplayCategory ?? "").ToLowerInvariant());
        }
        if (attributes.Get(stack, "allowedDresstypes") is { } dresses)
        {
            found.Traits |= PageTraits.Always;
            found.HoldsDress.UnionWith((dresses.AsArray<string>() ?? Array.Empty<string>()).OfType<string>());
        }

        // What the containers above ask an item for, as plain attributes.
        void Fits(string key, PageStorage place)
        {
            if (attributes.IsTrue(stack, key))
            {
                found.Fits |= place;
            }
        }
        Fits("rackable", PageStorage.ToolRack);
        Fits("moldrackable", PageStorage.MoldRack);
        Fits("bookshelveable", PageStorage.Bookshelf);
        Fits("scrollrackable", PageStorage.ScrollRack);
        Fits("displaycaseable", PageStorage.DisplayCase);
        Fits("antlerMountable", PageStorage.AntlerMount);
        Fits("omokpiece", PageStorage.OmokTable);
        Fits("crockable", PageStorage.Crock);
    }

    private static void Harvest(Collected found, ItemStack stack)
    {
        if (stack.Block is not { } block)
        {
            return;
        }
        // As in addObtainedThroughInfo.
        IEnumerable<BlockDropItemStack?>? harvested = block.GetBehavior<BlockBehaviorHarvestable>()?.harvestedStacks
            ?? block.GetBehavior<BlockBehaviorFruitingBush>()?.harvestedStacks;
        if (harvested is null && block is BlockFruitTreeBranch branch && branch.TypeProps is { } types
            && types.TryGetValue(stack.Attributes.GetString("type", "unknown"), out FruitTreeTypeProperties? type))
        {
            harvested = type?.FruitStacks;
        }
        foreach (BlockDropItemStack? harvest in harvested ?? Enumerable.Empty<BlockDropItemStack?>())
        {
            found.Add(PageRelation.Harvest, harvest);
        }
    }

    /// <summary>What it fits into, as the game's containers test it.</summary>
    private static void Storage(Collected found, ItemStack stack, Action<PageUnknown, Action> ask)
    {
        CollectibleObject collectible = stack.Collectible;
        ask(PageUnknown.Tool, () =>
        {
            if (collectible.GetTool(new DummySlot(stack)) is not null)
            {
                found.Fits |= PageStorage.ToolRack;
            }
        });
        ask(PageUnknown.Shelf, () =>
        {
            if (collectible.GetCollectibleInterface<IShelvable>() is not null || BlockEntityShelf.GetShelvableLayout(stack) is not null)
            {
                found.Fits |= PageStorage.Shelf;
            }
        });
        ask(PageUnknown.Liquid, () =>
        {
            if (BlockLiquidContainerBase.GetContainableProps(stack) is not null)
            {
                found.Fits |= PageStorage.Liquid;
            }
        });
        ask(PageUnknown.Display, () =>
        {
            // GetDisplayableAttributes answers per category; an item that decides itself, or per variant, may fit any.
            if (collectible.GetCollectibleInterface<IDisplayableProps>() is not null || collectible.Attributes?.IsTrue("shelvable") == true
                || collectible.Attributes?["ARL_attributes"].Exists == true)
            {
                found.Displays.Add(PageFacts.AnyDisplay);
            }
            if (collectible.Attributes?["displayable"].Token is JObject categories)
            {
                found.Displays.UnionWith(categories.Properties().Select(p => p.Name.ToLowerInvariant()));
            }
        });
        ask(PageUnknown.Dress, () =>
        {
            if (collectible.GetCollectibleInterface<IWearableStatsSupplier>() is { } wearable)
            {
                found.DressTypes.Add(wearable.GetDressType(new DummySlot(stack)).ToString().ToLowerInvariant());
            }
        });
    }
}
