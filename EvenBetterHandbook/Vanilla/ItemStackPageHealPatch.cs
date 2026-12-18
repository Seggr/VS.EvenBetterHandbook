using System;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Heal on open (DES-0002 section 6, P3b): a non-replacing postfix (<see cref="EvenBetterHandbookModSystem.HarmonyId"/>, priority Last)
/// on vanilla's <c>GuiHandbookItemStackPage.ComposePage</c> hands every composed item page to the current session's builder
/// (<see cref="HandbookBuilder.HealOnCompose"/>), which checks the pages made from the handbook cache without their constructor, once each.
/// <para>
/// Why vanilla's compose and not EvenBetterHandbook's own open path: every way an item page is shown ends in its <c>ComposePage</c>, but
/// not every way goes through EvenBetterHandbook's code: the plain window composes through <c>HandbookPages.Materialize</c>, but a skin
/// presenter (BetterUIX) composes the <c>GuiHandbookPage</c> objects it got from the API's search directly, and other mods may compose a
/// page they looked up through the compat stand-in's page lists. The postfix runs after the original (and after a foreign replacing
/// prefix, which Harmony never lets skip a postfix) and changes nothing the compose did.
/// </para>
/// Installed once per Harmony id lifetime, the first time a build makes pages from the cache. Never throws into the game.
/// </summary>
internal static class ItemStackPageHealPatch
{
    private static bool installed;

    /// <summary>Vanilla's <c>GuiHandbookItemStackPage.ComposePage</c> (declared there), or null when not found.</summary>
    public static readonly MethodInfo? ComposeMethod = AccessTools.DeclaredMethod(typeof(GuiHandbookItemStackPage),
        nameof(GuiHandbookItemStackPage.ComposePage));

    private static readonly MethodInfo? PostfixMethod = AccessTools.Method(typeof(ItemStackPageHealPatch), nameof(Postfix));

    /// <summary>Whether the postfix is on vanilla's compose now, read from Harmony (TODO-0031). Any thread.</summary>
    public static bool IsPatched()
        => ComposeMethod is { } method && PostfixMethod is { } postfix && Harmony.GetPatchInfo(method) is { } info
            && HandbookPatchOwners.HasOwn(info.Postfixes.Select(p => (p?.owner, p?.PatchMethod)), EvenBetterHandbookModSystem.HarmonyId,
                m => m == postfix);

    /// <summary>
    /// Installs the postfix (main thread), or installs it again when another mod removed it. Returns whether it is in place; a failure is
    /// logged once by the caller.
    /// </summary>
    public static bool EnsurePatched(Harmony harmony, ILogger logger)
    {
        if (installed && IsPatched())
        {
            return true;
        }
        if (ComposeMethod is not { } method)
        {
            logger.Notification("[EvenBetterHandbook] GuiHandbookItemStackPage.ComposePage was not found; item pages made from the handbook cache are not checked when opened.");
            return false;
        }
        try
        {
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(ItemStackPageHealPatch), nameof(Postfix)) { priority = Priority.Last });
            installed = true;
            return true;
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] observing GuiHandbookItemStackPage.ComposePage failed; item pages made from the handbook cache are not checked when opened: {0}",
                ex.Message);
            return false;
        }
    }

    /// <summary>EvenBetterHandbook unpatched its Harmony id: the postfix is gone.</summary>
    public static void OnUnpatched() => installed = false;

    private static void Postfix(GuiHandbookItemStackPage __instance)
    {
        try
        {
            HandbookRuntime.Current?.Session?.Builder.HealOnCompose(__instance);
        }
        catch (Exception)
        {
            // HealOnCompose contains its failures; nothing may reach the compose.
        }
    }
}
