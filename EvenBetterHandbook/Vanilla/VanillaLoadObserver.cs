using System;
using System.Collections.Generic;
using System.Reflection;
using EvenBetterHandbook.Runtime;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Load timings of the UNMODIFIED vanilla handbook (config <c>Enabled</c> false, <c>LogLoadTimings</c> true): two non-replacing
/// Harmony patches under EvenBetterHandbook's id, nothing else. VS 1.22.7: vanilla's <c>ModSystemSurvivalHandbook.Event_LevelFinalize</c>
/// creates <c>GuiDialogSurvivalHandbook</c>, whose constructor (<c>GuiDialogHandbook.loadEntries</c>) loads the custom pages on the main
/// thread and queues <c>GuiDialogHandbook.LoadPages_Async</c> on the game's thread pool; that method runs <c>onCreatePagesAsync</c>
/// (recipe and item pages), numbers the pages and clears <c>loadingPagesAsync</c> as its last statement: from then on the dialog lists
/// every page. Vanilla raises no event and posts nothing back to the main thread, so the end of <c>LoadPages_Async</c> is the moment the
/// pages become available.
/// <list type="bullet">
/// <item>Prefix on <c>Event_LevelFinalize</c> (void, first): the reference point, before vanilla's handbook work (like
/// <see cref="HandbookEarlySetup"/> in EvenBetterHandbook mode).</item>
/// <item>Postfix on <c>LoadPages_Async</c> (last, after other mods' postfixes): <c>metric=ready</c> with the page count, for the survival
/// handbook only (the command handbook's dialog shares the base class).</item>
/// </list>
/// Both only read; failures are contained and logged once (<see cref="HandbookLoadTimings.Failed"/>).
/// </summary>
internal static class VanillaLoadObserver
{
    public static readonly MethodInfo? LoadPagesMethod = AccessTools.Method(typeof(GuiDialogHandbook), "LoadPages_Async");

    /// <summary>Patches what can be patched (each patch on its own); logs what could not. Never throws.</summary>
    public static void Install(Harmony harmony, ILogger logger)
    {
        Patch(harmony, logger, VanillaHandbook.LevelFinalizeMethod, "ModSystemSurvivalHandbook.Event_LevelFinalize",
            prefix: new HarmonyMethod(typeof(VanillaLoadObserver), nameof(LevelFinalizePrefix)) { priority = Priority.First });
        Patch(harmony, logger, LoadPagesMethod, "GuiDialogHandbook.LoadPages_Async",
            postfix: new HarmonyMethod(typeof(VanillaLoadObserver), nameof(LoadPagesPostfix)) { priority = Priority.Last });
    }

    private static void Patch(Harmony harmony, ILogger logger, MethodInfo? method, string name, HarmonyMethod? prefix = null,
        HarmonyMethod? postfix = null)
    {
        if (method is null)
        {
            logger.Warning("[EvenBetterHandbook] load timings: {0} was not found (game version?); its timing is not measured.", name);
            return;
        }
        try
        {
            harmony.Patch(method, prefix: prefix, postfix: postfix);
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] load timings: observing {0} failed; its timing is not measured: {1}", name, ex.Message);
        }
    }

    private static void LevelFinalizePrefix()
    {
        try
        {
            HandbookLoadTimings.MarkLevelFinalize("vanillaSlot");
        }
        catch (Exception ex)
        {
            HandbookLoadTimings.Failed(ex);
        }
    }

    private static void LoadPagesPostfix(GuiDialogHandbook __instance, List<GuiHandbookPage> ___allHandbookPages)
    {
        try
        {
            if (__instance is GuiDialogSurvivalHandbook)
            {
                HandbookLoadTimings.Ready(1, null, ___allHandbookPages?.Count);
            }
        }
        catch (Exception ex)
        {
            HandbookLoadTimings.Failed(ex);
        }
    }
}
