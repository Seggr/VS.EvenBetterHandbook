using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// What the game's blocks can drop whose <c>GetDropsForHandbook</c> breaks the block and rolls the dice (VS 1.22.7, read one by one). The page
/// builder rolls again at every page, so the index takes everything that may come out: then the block is among the candidates of each of
/// those items' pages, and the builder itself still decides.
/// </summary>
internal static class PageRolledDrops
{
    /// <summary>The blocks, by the class that declares the override. They take what comes out from <see cref="Block.Drops"/> or are it
    /// themselves; what lies at the player's feet only changes amounts and contents.</summary>
    private static readonly HashSet<string> Classes = new(StringComparer.Ordinal)
    {
        "BlockBloomery", "BlockFullCoating", "BlockMetalPartPile", "BlockSkep", "BlockSmeltedContainer", "BlockWateringCan",
    };

    /// <summary>Those that also ask their behaviours, any of which may drop something of its own.</summary>
    private static readonly HashSet<string> AskBehaviors = new(StringComparer.Ordinal) { "BlockSmeltedContainer", "BlockWateringCan" };

    /// <summary>The class among these whose drops <paramref name="block"/> has, or null.</summary>
    public static string? ClassOf(Block block)
        => Known.GetOrAdd(block.GetType(), static own => AccessTools.Method(own, nameof(Block.GetDropsForHandbook))?.DeclaringType is { } type
            && PageCodeReview.IsGame(type.Assembly) && Knows(type) ? type.Name : null);

    private static readonly ConcurrentDictionary<Type, string?> Known = new();

    /// <summary>Whether <paramref name="declaring"/>, a class of the game, is one of these.</summary>
    public static bool Knows(Type declaring) => Classes.Contains(declaring.Name);

    /// <summary>Whether <see cref="Of"/> has everything for this block of the class <paramref name="name"/>.</summary>
    public static bool IsComplete(Block block, string name)
        => !AskBehaviors.Contains(name)
            || (!(block.BlockBehaviors ?? Array.Empty<BlockBehavior>()).Any(b => b is not null && DropsItsOwn(b.GetType()))
                // The game puts another item in the place of a random one here.
                && !(block.Drops ?? Array.Empty<BlockDropItemStack>()).Any(d => d?.ResolvedItemstack?.Collectible is IResolvableCollectible));

    /// <summary>Everything a block of the class <paramref name="name"/> may drop. Throws when its assets are not as the class needs them (the
    /// game's method fails then too).</summary>
    public static IEnumerable<BlockDropItemStack?> Of(Block block, string name, ICoreClientAPI capi)
    {
        BlockDropItemStack[] drops = block.Drops ?? (name is "BlockSkep" or "BlockSmeltedContainer" or "BlockWateringCan" ? Array.Empty<BlockDropItemStack>()
            : throw new InvalidOperationException("the block has no drops"));
        return name switch
        {
            // An empty one, or one that is not ripe, is itself, facing east.
            "BlockSkep" => drops.Append(new BlockDropItemStack(new ItemStack(capi.World.GetBlock(block.CodeWithVariant("side", "east"))))),
            "BlockWateringCan" => new[] { new BlockDropItemStack(new ItemStack(block)) },
            "BlockFullCoating" => new[] { drops[0] },
            _ => drops,
        };
    }

    private static bool DropsItsOwn(Type behavior)
        => new[] { "GetDrops", "OnPickBlock" }.Any(name => AccessTools.GetDeclaredMethods(typeof(BlockBehavior)).Where(m => m.Name == name)
            .Any(m => AccessTools.Method(behavior, name, m.GetParameters().Select(p => p.ParameterType).ToArray())?.DeclaringType != typeof(BlockBehavior)));
}
