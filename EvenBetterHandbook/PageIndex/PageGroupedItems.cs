using System;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// OverhaulLib's grouped weapon pages: it rewrites "Created by" so that a recipe also shows when its output and the page's stack are both
/// grouped and look alike. The index then gives a grouped page every recipe of a grouped output; OverhaulLib's own test picks from them.
/// Main thread.
/// </summary>
internal sealed class PageGroupedItems
{
    /// <summary>The patch that does it.</summary>
    public const string Transpiler = "CombatOverhaul.Integration.HandbookGroupedWeaponPatches.AddCreatedByInfoTranspiler";

    private readonly System.Func<ItemStack?, bool>? test;

    private PageGroupedItems(System.Func<ItemStack?, bool>? test) => this.test = test;

    /// <summary>Whether OverhaulLib is there. Without it nothing is grouped.</summary>
    public bool Active => test is not null;

    /// <summary>Finds OverhaulLib's test. Throws when the mod is there but its test is not the known one.</summary>
    public static PageGroupedItems Bind()
    {
        if (AccessTools.TypeByName("CombatOverhaul.Utils.TextureAttributeHandbook") is not { } type)
        {
            return new PageGroupedItems(null);
        }
        MethodInfo? method = AccessTools.Method(type, "ShouldUseGroupedHandbookPage", new[] { typeof(ItemStack) });
        return method is { IsStatic: true } && method.ReturnType == typeof(bool)
            ? new PageGroupedItems(method.CreateDelegate<System.Func<ItemStack?, bool>>())
            : throw new InvalidOperationException("OverhaulLib's test for grouped handbook pages was not found");
    }

    public bool IsGrouped(ItemStack stack) => test is not null && test(stack);
}
