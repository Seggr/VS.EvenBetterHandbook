using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>What one foreign postfix / finalizer of the page list builder did in one foreign pass (load timings).</summary>
/// <param name="Owner">Its Harmony owner id.</param>
/// <param name="Method">Its patch method (declaring type and name).</param>
/// <param name="ElapsedMs">How long it ran.</param>
/// <param name="CountAfter">Pages in the list after it, or -1 when its list argument is unknown.</param>
/// <param name="Added">Pages it added (by reference).</param>
/// <param name="Removed">Pages it removed (by reference).</param>
/// <param name="SameCodeReplaced">Of the added pages, those with the page code of a removed one.</param>
/// <param name="ListReplaced">Whether it assigned another list object.</param>
/// <param name="Reordered">Whether the pages kept changed their order.</param>
internal sealed record ForeignOwnerTiming(string Owner, string Method, double ElapsedMs, int CountAfter, int Added, int Removed, int SameCodeReplaced,
    bool ListReplaced, bool Reordered);

/// <summary>
/// Load timings only (config <c>LogLoadTimings</c>): measures each foreign postfix / finalizer on vanilla's page list builder
/// (<c>ModSystemSurvivalHandbook.onCreatePagesAsync</c>) during EvenBetterHandbook's foreign pass, per Harmony owner, and what each did
/// to the page list (added / removed / replaced pages). The foreign patch methods themselves get a non-replacing prefix and postfix of
/// EvenBetterHandbook's Harmony id (they are ordinary static methods the builder's replacement calls): the prefix starts a clock and
/// snapshots the list argument, the postfix stops it and diffs the list. Active only while <see cref="ForeignPagePass.Run"/> runs a pass
/// on the current thread with collection on (<see cref="Begin"/> / <see cref="End"/>); otherwise the probes return at once. A probe
/// that cannot be installed (or a foreign method the JIT inlined into the builder) only means no per-owner line for that owner.
/// </summary>
internal static class ForeignPassProbe
{
    private static readonly object Gate = new();

    /// <summary>The probed foreign patch methods and their owners (under <see cref="Gate"/>).</summary>
    private static readonly Dictionary<MethodBase, string> Owners = new();

    [ThreadStatic]
    private static List<ForeignOwnerTiming>? collected;

    [ThreadStatic]
    private static (MethodBase Method, long Started, GuiHandbookPage[]? Before, object? List)? running;

