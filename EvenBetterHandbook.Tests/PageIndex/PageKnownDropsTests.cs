extern alias mod;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using EvenBetterHandbook.PageIndex;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModRuntime = mod::EvenBetterHandbook.Runtime;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// The game's blocks whose handbook drops come from breaking them: known, and the facts have what the game's own code drops, in a world with a
/// player.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageKnownDropsTests : HandbookTestWorld
{
    public PageKnownDropsTests()
    {
        // The blocks are broken where the player stands.
        object data = AccessTools.Field(world.Player.GetType(), "worlddata").GetValue(world.Player)!;
        var entity = (EntityPlayer)RuntimeHelpers.GetUninitializedObject(typeof(EntityPlayer));
        AccessTools.PropertySetter(typeof(Entity), nameof(Entity.Pos)).Invoke(entity, [new EntityPos(1, 2, 3)]);
        AccessTools.Field(data.GetType(), "entityplayer").SetValue(data, entity);
    }

    /// <summary>A block with its variants: <c>name=value</c>, in the order of its code.</summary>
    private Block Placed(Type type, string code, params string[] variants)
    {
        var block = (Block)Activator.CreateInstance(type)!;
        foreach (string[] variant in variants.Select(v => v.Split('=')))
        {
            block.VariantStrict[variant[0]] = variant[1];
        }
        block.Variant = new Vintagestory.API.Util.RelaxedReadOnlyDictionary<string, string>(block.VariantStrict);
        Add(code, block);
        return block;
    }

    private BlockDropItemStack Drop(string code, float amount)
    {
        Add(code, new Item());
        return new BlockDropItemStack { Type = EnumItemClass.Item, Code = new AssetLocation(code), ResolvedItemstack = Of(code), Quantity = NatFloat.createUniform(amount, 0) };
    }

    /// <summary>The drops among the facts, and that nothing about the block is unknown.</summary>
    private string[] Facts(ItemStack stack)
    {
        var review = new Game.PageCodeReview((ModRuntime.HandbookCodeIdentity)Activator.CreateInstance(typeof(ModRuntime.HandbookCodeIdentity), nonPublic: true)!);
        Assert.Equal(PageUnknown.None, (PageUnknown)(uint)review.Review(stack.Collectible, new[] { stack }, "").Unknown);
        var errors = new List<string>();
        var found = new Game.PageFactReader.Collected(0);
        new Game.PageFactReader(capi, (what, ex) => errors.Add(what + ": " + ex)).Read(found, stack);
        Assert.Empty(errors);
        return found.ToFacts().Outputs.Where(o => (PageRelation)(byte)o.Relation == PageRelation.Drops).Select(o => o.Target).ToArray();
    }

    /// <summary>What the page builder gets from the game.</summary>
    private string[] FromGame(ItemStack stack)
        => (stack.Block!.GetDropsForHandbook(stack, world.Player) ?? Array.Empty<BlockDropItemStack>())
            .Select(d => (d.Type == EnumItemClass.Block ? "b:" : "i:") + d.ResolvedItemstack!.Collectible.Code).Distinct().ToArray();

    public static readonly TheoryData<Type, string, string[], string?> AnotherVariant = new()
    {
        { typeof(BlockVines), "game:wildvine-tropical-end-east", [], "game:wildvine-section-north" },
        { typeof(BlockBed), "game:bed-wood-feet-south", [], "game:bed-wood-head-north" },
        { typeof(BlockFenceGate), "game:gate-oak-w-opened-right-snow", ["wood=oak", "type=w", "state=opened", "knobOrientation=right", "cover=snow"], "game:gate-oak-n-closed-left-free" },
        { typeof(BlockFenceGateRoughHewn), "game:roughgate-oak-w-opened-snow", ["wood=oak", "type=w", "state=opened", "cover=snow"], "game:roughgate-oak-n-closed-free" },
        { typeof(BlockTroughDoubleBlock), "game:trough-large-feet-east", ["part=large-feet", "side=east"], "game:trough-large-head-north" },
        { typeof(BlockSimpleCoating), "game:coating-up", [], "game:coating-down" },
        { typeof(BlockGroundAndSideAttachable), "game:torchholder-brass-north", ["metal=brass", "orientation=north"], "game:torchholder-brass-up" },
        { typeof(BlockHangingLichen), "game:lichen-long", [], null },
        { typeof(BlockSkep), "game:skep-reed-empty-north", ["material=reed", "type=empty", "side=north"], "game:skep-reed-empty-east" },
        { typeof(BlockWateringCan), "game:can-red", [], "game:can-red" },
    };

    [Theory]
    [MemberData(nameof(AnotherVariant))]
    public void TheVariantThatDropsIsInTheFacts(Type type, string code, string[] variants, string? dropped)
    {
        if (dropped is not null && dropped != code)
        {
            Add(dropped, new Block());
        }
        Placed(type, code, variants);
        ItemStack stack = Of(code);
        string[] expected = dropped is null ? [] : ["b:" + dropped];
        Assert.Equal(expected, FromGame(stack));
        Assert.Equal(expected, Facts(stack));
    }

    public static readonly TheoryData<Type, bool> Rolled = new()
    {
        { typeof(BlockBloomery), false }, { typeof(BlockSmeltedContainer), false }, { typeof(BlockSkep), true },
    };

    [Theory]
    [MemberData(nameof(Rolled))]
    public void EverythingThatMayBeRolledIsInTheFacts(Type type, bool harvestable)
    {
        Block block = Placed(type, "game:thing-east", "side=east");
        block.Drops = [Drop("game:sure", 1), Drop("game:rare", 0.02f)];
        ItemStack stack = Of("game:thing-east");
        stack.Attributes.SetBool("harvestable", harvestable);
        string[] facts = Facts(stack);
        Assert.Contains("i:game:sure", facts);
        // The dice often do not give it.
        Assert.Contains("i:game:rare", facts);
        string[] rolled = Enumerable.Range(0, 300).SelectMany(_ => FromGame(stack)).Distinct().ToArray();
        Assert.Contains("i:game:sure", rolled);
        Assert.Subset(facts.ToHashSet(), rolled.ToHashSet());
    }

    [Fact]
    public void ACoatingDropsTheFirstOfItsDrops()
    {
        Block block = Placed(typeof(BlockFullCoating), "game:coating-ns", "coating=ns");
        AccessTools.Field(typeof(BlockFullCoating), "ownFacings").SetValue(block, new[] { BlockFacing.NORTH, BlockFacing.SOUTH });
        block.Drops = [Drop("game:moss", 0.5f), Drop("game:never", 1)];
        ItemStack stack = Of("game:coating-ns");
        Assert.Equal(["i:game:moss"], FromGame(stack));
        Assert.Equal(["i:game:moss"], Facts(stack));
    }
}
