using System;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Coexistence with the "Better Handbook" mod (mod id <c>betterhandbook</c>, a different mod; no code dependency). Its in-dialog
/// features patch vanilla's handbook dialog, which never opens under EvenBetterHandbook, so they are inactive (logged once per
/// session). Its static recipe filter cache (<c>HandbookCreatedByRecipeFilter.Clear</c>) is only cleared by vanilla's
/// <c>GuiDialogHandbook.loadEntries</c>, which no longer runs: EvenBetterHandbook clears it on every world load and rebuild, found by
/// reflection and skipped silently when absent. Not a workaround (that mod does nothing wrong). Main thread.
/// </summary>
internal static class BetterHandbookCompat
{
    public const string ModId = "betterhandbook";
    public const string FilterTypeName = "HandbookCreatedByRecipeFilter";

    /// <summary>The handbook was (re)built: log once per session, clear the mod's filter cache. Never throws.</summary>
    public static void OnHandbookBuilt(ICoreClientAPI capi, ILogger logger, HandbookOnceLog once)
    {
        try
        {
            if (!capi.ModLoader.IsModEnabled(ModId))
            {
                return;
            }
            Mod? mod = capi.ModLoader.GetMod(ModId);
            if (once.First("betterhandbook-inactive"))
            {
                logger.Notification("[EvenBetterHandbook] {0} {1} is installed: EvenBetterHandbook replaces the vanilla handbook window, so its in-window features are inactive while EvenBetterHandbook is enabled (not an error).",
                    mod?.Info?.Name ?? ModId, mod?.Info?.Version ?? "");
            }
            MethodInfo? clear = FindClear(mod);
            if (clear is null)
            {
                if (once.First("betterhandbook-noclear"))
                {
                    logger.VerboseDebug("[EvenBetterHandbook] {0}: {1}.Clear not found; nothing to clear.", ModId, FilterTypeName);
                }
                return;
            }
            clear.Invoke(null, null);
        }
        catch (Exception ex)
        {
            if (once.First("betterhandbook-failed"))
            {
                logger.Warning("[EvenBetterHandbook] clearing {0}'s recipe filter cache failed: {1}", ModId, (ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message);
            }
        }
    }

    private static MethodInfo? FindClear(Mod? mod)
    {
        if (mod?.Systems is not { } systems)
        {
            return null;
        }
        foreach (Assembly assembly in systems.Select(s => s.GetType().Assembly).Distinct())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t is not null).ToArray()!;
            }
            foreach (Type type in types)
            {
                if (type.Name != FilterTypeName)
                {
                    continue;
                }
                MethodInfo? method = type.GetMethod("Clear", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, Type.EmptyTypes);
                if (method is not null)
                {
                    return method;
                }
            }
        }
        return null;
    }
}
