using System;
using System.Reflection;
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

    /// <summary>Vanilla's LevelFinalize handler was unsubscribed, verified on the event's invocation list.</summary>
    Unsubscribed,

    /// <summary>The unsubscription could not be verified: a replacing Harmony prefix on the handler skips it while suppressed.</summary>
    Patched,
}

/// <summary>
/// Keeps vanilla's survival handbook from building (VS 1.22.7): vanilla's <c>ModSystemSurvivalHandbook.Event_LevelFinalize</c> builds
/// the <c>handbookallstacks</c> cache and constructs <c>GuiDialogSurvivalHandbook</c>, whose constructor loads every page (custom pages
/// on the main thread, the rest on a worker). EvenBetterHandbook's mod system starts after vanilla's (higher ExecuteOrder) and removes
/// that handler from <c>IClientEventAPI.LevelFinalize</c> (a field-like event: <c>-=</c> with an equal delegate), then checks the
/// event's backing field that it is gone. If the field cannot be read or the handler is still there, a replacing Harmony prefix
/// (<see cref="EvenBetterHandbookModSystem.HarmonyId"/>, priority First) skips the handler while <see cref="Active"/>. Never patches
/// <c>ShouldLoad</c> (ModSystemTutorial needs the mod system). <see cref="Restore"/> lets vanilla build after all (failed start).
/// </summary>
internal static class HandbookSuppression
{
    private static volatile bool active;
    private static bool prefixInstalled;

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
        Action handler = VanillaHandbook.LevelFinalizeHandler(system);
        object events = capi.Event;
        FieldInfo? backing = FindBackingField(events.GetType(), "LevelFinalize");
        bool? before = backing is null ? null : Contains(backing.GetValue(events) as Delegate, system);
        try
        {
            capi.Event.LevelFinalize -= handler;
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] removing vanilla's handbook build from LevelFinalize failed: {0}", ex.Message);
        }
        bool? after = backing is null ? null : Contains(backing.GetValue(events) as Delegate, system);
        active = true;
        if (after == false)
        {
            Mode = SuppressionMode.Unsubscribed;
            if (before == false)
            {
                logger.Notification("[EvenBetterHandbook] vanilla's handbook build was not subscribed to LevelFinalize (another mod removed it?); nothing to suppress.");
            }
            else
            {
                logger.Notification("[EvenBetterHandbook] vanilla's handbook build is switched off (LevelFinalize handler removed, verified).");
            }
            return Mode;
        }
        // Not verifiable (no backing field) or still subscribed: skip it with a replacing prefix instead.
        try
        {
            if (!prefixInstalled)
            {
                harmony.Patch(VanillaHandbook.LevelFinalizeMethod,
                    prefix: new HarmonyMethod(typeof(HandbookSuppression), nameof(LevelFinalizePrefix)) { priority = Priority.First });
                prefixInstalled = true;
            }
            Mode = SuppressionMode.Patched;
            logger.Notification("[EvenBetterHandbook] vanilla's handbook build is switched off by a Harmony prefix (the LevelFinalize handler could not be removed{0}).",
                backing is null ? ": event field not found" : "");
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
    /// Lets vanilla's handbook build run (a failed EvenBetterHandbook start at LevelFinalize): clears <see cref="Active"/>, subscribes
    /// vanilla's handler to LevelFinalize again when it was removed (so a later LevelFinalize builds vanilla's handbook, as without
    /// EvenBetterHandbook; the event's trigger works on a copy of its invocation list, so the running one does not call it twice), and
    /// calls the handler now (the game's own LevelFinalize already passed it). Exceptions of vanilla's handler propagate.
    /// </summary>
    public static void Restore(ICoreClientAPI capi, ModSystemSurvivalHandbook system, ILogger logger)
    {
        SuppressionMode mode = Mode;
        active = false;
        Mode = SuppressionMode.None;
        Action handler = VanillaHandbook.LevelFinalizeHandler(system);
        if (mode == SuppressionMode.Unsubscribed)
        {
            try
            {
                capi.Event.LevelFinalize += handler;
            }
            catch (Exception ex)
            {
                logger.Warning("[EvenBetterHandbook] re-subscribing vanilla's handbook build to LevelFinalize failed; it runs once now: {0}", ex.Message);
            }
        }
        handler();
    }

    /// <summary>
    /// Undoes <see cref="Suppress"/> before LevelFinalize (EvenBetterHandbook failed to start): vanilla's handler is subscribed again
    /// (when it was removed) and the prefix lets it run. Never throws.
    /// </summary>
    public static void Undo(ICoreClientAPI capi, ModSystemSurvivalHandbook system, ILogger logger)
    {
        try
        {
            if (Mode == SuppressionMode.Unsubscribed)
            {
                capi.Event.LevelFinalize += VanillaHandbook.LevelFinalizeHandler(system);
            }
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] re-subscribing vanilla's handbook build failed; the handbook is unavailable this session: {0}", ex);
        }
        active = false;
        Mode = SuppressionMode.None;
    }

    /// <summary>End of the game session: no longer suppressed (the prefix stays until EvenBetterHandbook unpatches its id).</summary>
    public static void Reset()
    {
        active = false;
        Mode = SuppressionMode.None;
    }

    /// <summary>EvenBetterHandbook unpatched its Harmony id: the prefix is gone.</summary>
    public static void OnUnpatched() => prefixInstalled = false;

    [HarmonyPriority(Priority.First)]
    private static bool LevelFinalizePrefix() => !active;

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

    private static bool Contains(Delegate? list, ModSystemSurvivalHandbook system)
    {
        if (list is null)
        {
            return false;
        }
        foreach (Delegate d in list.GetInvocationList())
        {
            if (ReferenceEquals(d.Target, system) && d.Method.MethodHandle == VanillaHandbook.LevelFinalizeMethod!.MethodHandle)
            {
                return true;
            }
        }
        return false;
    }
}
