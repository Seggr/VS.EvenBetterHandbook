using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What one item or block turns into; bit n of <see cref="PageUnknown"/> stands for relation n. Saved: never renumber.</summary>
internal enum PageRelation : byte
{
    /// <summary>Breaking the block drops it.</summary>
    Drops = 0,

    /// <summary>Harvesting the block (bush, fruit tree) gives it.</summary>
    Harvest = 1,

    /// <summary>Cooking, baking or smelting makes it.</summary>
    Smelted = 2,

    /// <summary>A beehive kiln makes it.</summary>
    KilnFired = 3,

    /// <summary>A cementation furnace makes it.</summary>
    Carburized = 4,

    /// <summary>A quern grinds it.</summary>
    Ground = 5,

    /// <summary>A pulverizer crushes it.</summary>
    Crushed = 6,

    /// <summary>A hammer smashes the ore into it.</summary>
    Smashed = 7,

    /// <summary>A fruit press gives it (juice, mash or what is left).</summary>
    Juiced = 8,

    /// <summary>Squeezing by hand gives it.</summary>
    Squeezed = 9,

    /// <summary>Working on it on the ground gives it.</summary>
    Processed = 10,

    /// <summary>A still gives it.</summary>
    Distilled = 11,

    /// <summary>Time does it (rotting, drying, curing ...).</summary>
    Transitioned = 12,
}

/// <summary>What an item is, for the handbook's page builder. Saved: never renumber.</summary>
[Flags]
internal enum PageTraits : uint
{
    None = 0,

    /// <summary>The builder looks for it on every page (cooking pots, molds, anvils, querns, presses, fluxes, whatever stores things).</summary>
    Always = 1 << 0,

    /// <summary>An ingot (<c>ItemIngot</c>).</summary>
    Ingot = 1 << 1,

    /// <summary>A fruit press takes it.</summary>
    Juiceable = 1 << 2,

    /// <summary>It can be worked on an anvil.</summary>
    AnvilWorkable = 1 << 3,

    /// <summary>A metal bit (by its first code part): its page lists what its alloy is made from.</summary>
    MetalBit = 1 << 4,

    /// <summary>Its page is an ingot mold's: every ingot.</summary>
    IngotMoldPage = 1 << 8,

    /// <summary>Its page is a fruit press's: everything it can press.</summary>
    FruitPressPage = 1 << 9,

    /// <summary>Its page is a quern's: everything it can grind.</summary>
    QuernPage = 1 << 10,

    /// <summary>Its page asks its own block about every stack (troughs, animal traps, plant containers): the full list.</summary>
    AsksEveryStack = 1 << 11,
}

/// <summary>
/// Places that store things. <see cref="PageFacts.Fits"/>: what an item fits into; <see cref="PageFacts.Stores"/>: what it is itself.
/// Saved: never renumber.
/// </summary>
[Flags]
internal enum PageStorage : uint
{
    None = 0,
    ToolRack = 1 << 0,
    Shelf = 1 << 1,
    MoldRack = 1 << 2,
    Bookshelf = 1 << 3,
    ScrollRack = 1 << 4,
    DisplayCase = 1 << 5,
    AntlerMount = 1 << 6,
    OmokTable = 1 << 7,
    Crock = 1 << 8,
    Liquid = 1 << 9,
}

/// <summary>
/// What could not be read reliably of an item: bits 0 to 12 are the <see cref="PageRelation"/>s. An unknown fact never takes an item off a
/// page: it puts it wherever the fact could matter. Saved: never renumber.
/// </summary>
[Flags]
internal enum PageUnknown : uint
{
    None = 0,
    Drops = 1u << PageRelation.Drops,
    Harvest = 1u << PageRelation.Harvest,
    Smelted = 1u << PageRelation.Smelted,
    KilnFired = 1u << PageRelation.KilnFired,
    Carburized = 1u << PageRelation.Carburized,
    Ground = 1u << PageRelation.Ground,
    Crushed = 1u << PageRelation.Crushed,
    Smashed = 1u << PageRelation.Smashed,
    Juiced = 1u << PageRelation.Juiced,
    Squeezed = 1u << PageRelation.Squeezed,
    Processed = 1u << PageRelation.Processed,
    Distilled = 1u << PageRelation.Distilled,
    Transitioned = 1u << PageRelation.Transitioned,

