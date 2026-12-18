using System;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>How vanilla's handbook build was switched off.</summary>
internal enum SuppressionMode
{
    /// <summary>Not suppressed (vanilla runs).</summary>
    None = 0,

    /// <summary>
    /// Vanilla's LevelFinalize handler was replaced in place by <see cref="HandbookEarlySetup.SlotHandler"/> (same index in the event's
    /// invocation list), verified on the event's backing field.
    /// </summary>
    Replaced,

    /// <summary>LevelFinalize had no subscriber at all (another mod removed vanilla's handler?): nothing to replace.</summary>
    NotSubscribed,

    /// <summary>
    /// The in-place replacement could not be done or verified, or LevelFinalize has subscribers but none is vanilla's handler (it may be
    /// subscribed through another mod's wrapper): vanilla's handler stays where it is and a replacing Harmony prefix runs
    /// <see cref="HandbookEarlySetup"/> instead of it while suppressed.
    /// </summary>
    Patched,
}

/// <summary>
/// Keeps vanilla's survival handbook from building (VS 1.22.7): vanilla's <c>ModSystemSurvivalHandbook.Event_LevelFinalize</c> builds
/// the <c>handbookallstacks</c> cache and constructs <c>GuiDialogSurvivalHandbook</c>, whose constructor loads every page (custom pages
/// on the main thread, the rest on a worker). EvenBetterHandbook's mod system starts after vanilla's (higher ExecuteOrder) and replaces
/// that handler IN PLACE in <c>IClientEventAPI.LevelFinalize</c>: the event's backing field gets the same invocation list with
/// <see cref="HandbookEarlySetup.SlotHandler"/> at vanilla's index, then the field is checked (vanilla's handler gone, the slot handler
/// at that index). The slot handler runs the part of vanilla's work that later LevelFinalize subscribers rely on
/// (<see cref="HandbookEarlySetup"/>: the handbook behaviours and <c>handbookallstacks</c>) at vanilla's position, e.g. before vanilla's
/// <c>TradeHandbookInfo</c>; EvenBetterHandbook's own LevelFinalize handler (subscribed later) builds the rest. Removing vanilla's handler
/// instead moved that work behind every subscriber up to EvenBetterHandbook's ExecuteOrder (NullReferenceException in
/// TradeHandbookInfo). If the field cannot be read, written or verified, a replacing Harmony prefix
/// (<see cref="EvenBetterHandbookModSystem.HarmonyId"/>, priority First) on vanilla's still subscribed handler runs
/// <see cref="HandbookEarlySetup"/> instead of it while <see cref="Active"/>. Never patches <c>ShouldLoad</c> (ModSystemTutorial needs
/// the mod system). <see cref="Restore"/> / <see cref="Undo"/> put vanilla's handler back into the same slot.
/// </summary>
internal static class HandbookSuppression
{
    private const string EventField = "LevelFinalize";

    private static volatile bool active;
    private static bool prefixInstalled;

    /// <summary>The slot vanilla's handler had in LevelFinalize's invocation list when it was taken out (-1: none recorded).</summary>
    private static int vanillaSlot = -1;

    /// <summary>Whether vanilla's handbook build is suppressed (read by the fallback prefix).</summary>
    public static bool Active => active;

    /// <summary>The mode of the current suppression.</summary>
    public static SuppressionMode Mode { get; private set; }

    /// <summary>
    /// Suppresses vanilla's handbook build for this game session. Call from StartClientSide, after vanilla's StartClientSide subscribed
    /// its handler. Returns the mode; <see cref="SuppressionMode.None"/> when neither way worked (logged; vanilla then runs).
    /// </summary>
    public static SuppressionMode Suppress(ICoreClientAPI capi, ModSystemSurvivalHandbook system, Harmony harmony, ILogger logger)
    {
        HandbookEarlySetup.Bind(capi, system, logger);
        object events = capi.Event;
        FieldInfo? backing = FindBackingField(events.GetType(), EventField);
        string why = ": event field not found";
        if (backing is not null)
        {
            SuppressionMode replaced = ReplaceVanillaInPlace(events, backing, system, out int index, out why);
            if (replaced != SuppressionMode.None)
            {
                active = true;
                Mode = replaced;
                vanillaSlot = replaced == SuppressionMode.Replaced ? index : 0;
                if (replaced == SuppressionMode.NotSubscribed)
                {
                    logger.Notification("[EvenBetterHandbook] vanilla's handbook build was not subscribed to LevelFinalize (another mod removed it?); nothing to suppress.");
                }
                else
                {
                    logger.Notification("[EvenBetterHandbook] vanilla's handbook build is switched off (its LevelFinalize handler, index {0}, replaced in place by EvenBetterHandbook's behaviour setup, verified).",
                        index);
                }
                return Mode;
            }
        }
        // Not replaceable or not verifiable: vanilla's handler stays subscribed and a replacing prefix runs the early step instead.
        try
        {
            if (!prefixInstalled || !IsPrefixPatched())
            {
                harmony.Patch(VanillaHandbook.LevelFinalizeMethod,
                    prefix: new HarmonyMethod(typeof(HandbookSuppression), nameof(LevelFinalizePrefix)) { priority = Priority.First });
                prefixInstalled = true;
            }
            active = true;
            Mode = SuppressionMode.Patched;
            logger.Notification("[EvenBetterHandbook] vanilla's handbook build is switched off by a Harmony prefix (the LevelFinalize handler could not be replaced in place{0}).",
                why);
            return Mode;
        }
        catch (Exception ex)
        {
            active = false;
            Mode = SuppressionMode.None;
            logger.Error("[EvenBetterHandbook] vanilla's handbook build could not be switched off; EvenBetterHandbook stays off this session: {0}", ex);
            return Mode;
        }
    }