    /// <summary>
    /// Installs the probes on every foreign postfix / finalizer of the page list builder not probed yet (main thread). Contains its failures
    /// (logged once per method, VerboseDebug: timings only).
    /// </summary>
    public static void EnsureProbes(Harmony harmony, ILogger logger, HandbookOnceLog once)
    {
        if (VanillaHandbook.CreatePagesMethod is not { } builder || Harmony.GetPatchInfo(builder) is not { } info)
        {
            return;
        }
        var patches = new List<Patch>();
        patches.AddRange(info.Postfixes);
        patches.AddRange(info.Finalizers);
        foreach (Patch patch in patches)
        {
            if (patch?.PatchMethod is not { } method || string.Equals(patch.owner, EvenBetterHandbookModSystem.HarmonyId, StringComparison.Ordinal))
            {
                continue;
            }
            lock (Gate)
            {
                // Remembered and still there (TODO-0031: another mod's UnpatchAll(null) may have removed the probe).
                if (Owners.ContainsKey(method) && IsProbed(method))
                {
                    continue;
                }
            }
            try
            {
                int listIndex = ListParameter(method);
                string suffix = listIndex is >= 0 and <= 3 ? listIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) : "N";
                harmony.Patch(method,
                    prefix: new HarmonyMethod(typeof(ForeignPassProbe), "Prefix" + suffix) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(ForeignPassProbe), "Postfix" + suffix) { priority = Priority.Last });
                lock (Gate)
                {
                    Owners[method] = patch.owner ?? "?";
                }
            }
            catch (Exception ex)
            {
                if (once.First("foreign-probe-" + method.DeclaringType?.FullName + "." + method.Name))
                {
                    logger.VerboseDebug("[EvenBetterHandbook] load timings: the page list patch {0}.{1} ({2}) could not be measured: {3}",
                        method.DeclaringType?.FullName, method.Name, patch.owner, ex.Message);
                }
            }
        }
    }

    /// <summary>Whether a probe of ours is on <paramref name="method"/> now, read from Harmony.</summary>
    private static bool IsProbed(MethodInfo method)
        => Harmony.GetPatchInfo(method) is { } info
            && HandbookPatchOwners.HasOwn(info.Prefixes.Select(p => (p?.owner, p?.PatchMethod)), EvenBetterHandbookModSystem.HarmonyId,
                m => m.DeclaringType == typeof(ForeignPassProbe));

    /// <summary>EvenBetterHandbook unpatched its Harmony id: the probes are gone.</summary>
    public static void OnUnpatched()
    {
        lock (Gate)
        {
            Owners.Clear();
        }
    }

    /// <summary>Starts collecting on this thread (the foreign pass thread, before the builder runs).</summary>
    public static void Begin()
    {
        collected = new List<ForeignOwnerTiming>();
        running = null;
    }

    /// <summary>Ends collecting on this thread and returns what was measured (empty when nothing was).</summary>
    public static List<ForeignOwnerTiming> End()
    {
        List<ForeignOwnerTiming> result = collected ?? new List<ForeignOwnerTiming>();
        collected = null;
        running = null;
        return result;
    }

    /// <summary>The index of the patch method's <c>List&lt;GuiHandbookPage&gt;</c> parameter (by value or by reference), or -1.</summary>
    private static int ListParameter(MethodInfo method)
    {
        ParameterInfo[] parameters = method.GetParameters();
        for (int i = 0; i < parameters.Length; i++)
        {
            Type type = parameters[i].ParameterType;
            if ((type.IsByRef ? type.GetElementType() : type) == typeof(List<GuiHandbookPage>))
            {
                return i;
            }
        }
        return -1;
    }

    private static void Start(MethodBase original, List<GuiHandbookPage>? list)
    {
        if (collected is null)
        {
            return;
        }
        try
        {
            running = (original, Stopwatch.GetTimestamp(), list?.ToArray(), list);
        }
        catch (Exception)
        {
            running = null;
        }
    }

    private static void Stop(MethodBase original, List<GuiHandbookPage>? list, bool listKnown)
    {
        long now = Stopwatch.GetTimestamp();
        if (collected is not { } sink || running is not { } run || !ReferenceEquals(run.Method, original))
        {
            return;
        }
        running = null;
        try
        {
            string owner;
            lock (Gate)
            {
                owner = Owners.TryGetValue(original, out string? known) ? known : "?";
            }
            double ms = (now - run.Started) * 1000.0 / Stopwatch.Frequency;
            int added = 0;
            int removed = 0;
            int sameCode = 0;
            bool reordered = false;
            if (listKnown && run.Before is { } before && list is not null)
            {
                HandbookListDiff<GuiHandbookPage> diff = HandbookListDiff<GuiHandbookPage>.Compute(before, list);
                added = diff.Added.Count;
                removed = diff.Removed.Count;
                reordered = diff.Reordered;
                if (added > 0 && removed > 0)
                {
                    var removedCodes = new HashSet<string>(StringComparer.Ordinal);
                    foreach (GuiHandbookPage page in diff.Removed)
                    {
                        if (Code(page) is { } code)
                        {
                            removedCodes.Add(code);
                        }
                    }
                    foreach (GuiHandbookPage page in diff.Added)
                    {
                        if (Code(page) is { } code && removedCodes.Contains(code))
                        {
                            sameCode++;
                        }
                    }
                }
            }
            sink.Add(new ForeignOwnerTiming(owner, (original.DeclaringType?.FullName ?? "?") + "." + original.Name, ms,
                listKnown && list is not null ? list.Count : -1, added, removed, sameCode, listKnown && !ReferenceEquals(run.List, list), reordered));
        }
        catch (Exception)
        {
            // Timings only.
        }
    }

    private static string? Code(GuiHandbookPage page)
    {
        try
        {
            return page?.PageCode;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // One prefix / postfix pair per position of the list argument (Harmony injects arguments by position: __0 ..), and one without it.

    private static void PrefixN(MethodBase __originalMethod) => Start(__originalMethod, null);

    private static void PostfixN(MethodBase __originalMethod) => Stop(__originalMethod, null, listKnown: false);

    private static void Prefix0(MethodBase __originalMethod, ref List<GuiHandbookPage> __0) => Start(__originalMethod, __0);

    private static void Postfix0(MethodBase __originalMethod, ref List<GuiHandbookPage> __0) => Stop(__originalMethod, __0, listKnown: true);

    private static void Prefix1(MethodBase __originalMethod, ref List<GuiHandbookPage> __1) => Start(__originalMethod, __1);

    private static void Postfix1(MethodBase __originalMethod, ref List<GuiHandbookPage> __1) => Stop(__originalMethod, __1, listKnown: true);

    private static void Prefix2(MethodBase __originalMethod, ref List<GuiHandbookPage> __2) => Start(__originalMethod, __2);

    private static void Postfix2(MethodBase __originalMethod, ref List<GuiHandbookPage> __2) => Stop(__originalMethod, __2, listKnown: true);

    private static void Prefix3(MethodBase __originalMethod, ref List<GuiHandbookPage> __3) => Start(__originalMethod, __3);

    private static void Postfix3(MethodBase __originalMethod, ref List<GuiHandbookPage> __3) => Stop(__originalMethod, __3, listKnown: true);
}