    /// <summary>Its tags: it may be a flux or fit any ingredient.</summary>
    Tags = 1u << 16,

    /// <summary>What it is (<see cref="PageTraits"/> and the plain storage attributes).</summary>
    Role = 1u << 17,

    /// <summary>Whether it is a tool (tool racks).</summary>
    Tool = 1u << 20,

    /// <summary>Whether it fits on a shelf.</summary>
    Shelf = 1u << 21,

    /// <summary>Which displays it fits.</summary>
    Display = 1u << 22,

    /// <summary>Where it is worn.</summary>
    Dress = 1u << 23,

    /// <summary>Whether it is a liquid.</summary>
    Liquid = 1u << 24,

    /// <summary>When it equals another stack: nothing about it can be looked up, and its own page needs the full list.</summary>
    Equality = 1u << 31,

    /// <summary>Every bit that puts the item on every page.</summary>
    OnEveryPage = 0x1FFF | Tags | Role | Equality,
}

/// <summary>One thing an item turns into.</summary>
/// <param name="Relation">How.</param>
/// <param name="Target">The <see cref="PageKey"/> of the result; it may name an item that does not exist in this world.</param>
internal readonly record struct PageOutput(PageRelation Relation, string Target);

/// <summary>The name of an item or block: <c>i:</c> or <c>b:</c> and its code. The same in every world and after every start (pure).</summary>
internal static class PageKey
{
    /// <summary>The key of the block or item <paramref name="code"/> (with its domain).</summary>
    public static string Of(bool isBlock, string code) => (isBlock ? "b:" : "i:") + code;

    /// <summary>The asset domain in <paramref name="key"/>: the owner of the file its facts are saved in.</summary>
    public static string Owner(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        int end = key.IndexOf(':', Math.Min(2, key.Length));
        return end > 2 ? key[2..end] : "game";
    }

    /// <summary>The part of the code after the last <c>-</c> (the game's <c>LastCodePart()</c>).</summary>
    public static string LastCodePart(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        int path = key.LastIndexOf(':') + 1;
        int dash = key.LastIndexOf('-');
        return dash < path ? key[path..] : key[(dash + 1)..];
    }
}

/// <summary>
/// What the handbook's page builder asks an item or block about (pure, plain data; VS 1.22.7
/// <c>CollectibleBehaviorHandbookTextAndExtraInfo</c>). For an item with several handbook stacks: everything any of them does. That can only
/// make a page's list longer, never shorter.
/// </summary>
internal sealed class PageFacts
{
    /// <summary>The value in <see cref="Displays"/> that stands for every display.</summary>
    public const string AnyDisplay = "*";

    /// <summary>What it is.</summary>
    public PageTraits Traits { get; init; }

    /// <summary>What is not known about it.</summary>
    public PageUnknown Unknown { get; init; }

    /// <summary>What of <see cref="Unknown"/> is unknown because the question failed: it is asked again some days later.</summary>
    public PageUnknown Failed { get; init; }

    /// <summary>The places it fits into.</summary>
    public PageStorage Fits { get; init; }

    /// <summary>The places it is itself.</summary>
    public PageStorage Stores { get; init; }

    /// <summary>How hot it burns; 0: it is no fuel.</summary>
    public int BurnTemperature { get; init; }

    /// <summary>What it turns into, without duplicates.</summary>
    public IReadOnlyList<PageOutput> Outputs { get; init; } = Array.Empty<PageOutput>();

    /// <summary>The display categories it fits, or <see cref="AnyDisplay"/>.</summary>
    public IReadOnlyList<string> Displays { get; init; } = Array.Empty<string>();

    /// <summary>The display categories of its own surfaces.</summary>
    public IReadOnlyList<string> Surfaces { get; init; } = Array.Empty<string>();

    /// <summary>Where it is worn (lower case).</summary>
    public IReadOnlyList<string> DressTypes { get; init; } = Array.Empty<string>();

    /// <summary>The dress types it holds.</summary>
    public IReadOnlyList<string> HoldsDress { get; init; } = Array.Empty<string>();
}