    /// <summary>
    /// Lets vanilla's handbook build run (a failed EvenBetterHandbook start at LevelFinalize): clears <see cref="Active"/>, puts vanilla's
    /// handler back into its LevelFinalize slot (or subscribes it when it was not subscribed) so a later LevelFinalize builds vanilla's
    /// handbook, as without EvenBetterHandbook (the event's trigger works on a copy of its invocation list, so the running one does not
    /// call it twice), and calls the handler now (the game's own LevelFinalize already passed it). Exceptions of vanilla's handler
    /// propagate.
    /// </summary>
    public static void Restore(ICoreClientAPI capi, ModSystemSurvivalHandbook system, ILogger logger)
    {
        SuppressionMode mode = Mode;
        active = false;
        Mode = SuppressionMode.None;
        HandbookEarlySetup.Discard();
        try
        {
            PutVanillaBack(capi, system, mode);
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] putting vanilla's handbook build back into LevelFinalize failed; it runs once now: {0}", ex.Message);
        }
        VanillaHandbook.LevelFinalizeHandler(system)();
    }

    /// <summary>
    /// Undoes <see cref="Suppress"/> before LevelFinalize (EvenBetterHandbook failed to start): vanilla's handler goes back into its slot
    /// (or is subscribed when it was not subscribed) and the prefix lets it run. Never throws.
    /// </summary>
    public static void Undo(ICoreClientAPI capi, ModSystemSurvivalHandbook system, ILogger logger)
    {
        try
        {
            PutVanillaBack(capi, system, Mode);
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] putting vanilla's handbook build back into LevelFinalize failed; the handbook is unavailable this session: {0}", ex);
        }
        active = false;
        Mode = SuppressionMode.None;
        HandbookEarlySetup.Discard();
    }

    /// <summary>End of the game session: no longer suppressed (the prefix stays until EvenBetterHandbook unpatches its id).</summary>
    public static void Reset()
    {
        active = false;
        Mode = SuppressionMode.None;
        vanillaSlot = -1;
        HandbookEarlySetup.Reset();
    }

    /// <summary>EvenBetterHandbook unpatched its Harmony id: the prefix is gone.</summary>
    public static void OnUnpatched() => prefixInstalled = false;

    private static readonly MethodInfo? LevelFinalizePrefixMethod = AccessTools.Method(typeof(HandbookSuppression), nameof(LevelFinalizePrefix));

    /// <summary>Whether the LevelFinalize prefix is on vanilla's handler now, read from Harmony (TODO-0031). Any thread.</summary>
    private static bool IsPrefixPatched()
        => VanillaHandbook.LevelFinalizeMethod is { } method && LevelFinalizePrefixMethod is { } prefix && Harmony.GetPatchInfo(method) is { } info
            && HandbookPatchOwners.HasOwn(info.Prefixes.Select(p => (p?.owner, p?.PatchMethod)), EvenBetterHandbookModSystem.HarmonyId,
                m => m == prefix);

    /// <summary>
    /// Replacing prefix (fallback mode). It runs in vanilla's slot, so the early step runs there instead of vanilla's whole build; the
    /// early step calls vanilla's <c>SetupBehaviorAndGetItemStacks</c> itself (other mods' patches on it still run).
    /// </summary>
    [HarmonyPriority(Priority.First)]
    private static bool LevelFinalizePrefix()
    {
        if (!active)
        {
            return true;
        }
        HandbookEarlySetup.RunInVanillaSlot("Harmony prefix on vanilla's LevelFinalize handler");
        return false;
    }

    /// <summary>
    /// Puts <see cref="HandbookEarlySetup.SlotHandler"/> into vanilla's slot of the event's invocation list and verifies it. Returns
    /// <see cref="SuppressionMode.Replaced"/> (with the slot's index), <see cref="SuppressionMode.NotSubscribed"/> (the event has no
    /// subscriber at all), or <see cref="SuppressionMode.None"/> when it failed or the event has subscribers but none is vanilla's handler
    /// (the field is as it was; <paramref name="why"/> says why; the caller then installs the prefix).
    /// </summary>
    private static SuppressionMode ReplaceVanillaInPlace(object events, FieldInfo backing, ModSystemSurvivalHandbook system, out int index,
        out string why)
    {
        index = -1;
        why = "";
        Delegate? original;
        try
        {
            original = backing.GetValue(events) as Delegate;
        }
        catch (Exception ex)
        {
            why = ": " + ex.Message;
            return SuppressionMode.None;
        }
        try
        {
            Delegate[] list = original?.GetInvocationList() ?? Array.Empty<Delegate>();
            if (list.Length == 0)
            {
                return SuppressionMode.NotSubscribed;
            }
            Delegate[]? replaced = HandbookInvocationList.ReplaceFirst(list, d => IsVanilla(d, system), HandbookEarlySetup.SlotHandler, out index);
            if (replaced is null)
            {
                // Subscribers, but not vanilla's handler itself (a wrapper may still call it): nothing was changed; the prefix stops it.
                why = ": vanilla's handler is not in its invocation list";
                return SuppressionMode.None;
            }
            backing.SetValue(events, Delegate.Combine(replaced));
            if (HandbookInvocationList.IsReplacedAt(InvocationList(backing, events), index, d => IsVanilla(d, system), HandbookEarlySetup.IsSlotHandler))
            {
                return SuppressionMode.Replaced;
            }
            why = ": not verified";
        }
        catch (Exception ex)
        {
            why = ": " + ex.Message;
        }
        try
        {
            backing.SetValue(events, original);
        }
        catch (Exception)
        {
            // The write itself failed: nothing was changed.
        }
        return SuppressionMode.None;
    }

    /// <summary>
    /// Puts vanilla's handler back where <paramref name="mode"/> took it from: into the slot handler's place (verified); else (slot
    /// handler gone, not verified, or vanilla's handler was not subscribed) the invocation list is rebuilt without the slot handler and
    /// with vanilla's handler at its recorded slot (<see cref="HandbookInvocationList.PutBack{T}"/>) unless it is subscribed already;
    /// never appended at the end. Throws when the event's field cannot be found. <see cref="SuppressionMode.Patched"/> left it
    /// subscribed: nothing to do.
    /// </summary>
    private static void PutVanillaBack(ICoreClientAPI capi, ModSystemSurvivalHandbook system, SuppressionMode mode)
    {
        if (mode is not (SuppressionMode.Replaced or SuppressionMode.NotSubscribed))
        {
            return;
        }
        Action vanilla = VanillaHandbook.LevelFinalizeHandler(system);
        object events = capi.Event;
        FieldInfo backing = FindBackingField(events.GetType(), EventField)
            ?? throw new InvalidOperationException("the LevelFinalize event field was not found");
        if (mode == SuppressionMode.Replaced)
        {
            Delegate[]? replaced = HandbookInvocationList.ReplaceFirst(InvocationList(backing, events), HandbookEarlySetup.IsSlotHandler, vanilla,
                out int index);
            if (replaced is not null)
            {
                backing.SetValue(events, Delegate.Combine(replaced));
                if (HandbookInvocationList.IsReplacedAt(InvocationList(backing, events), index, HandbookEarlySetup.IsSlotHandler, d => IsVanilla(d, system)))
                {
                    return;
                }
            }
        }
        Delegate[] rebuilt = HandbookInvocationList.PutBack(InvocationList(backing, events), HandbookEarlySetup.IsSlotHandler,
            d => IsVanilla(d, system), vanilla, vanillaSlot);
        backing.SetValue(events, Delegate.Combine(rebuilt));
    }

    private static Delegate[] InvocationList(FieldInfo backing, object events)
        => (backing.GetValue(events) as Delegate)?.GetInvocationList() ?? Array.Empty<Delegate>();

    private static FieldInfo? FindBackingField(Type? type, string name)
    {
        for (; type is not null; type = type.BaseType)
        {
            FieldInfo? field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (field is not null && typeof(Delegate).IsAssignableFrom(field.FieldType))
            {
                return field;
            }
        }
        return null;
    }

    private static bool IsVanilla(Delegate? d, ModSystemSurvivalHandbook system)
        => d is not null && ReferenceEquals(d.Target, system) && d.Method.MethodHandle == VanillaHandbook.LevelFinalizeMethod!.MethodHandle;
}
