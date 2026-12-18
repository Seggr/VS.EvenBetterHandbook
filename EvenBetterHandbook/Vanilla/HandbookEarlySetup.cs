using System;
using System.Collections.Generic;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// The part of vanilla's handbook LevelFinalize work (VS 1.22.7 <c>ModSystemSurvivalHandbook.Event_LevelFinalize</c>) that other code
/// relies on, run at vanilla's position in the LevelFinalize invocation list: <c>SetupBehaviorAndGetItemStacks</c> (attaches
/// <c>CollectibleBehaviorHandbookTextAndExtraInfo</c> to every collectible that lacks it) and the <c>handbookallstacks</c> ObjectCache
/// entry. LevelFinalize subscribers after vanilla's handler use them: vanilla's <c>TradeHandbookInfo</c> (ExecuteOrder 0.15, after
/// the handbook's default 0.1) calls <c>GetBehavior&lt;CollectibleBehaviorHandbookTextAndExtraInfo&gt;()</c> on every traded item and
/// dereferences it, so running this only from EvenBetterHandbook's own handler (ExecuteOrder 0.2) broke the traders' "Sold by" /
/// "Purchased by" sections with a NullReferenceException. Started from <see cref="SlotHandler"/> (in vanilla's slot when
/// <see cref="HandbookSuppression"/> replaced vanilla's handler in place) or from the suppression's Harmony prefix (which runs in
/// vanilla's slot anyway); runs once per round even if both fire. <see cref="Take"/> hands the stacks to the session start, which
/// runs the step itself when it did not run. Main thread.
/// </summary>
internal static class HandbookEarlySetup
{
    private static readonly HandbookOncePerRound<ItemStack[]> round = new();
    private static ICoreClientAPI? capi;
    private static ModSystemSurvivalHandbook? system;
    private static ILogger? logger;
    private static bool slotRunLogged;

    /// <summary>The handler EvenBetterHandbook puts into vanilla's LevelFinalize slot.</summary>
    public static readonly MethodInfo SlotMethod = typeof(HandbookEarlySetup).GetMethod(nameof(OnVanillaSlot), BindingFlags.Static | BindingFlags.NonPublic)!;

    /// <summary>A delegate of <see cref="SlotMethod"/> (equal to every other one: removable with <c>-=</c>).</summary>
    public static Action SlotHandler => OnVanillaSlot;

    /// <summary>Whether <paramref name="d"/> is EvenBetterHandbook's slot handler.</summary>
    public static bool IsSlotHandler(Delegate? d) => d is not null && d.Target is null && d.Method.MethodHandle == SlotMethod.MethodHandle;

    /// <summary>The game session's API and vanilla's handbook system (from <see cref="HandbookSuppression.Suppress"/>).</summary>
    public static void Bind(ICoreClientAPI api, ModSystemSurvivalHandbook handbook, ILogger log)
    {
        capi = api;
        system = handbook;
        logger = log;
    }

    /// <summary>
    /// Vanilla's early step: <c>SetupBehaviorAndGetItemStacks</c> (like vanilla, every time: it attaches the behaviour even when another
    /// mod created the cache entry already) and the <c>handbookallstacks</c> entry (an existing one is kept). Throws what vanilla
    /// throws. Main thread.
    /// </summary>
    public static ItemStack[] Execute(ICoreClientAPI api, ModSystemSurvivalHandbook handbook)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        List<ItemStack> setup = VanillaHandbook.SetupBehaviorAndGetItemStacks(handbook);
        ItemStack[] stacks = ObjectCacheUtil.GetOrCreate(api, VanillaHandbook.AllStacksKey, setup.ToArray) ?? Array.Empty<ItemStack>();
        LastElapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000 / System.Diagnostics.Stopwatch.Frequency;
        return stacks;
    }

    /// <summary>How long the last <see cref="Execute"/> took (ms; load timings).</summary>
    public static long LastElapsedMs { get; private set; }

    /// <summary>
    /// Runs the early step in vanilla's slot unless it already ran this round. A failure is logged and leaves the round open (the
    /// session start runs the step again and falls back to vanilla if it fails there too). Then (also after a failure) installs the
    /// compat stand-in into vanilla's <c>dialog</c> field, where vanilla constructs its dialog, so LevelFinalize subscribers between
    /// vanilla's slot and EvenBetterHandbook's own handler never see a null dialog. Never throws.
    /// </summary>
    public static void RunInVanillaSlot(string how)
    {
        // The load timings' reference point: the handbook's slot in LevelFinalize, as in vanilla mode (no-op unless LogLoadTimings).
        HandbookLoadTimings.MarkLevelFinalize("vanillaSlot");
        if (capi is not { } api || system is not { } handbook)
        {
            return;
        }
        RunEarlyStep(api, handbook, how);
        Runtime.HandbookRuntime.Current?.InstallStandIn();
    }

    private static void RunEarlyStep(ICoreClientAPI api, ModSystemSurvivalHandbook handbook, string how)
    {
        if (!round.TryClaim())
        {
            return;
        }
        try
        {
            ItemStack[] stacks = Execute(api, handbook);
            round.Complete(stacks);
            if (!slotRunLogged)
            {
                slotRunLogged = true;
                logger?.Notification("[EvenBetterHandbook] handbook behaviours attached in vanilla's LevelFinalize slot ({0}; {1} handbook stacks).",
                    how, stacks.Length);
            }
        }
        catch (Exception ex)
        {
            round.Reset();
            logger?.Error("[EvenBetterHandbook] attaching the handbook behaviours in vanilla's LevelFinalize slot failed; EvenBetterHandbook's own LevelFinalize handler tries again: {0}", ex);
        }
    }

    /// <summary>The stacks of this round's early step (null when it did not run); opens the next round.</summary>
    public static ItemStack[]? Take() => round.Take();

    /// <summary>Drops a result nobody will take (EvenBetterHandbook stepped aside or the game session ended).</summary>
    public static void Discard() => round.Reset();

    /// <summary>End of the game session: forgets the API and the once-per-session log.</summary>
    public static void Reset()
    {
        round.Reset();
        capi = null;
        system = null;
        logger = null;
        slotRunLogged = false;
    }

    private static void OnVanillaSlot() => RunInVanillaSlot("replaced LevelFinalize handler");
}
