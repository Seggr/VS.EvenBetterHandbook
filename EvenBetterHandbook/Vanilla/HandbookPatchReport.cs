using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Reports other mods' Harmony patches on the vanilla handbook methods EvenBetterHandbook bypasses (vanilla's handbook build and
/// dialog never run) or re-routes (<c>onCreatePagesAsync</c>, run once over EvenBetterHandbook's own page list), including the
/// compiler-generated members of those classes (lambdas, local functions, iterator / async state machines: they run only as part of
/// their source method). One Notification per owner and method per session: the other mod did nothing wrong, its patch simply has
/// nothing to act on (or acts on our list). Methods EvenBetterHandbook still calls (constructors, which the stand-in runs,
/// <c>TriggerOnInitCustomPages</c>, <c>SetupBehaviorAndGetItemStacks</c>, <c>CreateCachedMealRecipeStacks</c>, the mod system's own
/// lifecycle, the dialog's <c>Dispose</c>) and their compiler-generated members are not reported. <see cref="InactiveWindowPatchOwners"/>
/// names the mods whose patches on the handbook WINDOW classes are inactive, for the player's chat notice.
/// <para>
/// The replacing prefixes (<see cref="ForeignPagePass"/> on <c>onCreatePagesAsync</c>, <see cref="HandbookSuppression"/>'s fallback on
/// <c>Event_LevelFinalize</c>) also skip every vanilla method the original body would have called: those callees are listed explicitly
/// (<see cref="CreatePagesCallees"/>, <see cref="LevelFinalizeCallees"/>), checked with <c>Harmony.GetPatchInfo</c> when the prefix runs
/// this session, and each foreign owner is logged once per session.
/// </para>
/// </summary>
internal static class HandbookPatchReport
{
    private static readonly Type[] Types = { typeof(ModSystemSurvivalHandbook), typeof(GuiDialogHandbook), typeof(GuiDialogSurvivalHandbook) };

    /// <summary>The handbook window classes (their patches are what the player's chat notice is about).</summary>
    private static readonly Type[] WindowTypes = { typeof(GuiDialogHandbook), typeof(GuiDialogSurvivalHandbook) };

    private static readonly HashSet<string> StillCalled = new(StringComparer.Ordinal)
    {
        "StartClientSide", "ShouldLoad", "Dispose", "ExecuteOrder", "TriggerOnInitCustomPages", "SetupBehaviorAndGetItemStacks",
        "CreateCachedMealRecipeStacks", "add_OnInitCustomPages", "remove_OnInitCustomPages",
    };

