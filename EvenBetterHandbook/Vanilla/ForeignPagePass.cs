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
/// Lets other mods' patches on vanilla's page list builder (<c>ModSystemSurvivalHandbook.onCreatePagesAsync</c>; e.g. mods inserting
/// recipe pages or replacing item pages with grouped ones) act on EvenBetterHandbook's pages: after the build, the builder is invoked
/// once on a background thread (like vanilla runs it) with a replacing prefix (<see cref="EvenBetterHandbookModSystem.HarmonyId"/>,
/// priority First) that returns EvenBetterHandbook's list as the result while <see cref="Run"/> is on the stack (thread-static), so
/// vanilla's own body is skipped and the foreign postfixes / finalizers change our list (their list changes are applied, and pages
/// they change in place are re-indexed: <see cref="Runtime.HandbookBuilder"/>). Outside <see cref="Run"/> the prefix lets the original
/// run. The prefix is installed only when another mod patches the builder.
/// <para>
/// Other mods' prefixes and transpilers on the builder do not work under this replacement: a transpiler only changes vanilla's
/// skipped body, and Harmony skips every later prefix that could change the original once ours skipped it (a void, read-only prefix
/// still runs). Mods with only prefixes / transpilers there never even get the pass (<see cref="Needed"/>). Each one is named in the
/// log once per session (<see cref="HandbookPatchReport"/>).
/// </para>
/// </summary>
internal static class ForeignPagePass
{
    [ThreadStatic]
    private static List<GuiHandbookPage>? injected;

    private static bool prefixInstalled;

    /// <summary>
    /// Whether the builder exists and another mod has a postfix or finalizer on it (prefixes and transpilers alone do not count: they
    /// cannot act on EvenBetterHandbook's list, see the class summary).
    /// </summary>
    public static bool Needed()
    {
        if (VanillaHandbook.CreatePagesMethod is not { } method)
        {
            return false;
        }
        Patches? info = Harmony.GetPatchInfo(method);
        return info is not null && HandbookPatchOwners.NeedsForeignPass(info.Postfixes.Select(p => p.owner),
            info.Finalizers.Select(p => p.owner), EvenBetterHandbookModSystem.HarmonyId);
    }

    /// <summary>The other mods patching the builder (any kind), for the log.</summary>
    public static IReadOnlyList<string> Owners()
    {
        if (VanillaHandbook.CreatePagesMethod is not { } method || Harmony.GetPatchInfo(method) is not { } info)
        {
            return Array.Empty<string>();
        }
        return HandbookPatchOwners.Foreign(info.Owners, EvenBetterHandbookModSystem.HarmonyId);
    }

    /// <summary>Installs the replacing prefix (once per Harmony id lifetime). Main thread.</summary>
    public static void EnsurePatched(Harmony harmony)
    {
        if (prefixInstalled || VanillaHandbook.CreatePagesMethod is not { } method)
        {
            return;
        }
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(ForeignPagePass), nameof(Prefix)) { priority = Priority.First });
        prefixInstalled = true;
    }

    /// <summary>EvenBetterHandbook unpatched its Harmony id: the prefix is gone.</summary>
    public static void OnUnpatched() => prefixInstalled = false;

    /// <summary>
    /// Runs the builder over <paramref name="ours"/> (mutated in place by the foreign patches, or replaced: the returned list is the
    /// result). Background thread. Exceptions of the foreign patches propagate (unwrapped). With <paramref name="timings"/> (load timings),
    /// what each foreign patch took and did is added to it (<see cref="ForeignPassProbe"/>, installed beforehand on the main thread).
    /// </summary>
    public static List<GuiHandbookPage> Run(ModSystemSurvivalHandbook system, List<GuiHandbookPage> ours, List<ForeignOwnerTiming>? timings = null)
    {
        MethodInfo method = VanillaHandbook.CreatePagesMethod ?? throw new MissingMethodException("ModSystemSurvivalHandbook", "onCreatePagesAsync");
        injected = ours;
        if (timings is not null)
        {
            ForeignPassProbe.Begin();
        }
        try
        {
            return method.Invoke(system, null) as List<GuiHandbookPage> ?? ours;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
        finally
        {
            injected = null;
            if (timings is not null)
            {
                timings.AddRange(ForeignPassProbe.End());
            }
        }
    }

    [HarmonyPriority(Priority.First)]
    private static bool Prefix(ref List<GuiHandbookPage> __result)
    {
        if (injected is not { } list)
        {
            return true;
        }
        __result = list;
        return false;
    }
}
