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
/// vanilla's own body is skipped and the foreign postfixes / finalizers change our list. Outside <see cref="Run"/> the prefix lets
/// the original run. The prefix is installed only when another mod patches the builder.
/// </summary>
internal static class ForeignPagePass
{
    [ThreadStatic]
    private static List<GuiHandbookPage>? injected;

    private static bool prefixInstalled;

    /// <summary>Whether the builder exists and another mod has a postfix or finalizer on it.</summary>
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
    /// result). Background thread. Exceptions of the foreign patches propagate (unwrapped).
    /// </summary>
    public static List<GuiHandbookPage> Run(ModSystemSurvivalHandbook system, List<GuiHandbookPage> ours)
    {
        MethodInfo method = VanillaHandbook.CreatePagesMethod ?? throw new MissingMethodException("ModSystemSurvivalHandbook", "onCreatePagesAsync");
        injected = ours;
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