    /// <summary>
    /// Logs every foreign patch on the bypassed / re-routed vanilla handbook methods not logged yet this session.
    /// <paramref name="foreignPassEnabled"/> is the config's <c>RunForeignPagePatches</c>. Never throws.
    /// </summary>
    public static void Log(ILogger logger, HandbookOnceLog once, bool foreignPassEnabled)
    {
        try
        {
            // The pass over vanilla's page list builder runs only when another mod has a postfix or finalizer on it: prefixes and
            // transpilers alone never make EvenBetterHandbook call that method.
            bool passRuns = foreignPassEnabled && ForeignPagePass.Needed();
            foreach ((MethodBase method, string name) in BypassedMethods(Types))
            {
                Patches? info = Harmony.GetPatchInfo(method);
                if (info is null)
                {
                    continue;
                }
                if (passRuns && ReferenceEquals(method, VanillaHandbook.CreatePagesMethod))
                {
                    ReportPrefixes(logger, once, name, info.Prefixes);
                    Report(logger, once, name, "transpiler", info.Transpilers,
                        "it changes vanilla's body, which EvenBetterHandbook's replacing prefix skips, so it has no effect");
                    Report(logger, once, name, "postfix", info.Postfixes, RunsOnOurList);
                    Report(logger, once, name, "finalizer", info.Finalizers, RunsOnOurList);
                    continue;
                }
                Report(logger, once, name, "prefix", info.Prefixes, null);
                Report(logger, once, name, "transpiler", info.Transpilers, null);
                Report(logger, once, name, "postfix", info.Postfixes, null);
                Report(logger, once, name, "finalizer", info.Finalizers, null);
            }
            // The vanilla methods our replacing prefixes skip with vanilla's body (when that prefix runs this session).
            if (passRuns)
            {
                ReportSkippedCallees(logger, once, "ModSystemSurvivalHandbook.onCreatePagesAsync", CreatePagesCallees());
            }
            if (HandbookSuppression.Mode == SuppressionMode.Patched)
            {
                ReportSkippedCallees(logger, once, "ModSystemSurvivalHandbook.Event_LevelFinalize", LevelFinalizeCallees());
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] listing other mods' handbook patches failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// The vanilla methods <c>ModSystemSurvivalHandbook.onCreatePagesAsync</c> calls (Vintage Story 1.22.7, read from its IL, its
    /// compiler-generated pie recipe lambda included), which <see cref="ForeignPagePass"/>'s replacing prefix skips with vanilla's body
    /// during the pass. EvenBetterHandbook's own build calls each of them (so other mods' patches on them still run, on its pages).
    /// Left out: the generic <c>ObjectCacheUtil.GetOrCreate&lt;T&gt;</c> / <c>TryGet&lt;T&gt;</c> (a patch on a shared generic
    /// instantiation cannot be attributed to these calls), interface members (<c>ICoreClientAPI.IsShuttingDown</c>) and BCL methods.
    /// A member missing in this game version is null (skipped).
    /// </summary>
    private static (MethodBase? Method, string Name, string Note)[] CreatePagesCallees() => new (MethodBase?, string, string)[]
    {
        (AccessTools.Method(typeof(ApiAdditions), nameof(ApiAdditions.GetCookingRecipes), new[] { typeof(ICoreAPI) }),
            "ApiAdditions.GetCookingRecipes", "EvenBetterHandbook's build calls it for the meal recipe pages and the component scan"),
        (VanillaHandbook.CacheMealStacksMethod, "ModSystemSurvivalHandbook.CreateCachedMealRecipeStacks",
            "EvenBetterHandbook's build does its work itself (incremental, with the recipe ingredient cache) and calls it instead while another mod patches it"),
        (AccessTools.Constructor(typeof(GuiHandbookMealRecipePage), new[] { typeof(ICoreClientAPI), typeof(CookingRecipe), typeof(int), typeof(bool) }),
            "GuiHandbookMealRecipePage..ctor", "EvenBetterHandbook's build creates the meal and pie recipe pages with it"),
        (AccessTools.PropertySetter(typeof(GuiHandbookPage), nameof(GuiHandbookPage.Visible)),
            "GuiHandbookPage.set_Visible", "EvenBetterHandbook's build sets it on the pages it creates"),
        (AccessTools.Constructor(typeof(GuiHandbookItemStackPage), new[] { typeof(ICoreClientAPI), typeof(ItemStack) }),
            "GuiHandbookItemStackPage..ctor", "EvenBetterHandbook's build creates the item pages with it"),
        (AccessTools.Method(typeof(BlockPie), nameof(BlockPie.GetHandbookRecipes), new[] { typeof(ICoreAPI), typeof(ItemStack[]) }),
            "BlockPie.GetHandbookRecipes", "EvenBetterHandbook's build calls it for the pie recipe pages"),
    };

    /// <summary>
    /// The vanilla methods <c>ModSystemSurvivalHandbook.Event_LevelFinalize</c> calls (Vintage Story 1.22.7, read from its IL), which
    /// <see cref="HandbookSuppression"/>'s replacing prefix (fallback mode, <see cref="SuppressionMode.Patched"/>) skips with vanilla's
    /// body. EvenBetterHandbook calls each of them itself. Left out: the generic <c>ObjectCacheUtil.GetOrCreate&lt;T&gt;</c> and the
    /// logger (interface members).
    /// </summary>
    private static (MethodBase? Method, string Name, string Note)[] LevelFinalizeCallees() => new (MethodBase?, string, string)[]
    {
        (VanillaHandbook.SetupStacksMethod, "ModSystemSurvivalHandbook.SetupBehaviorAndGetItemStacks",
            "EvenBetterHandbook's early setup calls it in vanilla's place"),
        (AccessTools.Constructor(typeof(GuiDialogSurvivalHandbook), new[] { typeof(ICoreClientAPI), typeof(OnCreatePagesDelegate), typeof(OnComposePageDelegate) }),
            "GuiDialogSurvivalHandbook..ctor", "EvenBetterHandbook's stand-in dialog runs it as its base constructor"),
    };

    /// <summary>
    /// Logs, once per owner, callee and kind per session (Notification: the other mod did nothing wrong), every foreign patch on a
    /// vanilla method that the body of <paramref name="replaced"/> would have called and EvenBetterHandbook's replacing prefix skips.
    /// </summary>
    private static void ReportSkippedCallees(ILogger logger, HandbookOnceLog once, string replaced,
        (MethodBase? Method, string Name, string Note)[] callees)
    {
        foreach ((MethodBase? method, string name, string note) in callees)
        {
            if (method is null || Harmony.GetPatchInfo(method) is not { } info)
            {
                continue;
            }
            foreach ((string kind, IEnumerable<Patch> patches) in new[]
            {
                ("prefix", (IEnumerable<Patch>)info.Prefixes), ("transpiler", info.Transpilers), ("postfix", info.Postfixes),
                ("finalizer", info.Finalizers),
            })
            {
                foreach (string owner in HandbookPatchOwners.Foreign(patches.Select(p => p.owner), EvenBetterHandbookModSystem.HarmonyId))
                {
                    if (once.First("callee|" + owner + "|" + replaced + "|" + name + "|" + kind))
                    {
                        logger.Notification("[EvenBetterHandbook] {0} has a {1} on {2}, which vanilla's {3} calls: EvenBetterHandbook's replacing prefix skips that call there, but {4}, so the patch still runs (not an error).",
                            owner, kind, name, replaced, note);
                    }
                }
            }
        }
    }

    /// <summary>
    /// The mods (named by <paramref name="owners"/>: "Name (modid)", else the patch's assembly or Harmony id) with a patch of any kind
    /// on a handbook window method (<c>GuiDialogHandbook</c> / <c>GuiDialogSurvivalHandbook</c>, their compiler-generated members
    /// included) that does nothing while EvenBetterHandbook replaces the window, distinct, sorted. Property accessors are left out (the
    /// stand-in still answers them; a patch there is harmless either way). Never throws (empty on failure).
    /// </summary>
    public static IReadOnlyList<string> InactiveWindowPatchOwners(HandbookModOwners owners)
    {
        try
        {
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((MethodBase method, _) in BypassedMethods(WindowTypes))
            {
                if (method.IsSpecialName || Harmony.GetPatchInfo(method) is not { } info)
                {
                    continue;
                }
                foreach (Patch patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
                {
                    if (string.IsNullOrEmpty(patch.owner) || string.Equals(patch.owner, EvenBetterHandbookModSystem.HarmonyId, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    string? modId = owners.ModId(patch.PatchMethod?.DeclaringType?.Assembly);
                    names.Add(modId is not null ? owners.Describe(patch.PatchMethod) : patch.owner);
                }
            }
            return names.ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    private const string RunsOnOurList = "it runs once over EvenBetterHandbook's page list after the build";

    /// <summary>
    /// Every patched method declared by one of <paramref name="types"/> or by a compiler-generated type nested in one, that
    /// EvenBetterHandbook does not still call (constructors and <see cref="StillCalled"/>, by source method for compiler-generated
    /// members), with its name for the log (<c>Type.Method</c>, or <c>Type.Source (compiler-generated Member)</c>).
    /// </summary>
    private static IEnumerable<(MethodBase Method, string Name)> BypassedMethods(Type[] types)
    {
        foreach (MethodBase method in Harmony.GetAllPatchedMethods().ToList())
        {
            if (method is ConstructorInfo || method.DeclaringType is not { } type)
            {
                continue;
            }
            if (Array.IndexOf(types, type) >= 0)
            {
                if (!StillCalled.Contains(method.Name))
                {
                    yield return (method, type.Name + "." + method.Name);
                }
                continue;
            }
            if (OuterHandbookType(type, types) is not { } outer)
            {
                continue;
            }
            string? source = HandbookPatchOwners.CompilerGeneratedSource(type.Name, method.Name);
            if (source is null || StillCalled.Contains(source))
            {
                continue;
            }
            yield return (method, outer.Name + "." + source + " (compiler-generated " + type.Name + "." + method.Name + ")");
        }
    }

    /// <summary>The handbook class <paramref name="type"/> is a compiler-generated type nested in (at any depth), or null.</summary>
    private static Type? OuterHandbookType(Type type, Type[] types)
    {
        for (Type? current = type; current?.DeclaringType is { } declaring; current = declaring)
        {
            if (!IsCompilerGenerated(current))
            {
                return null;
            }
            if (Array.IndexOf(types, declaring) >= 0)
            {
                return declaring;
            }
        }
        return null;
    }

    private static bool IsCompilerGenerated(Type type)
        => type.Name.StartsWith('<') || type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);

    /// <summary>
    /// Other mods' prefixes on the builder while the pass runs: EvenBetterHandbook's replacing prefix runs first and skips vanilla's
    /// body; Harmony then skips every later prefix that could change it (<see cref="HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped"/>),
    /// a prefix that only observes still runs.
    /// </summary>
    private static void ReportPrefixes(ILogger logger, HandbookOnceLog once, string name, IEnumerable<Patch>? prefixes)
    {
        if (prefixes is null)
        {
            return;
        }
        var skipped = new List<Patch>();
        var running = new List<Patch>();
        foreach (Patch patch in prefixes)
        {
            MethodInfo? fix = patch.PatchMethod;
            bool isSkipped = fix is null || HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(fix.ReturnType == typeof(bool),
                fix.GetParameters().Select(p => (p.Name, p.ParameterType.IsByRef || p.IsOut, p.ParameterType.IsValueType)));
            (isSkipped ? skipped : running).Add(patch);
        }
        Report(logger, once, name, "prefix", skipped,
            "EvenBetterHandbook's replacing prefix runs first and skips vanilla's body, so this prefix is skipped too");
        Report(logger, once, name, "read-only prefix", running,
            "it runs when EvenBetterHandbook calls the method over its page list, but vanilla's body after it is skipped");
    }

    private static void Report(ILogger logger, HandbookOnceLog once, string name, string kind, IEnumerable<Patch>? patches, string? reRouted)
    {
        IReadOnlyList<string> owners = HandbookPatchOwners.Foreign(patches?.Select(p => p.owner), EvenBetterHandbookModSystem.HarmonyId);
        foreach (string owner in owners)
        {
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
