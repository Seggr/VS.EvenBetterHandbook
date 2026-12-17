using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Reports other mods' Harmony patches on the vanilla handbook methods EvenBetterHandbook bypasses (vanilla's handbook build and
/// dialog never run) or re-routes (<c>onCreatePagesAsync</c>, run once over EvenBetterHandbook's own page list). One Notification per
/// owner and method per session: the other mod did nothing wrong, its patch simply has nothing to act on (or acts on our list).
/// Methods EvenBetterHandbook still calls (constructors, which the stand-in runs, <c>TriggerOnInitCustomPages</c>,
/// <c>SetupBehaviorAndGetItemStacks</c>, <c>CreateCachedMealRecipeStacks</c>, the mod system's own lifecycle) are not reported.
/// </summary>
internal static class HandbookPatchReport
{
    private static readonly Type[] Types = { typeof(ModSystemSurvivalHandbook), typeof(GuiDialogHandbook), typeof(GuiDialogSurvivalHandbook) };

    private static readonly HashSet<string> StillCalled = new(StringComparer.Ordinal)
    {
        "StartClientSide", "ShouldLoad", "Dispose", "ExecuteOrder", "TriggerOnInitCustomPages", "SetupBehaviorAndGetItemStacks",
        "CreateCachedMealRecipeStacks", "add_OnInitCustomPages", "remove_OnInitCustomPages",
    };

    /// <summary>Logs every foreign patch on the bypassed / re-routed vanilla handbook methods not logged yet this session. Never throws.</summary>
    public static void Log(ILogger logger, HandbookOnceLog once, bool foreignPassRuns)
    {
        try
        {
            foreach (MethodBase method in Harmony.GetAllPatchedMethods().ToList())
            {
                if (method is ConstructorInfo || method.DeclaringType is not { } type || Array.IndexOf(Types, type) < 0
                    || StillCalled.Contains(method.Name))
                {
                    continue;
                }
                Patches? info = Harmony.GetPatchInfo(method);
                if (info is null)
                {
                    continue;
                }
                bool reRouted = foreignPassRuns && ReferenceEquals(method, VanillaHandbook.CreatePagesMethod);
                Report(logger, once, method, "prefix", info.Prefixes, reRouted ? "vanilla's body is skipped, so the prefix may not run" : null);
                Report(logger, once, method, "transpiler", info.Transpilers, reRouted ? "vanilla's body is skipped" : null);
                Report(logger, once, method, "postfix", info.Postfixes, reRouted ? RunsOnOurList : null);
                Report(logger, once, method, "finalizer", info.Finalizers, reRouted ? RunsOnOurList : null);
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] listing other mods' handbook patches failed: {0}", ex.Message);
        }
    }

    private const string RunsOnOurList = "it runs once over EvenBetterHandbook's page list after the build";

    private static void Report(ILogger logger, HandbookOnceLog once, MethodBase method, string kind, IEnumerable<Patch>? patches, string? reRouted)
    {
        IReadOnlyList<string> owners = HandbookPatchOwners.Foreign(patches?.Select(p => p.owner), EvenBetterHandbookModSystem.HarmonyId);
        foreach (string owner in owners)
        {
            string name = method.DeclaringType?.Name + "." + method.Name;
            if (!once.First("patch|" + owner + "|" + name + "|" + kind))
            {
                continue;
            }
            if (reRouted is not null)
            {
                logger.Notification("[EvenBetterHandbook] {0} has a {1} on {2}: EvenBetterHandbook builds the handbook pages itself; {3} (not an error).",
                    owner, kind, name, reRouted);
            }
            else
            {
                logger.Notification("[EvenBetterHandbook] {0} has a {1} on {2}: EvenBetterHandbook replaces the vanilla handbook, so this patch does not run (not an error).",
                    owner, kind, name);
            }
        }
    }
}
