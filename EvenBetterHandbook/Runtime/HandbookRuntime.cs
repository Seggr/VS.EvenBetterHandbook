using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Deps;
using EvenBetterHandbook.Ui;
using EvenBetterHandbook.Vanilla;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.CommandAbbr;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// A registered skin presenter (public API <c>HandbookApi.RegisterPresenter</c>). A class, not a record: every registration is its own
/// object, compared by reference (two registrations with the same callbacks stay two).
/// </summary>
internal sealed class HandbookPresenter
{
    public HandbookPresenter(string owner, System.Func<bool> isOpened, Action<string?> open, System.Func<string, bool> openPage,
        Action<string> selectTab, Action close, Action<string?, string?, string?, string?>? openSearch = null)
    {
        Owner = owner;
        IsOpened = isOpened;
        Open = open;
        OpenPage = openPage;
        SelectTab = selectTab;
        Close = close;
        OpenSearch = openSearch;
    }

    /// <summary>Contract 3: open with the full search state (query, tab, category, scope; null = keep), or null when not given.</summary>
    public Action<string?, string?, string?, string?>? OpenSearch { get; }

    public string Owner { get; }

    public System.Func<bool> IsOpened { get; }

    public Action<string?> Open { get; }

    public System.Func<string, bool> OpenPage { get; }

    public Action<string> SelectTab { get; }

    public Action Close { get; }
}

/// <summary>
/// EvenBetterHandbook for one game session (created in the mod system's StartClientSide when the config enables it): switches the
/// vanilla handbook build off (<see cref="HandbookSuppression"/>), takes over vanilla's hotkeys (<c>handbook</c> H,
/// <c>selectionhandbook</c> Shift+H) and link protocols (<c>handbook://</c>, <c>handbooksearch://</c>; another mod's handler registered
/// there before is chained, see <see cref="Hook"/>), creates the world's
/// <see cref="HandbookSession"/> at LevelFinalize (ended at LeftWorld / Dispose, replaced if LevelFinalize fires again), installs the
/// compat stand-in (<see cref="HandbookStandInDialog"/>) and <c>.debug reloadhandbook</c>, and routes every open / page / tab / close
/// request to the registered skin presenter or, without one, to the plain window, but only while a world session exists. If the
/// session cannot be created at LevelFinalize, vanilla's handbook is restored for the rest of the game session (its build runs now and
/// at any later LevelFinalize, its hotkeys and links come back) and EvenBetterHandbook steps aside completely (inactive, presenters
/// cleared, its events unsubscribed). Every handler contains its exceptions. Main thread.
/// <para>
/// One game session (one <c>ICoreClientAPI</c>, one instance of this class) has at most one world: the game destroys the whole client
/// right after LeftWorld (<c>ClientMain.DestroyGameSession</c>: LeftWorld, then <c>Dispose</c>, which disposes every loaded dialog and
/// the mod systems). The next world is a new game session with new mod systems, a new runtime and a new stand-in.
/// </para>
/// </summary>
internal sealed class HandbookRuntime : IDisposable
{
    public const string HandbookHotkey = "handbook";
    public const string SelectionHotkey = "selectionhandbook";

    /// <summary>
    /// Skin presenters (process-wide: a skin may register before the runtime starts, e.g. in its StartClientSide). Registrations last
    /// for the game session (cleared when the runtime is disposed or falls back to vanilla), not just the world session, but are only
    /// called while a world session exists.
    /// </summary>
    public static readonly HandbookPresenterSlot<HandbookPresenter> Presenters = new();

    private static Action? changed;
    private static readonly object ChangedGate = new();

    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly HandbookConfig config;
    private readonly ModSystemSurvivalHandbook system;
    private readonly Harmony harmony;
    private readonly HandbookOnceLog once = new();
    private Action<LinkTextComponent>? previousHandbookLink;
    private Action<LinkTextComponent>? previousSearchLink;
    private Action<LinkTextComponent>[] foreignHandbookLinks = Array.Empty<Action<LinkTextComponent>>();
    private Action<LinkTextComponent>[] foreignSearchLinks = Array.Empty<Action<LinkTextComponent>>();
    private ActionConsumable<KeyCombination>? previousHandbookHotkey;
    private ActionConsumable<KeyCombination>? previousSelectionHotkey;
    private ActionConsumable<KeyCombination>[] foreignHandbookHotkeys = Array.Empty<ActionConsumable<KeyCombination>>();
    private ActionConsumable<KeyCombination>[] foreignSelectionHotkeys = Array.Empty<ActionConsumable<KeyCombination>>();
    private HandbookModOwners? modOwners;
    private HandbookStandInDialog? standIn;
    private bool commandRegistered;
    private bool rebuildQueued;
    private bool fellBack;
    private bool disposed;
    private long presenterRevisionSeen;

    private HandbookRuntime(ICoreClientAPI capi, ILogger logger, HandbookConfig config, ModSystemSurvivalHandbook system, Harmony harmony)
    {
        this.capi = capi;
        this.logger = logger;
        this.config = config;
        this.system = system;
        this.harmony = harmony;
        Bookmarks = new HandbookBookmarkStore(capi, logger);
    }

    /// <summary>The running runtime (the public API reads it), or null.</summary>
    public static HandbookRuntime? Current { get; private set; }

    /// <summary>The game session's client API.</summary>
    public ICoreClientAPI Api => capi;

    /// <summary>EvenBetterHandbook's logger.</summary>
    public ILogger Logger => logger;

    /// <summary>The game's elapsed milliseconds (the clock of the debounced API events).</summary>
    public long NowMs => capi.ElapsedMilliseconds;

    /// <summary>"Name (modid)" of the mod whose assembly declares <paramref name="method"/>, else its assembly's name.</summary>
    public string DescribeOwner(System.Reflection.MethodBase? method)
    {
        modOwners ??= new HandbookModOwners(capi);
        return modOwners.Describe(method);
    }

    /// <summary>Drops every <see cref="Changed"/> subscription (end of the game session; subscribers subscribe again per session).</summary>
    public static void ClearChanged()
    {
        lock (ChangedGate)
        {
            changed = null;
        }
    }

    /// <summary>The world's session (null before LevelFinalize, after leaving, or after a failed start).</summary>
    public HandbookSession? Session { get; private set; }

    /// <summary>The user's bookmarks (global, loaded on first use; they outlive the world's session).</summary>
    public HandbookBookmarkStore Bookmarks { get; }

    /// <summary>
    /// Increments whenever the session, its content, the bookmarks or the presenter changed (part of the public API's Revision).
    /// Process-wide: it never restarts with a new game session, so it never decreases. Any thread.
    /// </summary>
    public static long Revision => Interlocked.Read(ref revisionCounter);

    /// <summary>Raised on the main thread whenever <see cref="Revision"/> changed. Handler exceptions are contained.</summary>
    public static event Action? Changed
    {
        add
        {
            lock (ChangedGate)
            {
                changed += value;
            }
        }
        remove
        {
            lock (ChangedGate)
            {
                changed -= value;
            }
        }
    }

    // ---------- start ----------

    /// <summary>
    /// Starts EvenBetterHandbook for this game session, or returns null (logged) when it cannot replace the vanilla handbook safely
    /// (vanilla's handbook mod system missing, a vanilla member missing, the embedded search library not loadable, or the vanilla
    /// build could not be switched off): vanilla then runs untouched. Call from StartClientSide.
    /// </summary>
    public static HandbookRuntime? TryStart(ICoreClientAPI capi, ILogger logger, HandbookConfig config, Harmony harmony)
    {
        if (capi.ModLoader.GetModSystem<ModSystemSurvivalHandbook>() is not { } system)
        {
            logger.Warning("[EvenBetterHandbook] the survival handbook mod system is not loaded; EvenBetterHandbook stays off.");
            return null;
        }
        if (VanillaHandbook.MissingMember() is { } missing)
        {
            logger.Warning("[EvenBetterHandbook] {0} was not found (game version?); EvenBetterHandbook stays off and the vanilla handbook runs.", missing);
            return null;
        }
        if (!EmbeddedDependencies.TryEnable())
        {
            logger.Warning("[EvenBetterHandbook] the embedded search library could not be loaded (see above); EvenBetterHandbook stays off and the vanilla handbook runs.");
            return null;
        }
        if (HandbookSuppression.Suppress(capi, system, harmony, logger) == SuppressionMode.None)
        {
            return null;
        }
        var runtime = new HandbookRuntime(capi, logger, config, system, harmony);
        try
        {
            runtime.Hook();
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] taking over the handbook hotkeys / links failed; the vanilla handbook runs: {0}", ex);
            runtime.Unhook();
            HandbookSuppression.Undo(capi, system, logger);
            return null;
        }
        Current = runtime;
        return runtime;
    }

    /// <summary>
    /// Takes over the hotkeys and link protocols. What was registered before is kept: restored when EvenBetterHandbook steps aside, and,
    /// where it is not vanilla's own handler (another mod registered its own, or wrapped vanilla's), named once in the log and chained
    /// (<see cref="OnHotkey"/>, <see cref="OnLink"/>).
    /// </summary>
    private void Hook()
    {
        previousHandbookHotkey = capi.Input.GetHotKeyByCode(HandbookHotkey)?.Handler;
        previousSelectionHotkey = capi.Input.GetHotKeyByCode(SelectionHotkey)?.Handler;
        foreignHandbookHotkeys = ForeignHandlers(previousHandbookHotkey, "the '" + HandbookHotkey + "' hotkey");
        foreignSelectionHotkeys = ForeignHandlers(previousSelectionHotkey, "the '" + SelectionHotkey + "' hotkey");
        capi.Input.SetHotKeyHandler(HandbookHotkey, OnHandbookHotkey);
        capi.Input.SetHotKeyHandler(SelectionHotkey, OnSelectionHotkey);
        Dictionary<string, Action<LinkTextComponent>> protocols = capi.LinkProtocols;
        protocols.TryGetValue(HandbookLink.PageProtocol, out previousHandbookLink);
        protocols.TryGetValue(HandbookLink.SearchProtocol, out previousSearchLink);
        foreignHandbookLinks = ForeignHandlers(previousHandbookLink, "the " + HandbookLink.PageProtocol + ":// link protocol");
        foreignSearchLinks = ForeignHandlers(previousSearchLink, "the " + HandbookLink.SearchProtocol + ":// link protocol");
        capi.RegisterLinkProtocol(HandbookLink.PageProtocol, OnLink);
        capi.RegisterLinkProtocol(HandbookLink.SearchProtocol, OnLink);
        capi.Event.LevelFinalize += OnLevelFinalize;
        capi.Event.LeftWorld += OnLeftWorld;
        capi.Event.HotkeysChanged += OnHotkeysChanged;
    }

    /// <summary>Undoes <see cref="Hook"/> as far as it got (a failed start): vanilla's handlers and links come back. Never throws.</summary>
    private void Unhook()
    {
        disposed = true;
        try
        {
            capi.Event.LevelFinalize -= OnLevelFinalize;
            capi.Event.LeftWorld -= OnLeftWorld;
            capi.Event.HotkeysChanged -= OnHotkeysChanged;
            RestoreHotkeys();
            RestoreLinkProtocols();
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] restoring the vanilla handbook hotkeys / links failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// The hotkey handlers EvenBetterHandbook replaced come back: what was registered before (vanilla's, or another mod's wrapper), or
    /// vanilla's when there was none.
    /// </summary>
    private void RestoreHotkeys()
    {
        ActionConsumable<KeyCombination> vanilla = VanillaHandbook.HotkeyHandler(system);
        capi.Input.SetHotKeyHandler(HandbookHotkey, previousHandbookHotkey ?? vanilla);
        capi.Input.SetHotKeyHandler(SelectionHotkey, previousSelectionHotkey ?? vanilla);
    }

    // ---------- other mods' hotkey / link handlers ----------

    /// <summary>
    /// The handlers in <paramref name="previous"/>'s invocation list that are neither vanilla's (a method of
    /// <see cref="ModSystemSurvivalHandbook"/>, or bound to vanilla's handbook mod system or a handbook dialog, e.g. a dialog's hotkey
    /// toggle) nor EvenBetterHandbook's own. Each one is named once per session in the log (Notification: the other mod did nothing
    /// wrong). Never throws.
    /// </summary>
    private T[] ForeignHandlers<T>(T? previous, string what) where T : Delegate
    {
        if (previous is null)
        {
            return Array.Empty<T>();
        }
        try
        {
            T[] foreign = HandbookInvocationList.Unknown(Array.ConvertAll(previous.GetInvocationList(), d => (T?)d), IsKnownHandler);
            foreach (T handler in foreign)
            {
                modOwners ??= new HandbookModOwners(capi);
                string owner = modOwners.Describe(handler.Method);
                if (once.First("foreign-handler|" + what + "|" + owner))
                {
                    logger.Notification("[EvenBetterHandbook] {0} has its own handler for {1} ({2}), registered before EvenBetterHandbook took {1} over; EvenBetterHandbook {3} (not an error).",
                        owner, what, HandbookModOwners.MethodName(handler.Method), typeof(T) == typeof(ActionConsumable<KeyCombination>)
                            ? "calls it first and opens its own handbook only when it does not handle the key"
                            : "follows the links it can (tabs, searches, pages it has) and passes every other link to it");
                }
            }
            return foreign;
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] inspecting the previous handler of {0} failed: {1}", what, ex.Message);
            return Array.Empty<T>();
        }
    }

    private static bool IsKnownHandler(Delegate d)
    {
        Type? type = d.Method.DeclaringType;
        return type == typeof(ModSystemSurvivalHandbook)
            || d.Target is ModSystemSurvivalHandbook or GuiDialogHandbook
            || type?.Assembly == typeof(HandbookRuntime).Assembly;
    }

    /// <summary>Calls other mods' link handlers (see <see cref="ForeignHandlers{T}"/>), containing their exceptions (logged once each).</summary>
    private void CallForeign(Action<LinkTextComponent>[] handlers, LinkTextComponent comp)
    {
        foreach (Action<LinkTextComponent> handler in handlers)
        {
            try
            {
                handler(comp);
            }
            catch (Exception ex)
            {
                if (once.First("foreign-link-failed|" + HandbookModOwners.MethodName(handler.Method)))
                {
                    logger.Error("[EvenBetterHandbook] another mod's handbook link handler ({0}) failed: {1}", HandbookModOwners.MethodName(handler.Method), ex);
                }
            }
        }
    }

    /// <summary>
    /// Calls other mods' hotkey handlers in order until one handles the key (returns true), containing their exceptions (logged once
    /// each). Returns whether one handled it.
    /// </summary>
    private bool CallForeign(ActionConsumable<KeyCombination>[] handlers, KeyCombination key)
    {
        foreach (ActionConsumable<KeyCombination> handler in handlers)
        {
            try
            {
                if (handler(key))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                if (once.First("foreign-hotkey-failed|" + HandbookModOwners.MethodName(handler.Method)))
                {
                    logger.Error("[EvenBetterHandbook] another mod's handbook hotkey handler ({0}) failed: {1}", HandbookModOwners.MethodName(handler.Method), ex);
                }
            }
        }
        return false;
    }

    // ---------- session ----------

    private void OnLevelFinalize()
    {
        if (disposed || fellBack)
        {
            return;
        }
        // A second LevelFinalize must not leave the first session's thread, renderer and pages behind.
        EndSession();
        HandbookEvents.ResetSearch();
        try
        {
            Session = CreateSession();
            Session.Start();
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] the handbook could not be built; the vanilla handbook is restored for this session: {0}", ex);
            try
            {
                Session?.Dispose();
            }
            catch (Exception)
            {
            }
            Session = null;
            FallBackToVanilla();
            return;
        }
        // Normally installed already in vanilla's LevelFinalize slot (HandbookEarlySetup); not when vanilla's handler was not subscribed.
        InstallStandIn();
        SyncStandIn();
        RegisterReloadCommand();
        BetterHandbookCompat.OnHandbookBuilt(capi, logger, once);
        HandbookPatchReport.Log(logger, once, config.RunForeignPagePatches);
        NotifyInactivePatches();
        NotifyChanged();
    }

    /// <summary>
    /// Once per game session (config <c>NotifyInactivePatches</c>, default on): a chat line naming the mods whose patches on the vanilla
    /// handbook window do nothing under EvenBetterHandbook (<see cref="HandbookPatchReport.InactiveWindowPatchOwners"/>), a few seconds
    /// after LevelFinalize so it lands in the chat the player sees. Never throws.
    /// </summary>
    private void NotifyInactivePatches()
    {
        if (!config.NotifyInactivePatches || !once.First("inactive-patches-chat"))
        {
            return;
        }
        try
        {
            modOwners ??= new HandbookModOwners(capi);
            IReadOnlyList<string> mods = HandbookPatchReport.InactiveWindowPatchOwners(modOwners);
            if (mods.Count == 0)
            {
                return;
            }
            string message = HandbookText.L("inactive-patches", string.Join(", ", mods));
            capi.World.RegisterCallback(_ =>
            {
                if (!disposed && !fellBack)
                {
                    capi.ShowChatMessage(message);
                }
            }, InactivePatchNoticeDelayMs);
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] the inactive patch notice failed: {0}", ex.Message);
        }
    }

    private const int InactivePatchNoticeDelayMs = 3000;

    /// <summary>Separate and never inlined: the place that JIT-compiles against the Lucene-backed types.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private HandbookSession CreateSession() => new(this, capi, logger, config, system, harmony, once);

    private void OnLeftWorld()
    {
        try
        {
            EndSession();
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] ending the session on world leave failed: {0}", ex.Message);
        }
    }

    private void EndSession()
    {
        if (Session is { } running)
        {
            // While the session still exists (the presenter's close may ask the API), before its pages are disposed.
            ClosePresenterForSessionEnd();
            ClearStandInPages();
            Session = null;
            try
            {
                running.Dispose();
            }
            catch (Exception ex)
            {
                logger.Warning("[EvenBetterHandbook] disposing the session failed: {0}", ex.Message);
            }
            NotifyChanged();
        }
    }

    /// <summary>Vanilla rebuilds its handbook when the hotkeys change (item descriptions name keys): so does EvenBetterHandbook.</summary>
    private void OnHotkeysChanged()
    {
        if (disposed || Session is null || rebuildQueued)
        {
            return;
        }
        rebuildQueued = true;
        capi.Event.EnqueueMainThreadTask(() =>
        {
            rebuildQueued = false;
            try
            {
                Rebuild();
            }
            catch (Exception ex)
            {
                logger.Error("[EvenBetterHandbook] rebuilding the handbook after a hotkey change failed: {0}", ex);
            }
        }, "evenbetterhandbook-rebuild");
    }

    /// <summary>
    /// Rebuilds every page (keeps the index until the new build replaced it). <paramref name="full"/>: without the handbook cache's reuse
    /// plan (every item page by vanilla's constructor, every cache shard rewritten; <c>.debug reloadhandbook full</c>). Main thread.
    /// </summary>
    public void Rebuild(bool full = false)
    {
        if (Session is not { } session)
        {
            return;
        }
        session.Rebuild(full);
        BetterHandbookCompat.OnHandbookBuilt(capi, logger, once);
        HandbookPatchReport.Log(logger, once, config.RunForeignPagePatches);
        NotifyChanged();
    }

    /// <summary>
    /// Puts the compat stand-in into vanilla's <c>dialog</c> field (once per game session; from vanilla's LevelFinalize slot through
    /// <see cref="HandbookEarlySetup"/>, else from EvenBetterHandbook's own LevelFinalize handler). Main thread. Never throws.
    /// </summary>
    public void InstallStandIn()
    {
        if (standIn is not null || disposed || fellBack)
        {
            return;
        }
        try
        {
            standIn = new HandbookStandInDialog(capi, this, logger);
            VanillaHandbook.SetDialog(system, standIn);
            // Only so the tutorial pages, which close "the first loaded GuiDialogSurvivalHandbook", find it. Once per game session is
            // enough: LeftWorld does not touch the loaded dialogs (the game's GuiManager disposes them all when the client is destroyed
            // right after LeftWorld, and the next world is a new game session with a new runtime and stand-in).
            capi.Gui.RegisterDialog(standIn);
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] the compat stand-in for vanilla's handbook dialog could not be installed; mods that open the vanilla dialog directly will not reach the handbook: {0}", ex);
        }
    }

    /// <summary>
    /// Mirrors the session's page list into the stand-in's vanilla fields (<see cref="HandbookStandInDialog.SetPages"/>) for code that
    /// reads them by reflection. Called after the session started and by the session when its pages changed. Main thread. Never throws.
    /// </summary>
    public void SyncStandIn()
    {
        if (standIn is not { } dialog || Session is not { } session)
        {
            return;
        }
        try
        {
            dialog.SetPages(session.Pages.AllPages(), session.Pages.CustomCategories, session.Builder.Plan.IsBuilding);
        }
        catch (Exception ex)
        {
            if (once.First("standin-sync-failed"))
            {
                logger.Warning("[EvenBetterHandbook] filling the compat stand-in's page lists failed; mods reading the vanilla dialog's pages see an incomplete list: {0}", ex);
            }
        }
    }

    private void ClearStandInPages()
    {
        try
        {
            standIn?.ClearPages();
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] emptying the compat stand-in's page lists failed: {0}", ex.Message);
        }
    }

    private void RegisterReloadCommand()
    {
        if (commandRegistered || !config.RegisterReloadCommand)
        {
            return;
        }
        commandRegistered = true;
        try
        {
            // ".debug reloadhandbook [full|verifyrecipes]": full ignores the handbook cache's reuse plan for this rebuild (DES-0002 P3b);
            // verifyrecipes rebuilds nothing: it matches every meal / pie recipe again in full and compares (DES-0003 step 2).
            capi.ChatCommands.GetOrCreate("debug").BeginSub("reloadhandbook").WithDesc(HandbookText.L("command-reload-desc"))
                .WithArgs(capi.ChatCommands.Parsers.OptionalWordRange("mode", "full", "verifyrecipes"))
                .HandleWith(args =>
                {
                    try
                    {
                        if (string.Equals(args[0] as string, "verifyrecipes", StringComparison.OrdinalIgnoreCase))
                        {
                            return Session?.Builder.VerifyRecipeCache() == true
                                ? TextCommandResult.Success(HandbookText.L("command-verify-started"))
                                : TextCommandResult.Error(HandbookText.L("command-verify-busy"));
                        }
                        bool full = string.Equals(args[0] as string, "full", StringComparison.OrdinalIgnoreCase);
                        capi.Assets.Reload(AssetCategory.config);
                        Lang.Load(capi.World.Logger, capi.Assets, capi.Settings.String["language"]);
                        Rebuild(full);
                        return TextCommandResult.Success(HandbookText.L("command-reload-done"));
                    }
                    catch (Exception ex)
                    {
                        logger.Error("[EvenBetterHandbook] .debug reloadhandbook failed: {0}", ex);
                        return TextCommandResult.Error(HandbookText.L("unavailable"));
                    }
                })
                .EndSub();
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] registering .debug reloadhandbook failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Gives the session back to vanilla: its hotkey handlers and link protocols, and its handbook build (run now, LevelFinalize
    /// already passed). Logged; EvenBetterHandbook stays inactive until the next game session.
    /// </summary>
    private void FallBackToVanilla()
    {
        if (fellBack)
        {
            return;
        }
        fellBack = true;
        // Load timings (if on): this world's EvenBetterHandbook load ends here; vanilla's build is not measured as mode=ebh.
        HandbookLoadTimings.Incomplete(int.MaxValue, null, null);
        // Step aside completely: no more LevelFinalize / LeftWorld / hotkey change handling, the public API reports inactive, the
        // presenters are dropped (they would get nothing to show) and the stand-in leaves the loaded dialogs (vanilla's own dialog takes
        // the dialog field when its handler runs below). Dispose later does not restore anything again.
        try
        {
            capi.Event.LevelFinalize -= OnLevelFinalize;
            capi.Event.LeftWorld -= OnLeftWorld;
            capi.Event.HotkeysChanged -= OnHotkeysChanged;
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] unsubscribing from the world events failed: {0}", ex.Message);
        }
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
        Presenters.Clear();
        RemoveStandIn();
        try
        {
            RestoreHotkeys();
            RestoreLinkProtocols();
            HandbookSuppression.Restore(capi, system, logger);
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] restoring the vanilla handbook failed too; the handbook is unavailable this session: {0}", ex);
        }
        NotifyChanged();
    }

    /// <summary>Takes the stand-in out of the game's loaded dialogs and disposes it (fallback to vanilla). Never throws.</summary>
    private void RemoveStandIn()
    {
        if (standIn is not { } dialog)
        {
            return;
        }
        standIn = null;
        try
        {
            // The dialog field keeps it until vanilla's handler puts its own dialog there (if that fails, the disposed stand-in still
            // forwards, to an inactive runtime: better than a null field vanilla's hotkey would trip over).
            capi.Gui.LoadedGuis.Remove(dialog);
            dialog.Dispose();
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] removing the compat stand-in failed: {0}", ex.Message);
        }
    }

    // ---------- page disposal after a session ----------

    /// <summary>
    /// The ended session's pages: disposed now, or (while a presenter still says it is open after being asked to close) once it closed,
    /// checked once per frame for at most <see cref="PageReleaseMaxChecks"/> frames, then disposed anyway; at the latest when the
    /// runtime is disposed. Main thread.
    /// </summary>
    public void ReleasePages(HandbookPages pages)
    {
        if (disposed || !ClosePresenterForSessionEnd())
        {
            DisposePages(pages);
            return;
        }
        pagesAwaitingClose.Add(pages);
        if (pagesAwaitingClose.Count == 1)
        {
            pageReleaseChecks = 0;
            ScheduleReleaseCheck();
        }
    }

    private const int PageReleaseMaxChecks = 600;
    private readonly List<HandbookPages> pagesAwaitingClose = new();
    private int pageReleaseChecks;

    private void ScheduleReleaseCheck()
    {
        try
        {
            capi.Event.EnqueueMainThreadTask(CheckPageRelease, "evenbetterhandbook-release-pages");
        }
        catch (Exception)
        {
            // The game is shutting down: Dispose releases them.
        }
    }

    private void CheckPageRelease()
    {
        if (pagesAwaitingClose.Count == 0)
        {
            return;
        }
        bool open = !disposed && ++pageReleaseChecks < PageReleaseMaxChecks && Presenters.Current is { } p && Call(p, () => p.IsOpened(), false);
        if (open)
        {
            ScheduleReleaseCheck();
            return;
        }
        if (!disposed && pageReleaseChecks >= PageReleaseMaxChecks)
        {
            logger.Warning("[EvenBetterHandbook] the handbook presenter of {0} stays open after the world session ended; the session's pages are disposed anyway.",
                Presenters.Current?.Owner ?? "?");
        }
        DisposeAwaitingPages();
    }

    private void DisposeAwaitingPages()
    {
        List<HandbookPages> list = new(pagesAwaitingClose);
        pagesAwaitingClose.Clear();
        foreach (HandbookPages pages in list)
        {
            DisposePages(pages);
        }
    }

    private void DisposePages(HandbookPages pages)
    {
        try
        {
            pages.Dispose();
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] disposing the handbook pages failed: {0}", ex.Message);
        }
    }

    private void RestoreLinkProtocols()
    {
        Dictionary<string, Action<LinkTextComponent>>? protocols = capi.LinkProtocols;
        if (protocols is null)
        {
            return;
        }
        Restore(protocols, HandbookLink.PageProtocol, previousHandbookLink);
        Restore(protocols, HandbookLink.SearchProtocol, previousSearchLink);
    }

    private void Restore(Dictionary<string, Action<LinkTextComponent>> protocols, string name, Action<LinkTextComponent>? previous)
    {
        // Only while the entry is still ours: a mod that wrapped it after us keeps its wrapper.
        Action<LinkTextComponent> own = OnLink;
        if (!protocols.TryGetValue(name, out Action<LinkTextComponent>? current) || !current.Equals(own))
        {
            return;
        }
        if (previous is null)
        {
            protocols.Remove(name);
        }
        else
        {
            protocols[name] = previous;
        }
    }

    // ---------- routing ----------

    /// <summary>The presenter to route to: none without a world session (it would have no pages to show).</summary>
    private HandbookPresenter? Presenter
    {
        get
        {
            SyncPresenter();
            return Session is null ? null : Presenters.Current;
        }
    }

    /// <summary>
    /// The world session ends: closes the active presenter if it says it is open, before the session's pages are disposed (called at
    /// the end of the session, and by the session's own Dispose as a safety net). Returns whether a presenter still says it is open
    /// afterwards. Main thread.
    /// </summary>
    public bool ClosePresenterForSessionEnd()
    {
        if (Presenters.Current is not { } p || !Call(p, () => p.IsOpened(), false))
        {
            return false;
        }
        Call(p, () => { p.Close(); return true; }, false);
        return Presenters.Current is { } still && Call(still, () => still.IsOpened(), false);
    }

    /// <summary>
    /// Notices a presenter that came or went (registration happens through the static API): the plain window closes when a presenter
    /// took over. Main thread.
    /// </summary>
    public void SyncPresenter()
    {
        long revision = Presenters.Revision;
        if (revision == presenterRevisionSeen)
        {
            return;
        }
        presenterRevisionSeen = revision;
        if (Presenters.Current is not null && Session?.Dialog is { } dialog && dialog.IsOpened())
        {
            dialog.TryClose();
        }
        NotifyChanged();
    }

    /// <summary>Whether a skin presenter is registered and says it is open.</summary>
    public bool PresenterIsOpen() => Presenter is { } p && Call(p, () => p.IsOpened(), false);

    /// <summary>Whether the handbook (presenter or plain window) is open.</summary>
    public bool IsOpened()
    {
        if (Presenter is { } p)
        {
            return Call(p, () => p.IsOpened(), false);
        }
        return Session?.Dialog?.IsOpened() ?? false;
    }

    /// <summary>Opens the handbook; with <paramref name="searchText"/> it also searches (vanilla <c>Search</c>).</summary>
    public void Open(string? searchText)
    {
        RefreshDynamicPages();
        if (Presenter is { } p)
        {
            HandbookEvents.BeginRouting();
            bool ok = Call(p, () => { p.Open(searchText); return true; }, false);
            (_, bool reported) = HandbookEvents.EndRouting();
            if (ok)
            {
                if (searchText is not null && !reported)
                {
                    // Vanilla's Search: every category (the Everything tab); the rest is the skin's.
                    HandbookEvents.ObserveSearch(new HandbookSearchState(searchText, null, null, null), NowMs, immediate: true);
                }
                return;
            }
        }
        if (Plain() is not { } dialog)
        {
            return;
        }
        if (!dialog.IsOpened())
        {
            dialog.TryOpen();
        }
        if (searchText is not null)
        {
            dialog.Search(searchText);
        }
    }

    /// <summary>Opens the handbook at <paramref name="pageCode"/>. False when the page is unknown (the window still opens).</summary>
    public bool OpenPage(string pageCode)
    {
        RefreshDynamicPages();
        if (Presenter is { } p)
        {
            bool ok = false;
            HandbookEvents.BeginRouting();
            bool called = Call(p, () => { ok = p.OpenPage(pageCode); return true; }, false);
            (bool reported, _) = HandbookEvents.EndRouting();
            if (called)
            {
                if (ok && !reported)
                {
                    HandbookEvents.RaisePageOpened(pageCode);
                }
                return ok;
            }
        }
        if (Plain() is not { } dialog)
        {
            return false;
        }
        if (!dialog.IsOpened())
        {
            dialog.TryOpen();
        }
        return dialog.OpenDetailPageFor(pageCode);
    }

    /// <summary>
    /// Opens the handbook and searches with the full state (public API contract 3): <paramref name="query"/> (null: keep the text),
    /// <paramref name="tab"/> (null: keep; "": Everything), <paramref name="category"/> (null: keep; "": no filter), <paramref name="scope"/>
    /// (null: keep; "": the default scope). A presenter registered with <c>openSearch</c> gets all four; one without gets
    /// <c>open(query)</c> then <c>selectTab(tab)</c> (category and scope are left out, debug log). The plain window applies them all
    /// (invalid codes ignored, debug log). Raises SearchChanged once (the plain window or the presenter reports it, else from the
    /// arguments). Main thread.
    /// </summary>
    public void OpenSearch(string? query, string? tab, string? category, string? scope)
    {
        RefreshDynamicPages();
        if (Presenter is { } p)
        {
            HandbookEvents.BeginRouting();
            bool ok;
            if (p.OpenSearch is { } openSearch)
            {
                ok = Call(p, () => { openSearch(query, tab, category, scope); return true; }, false);
            }
            else
            {
                ok = Call(p, () =>
                {
                    p.Open(query);
                    if (!string.IsNullOrEmpty(tab))
                    {
                        p.SelectTab(tab);
                    }
                    return true;
                }, false);
                if (ok && (category is not null || scope is not null || tab is ""))
                {
                    logger.VerboseDebug("[EvenBetterHandbook] the handbook presenter of {0} takes no full search state (registered without openSearch); the category / scope / Everything tab of this search are left out.",
                        p.Owner);
                }
            }
            (_, bool reported) = HandbookEvents.EndRouting();
            if (ok)
            {
                if (!reported)
                {
                    HandbookEvents.ObserveSearch(new HandbookSearchState(query ?? "", NullIfEmpty(tab), NullIfEmpty(category), NullIfEmpty(scope)),
                        NowMs, immediate: true);
                }
                return;
            }
        }
        if (Plain() is not { } dialog)
        {
            return;
        }
        if (!dialog.IsOpened())
        {
            dialog.TryOpen();
        }
        dialog.OpenSearch(query, tab, category, scope);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>Opens the handbook on the category tab <paramref name="categoryCode"/>.</summary>
    public void SelectTab(string categoryCode)
    {
        RefreshDynamicPages();
        if (Presenter is { } p && Call(p, () => { p.SelectTab(categoryCode); return true; }, false))
        {
            return;
        }
        if (Plain() is not { } dialog)
        {
            return;
        }
        if (!dialog.IsOpened())
        {
            dialog.TryOpen();
        }
        dialog.SelectTabFromLink(categoryCode);
    }

    /// <summary>Closes the handbook (presenter and plain window).</summary>
    public void Close()
    {
        if (Presenter is { } p)
        {
            Call(p, () => { p.Close(); return true; }, false);
        }
        if (Session?.Dialog is { } dialog && dialog.IsOpened())
        {
            dialog.TryClose();
        }
    }

    /// <summary>
    /// Before the handbook opens (not while it is open): the session re-reads its custom pages and re-indexes those whose text,
    /// category, duplicate flag, search weight or visibility changed since they were indexed (<see cref="HandbookSession.RefreshCustomPages"/>;
    /// vanilla re-read every page on each search, EvenBetterHandbook indexes them once per build). Main thread. Never throws.
    /// </summary>
    private void RefreshDynamicPages()
    {
        if (Session is not { } session)
        {
            return;
        }
        try
        {
            if (!IsOpened())
            {
                session.RefreshCustomPages();
            }
        }
        catch (Exception ex)
        {
            if (once.First("refresh-custom-failed"))
            {
                logger.Warning("[EvenBetterHandbook] re-reading the custom handbook pages failed: {0}", ex);
            }
        }
    }

    private PlainHandbookDialog? Plain()
    {
        if (Session is not { } session)
        {
            // Without a world session (before LevelFinalize, after leaving the world) opening does nothing, as the API says; only a
            // runtime that failed (fell back to vanilla, or disposed) tells the player.
            if (fellBack || disposed)
            {
                capi.ShowChatMessage(HandbookText.L("unavailable"));
            }
            else
            {
                logger.VerboseDebug("[EvenBetterHandbook] the handbook window was asked for without a world session; ignored.");
            }
            return null;
        }
        return session.EnsureDialog();
    }

    /// <summary>
    /// Calls into a presenter. A presenter that throws is logged once and unregistered (the plain window takes over); returns
    /// <paramref name="failed"/> then.
    /// </summary>
    private T Call<T>(HandbookPresenter presenter, System.Func<T> call, T failed)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] the handbook presenter of {0} failed and is unregistered; EvenBetterHandbook's own window takes over: {1}",
                presenter.Owner, ex);
            Presenters.Remove(presenter);
            return failed;
        }
    }

    private bool OnHandbookHotkey(KeyCombination key) => OnHotkey(foreignHandbookHotkeys, key);

    private bool OnSelectionHotkey(KeyCombination key) => OnHotkey(foreignSelectionHotkeys, key);

    /// <summary>
    /// The <c>handbook</c> / <c>selectionhandbook</c> hotkeys (vanilla <c>OnSurvivalHandbookHotkey</c>): closes the open handbook, else
    /// opens it and, when an inventory slot with a stack is hovered (or, with Shift held, a block is targeted), opens that stack's page
    /// (falling back to the plain collectible's).
    /// <para>
    /// Precedence: another mod's handler that was registered for the hotkey before EvenBetterHandbook took it over (<paramref name="foreign"/>)
    /// runs first; when it handles the key (returns true, or opens / closes the handbook), EvenBetterHandbook does nothing more. That keeps a mod that took the key
    /// over working, and a wrapper that ends in vanilla's handler reaches EvenBetterHandbook through the stand-in dialog.
    /// </para>
    /// </summary>
    private bool OnHotkey(ActionConsumable<KeyCombination>[] foreign, KeyCombination key)
    {
        if (foreign.Length > 0)
        {
            bool wasOpen = Session?.Dialog?.IsOpened() ?? false;
            bool wasAnyOpen = IsOpened();
            bool handled = CallForeign(foreign, key);
            // A handler that opened or closed the handbook but returned false handled the key too: toggling now would undo it.
            if (handled || IsOpened() != wasAnyOpen)
            {
                // A wrapper that opened the handbook through vanilla's handler set the stand-in's ignoreNextKeyPress, not the window's.
                if (!wasOpen && Session?.Dialog is { } opened && opened.IsOpened())
                {
                    opened.ignoreNextKeyPress = true;
                }
                return true;
            }
        }
        try
        {
            if (IsOpened())
            {
                Close();
                return true;
            }
            Open(null);
            if (Presenter is null && Session?.Dialog is { } dialog)
            {
                dialog.ignoreNextKeyPress = true;
            }
            IClientWorldAccessor? world = capi.World;
            IClientPlayer? player = world?.Player;
            ItemStack? stack = player?.InventoryManager?.CurrentHoveredSlot?.Itemstack;
            if (key is { Shift: true } && world is not null && player?.CurrentBlockSelection?.Position is BlockPos pos)
            {
                stack = world.BlockAccessor.GetBlock(pos).OnPickBlock(world, pos);
            }
            if (stack?.Collectible is not null && IsOpened())
            {
                string code = VanillaHandbook.PageCodeToOpen(capi, stack);
                if (!OpenPage(code))
                {
                    OpenPage(VanillaHandbook.PageCodeForStack(new ItemStack(stack.Collectible)));
                }
            }
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] opening the handbook failed: {0}", ex);
        }
        return true;
    }

    /// <summary>
    /// The <c>handbook://</c> / <c>handbooksearch://</c> links. Precedence with another mod's handler registered for the protocol before
    /// EvenBetterHandbook took it over: <see cref="HandbookLinkRouting.Route"/> (EvenBetterHandbook follows tab and search links and page
    /// links to pages it has; the other mod's handler gets everything else).
    /// </summary>
    private void OnLink(LinkTextComponent comp)
    {
        try
        {
            HandbookLink link = HandbookLink.Parse(comp?.Href);
            Action<LinkTextComponent>[] foreign = link.Kind == HandbookLinkKind.Search
                || (link.Kind == HandbookLinkKind.None && (comp?.Href?.StartsWith(HandbookLink.SearchProtocol + "://", StringComparison.OrdinalIgnoreCase) ?? false))
                ? foreignSearchLinks
                : foreignHandbookLinks;
            bool known = link.Kind == HandbookLinkKind.Page && (Session?.Pages.Knows(link.Value) ?? false);
            if (HandbookLinkRouting.Route(link, known, foreign.Length > 0) == HandbookLinkRoute.Foreign)
            {
                CallForeign(foreign, comp!);
                return;
            }
            switch (link.Kind)
            {
                case HandbookLinkKind.Page:
                    OpenPage(link.Value);
                    break;
                case HandbookLinkKind.Tab:
                    SelectTab(link.Value);
                    break;
                case HandbookLinkKind.Search when link.HasSearchState:
                    OpenSearch(link.Value, link.Tab, link.Category, link.Scope);
                    break;
                case HandbookLinkKind.Search:
                    Open(link.Value);
                    break;
            }
        }
        catch (Exception ex)
        {
            if (once.First("link-failed"))
            {
                logger.Error("[EvenBetterHandbook] following a handbook link failed: {0}", ex);
            }
        }
    }

    // ---------- bookmarks ----------

    /// <summary>Bookmarks or un-bookmarks <paramref name="pageCode"/> (saved at once); raises Changed when it changed. Main thread.</summary>
    public void SetBookmarked(string? pageCode, bool bookmarked)
    {
        if (Bookmarks.Set(pageCode, bookmarked))
        {
            NotifyChanged();
            HandbookEvents.RaiseBookmarksChanged(pageCode!, bookmarked);
        }
    }

    // ---------- change notification ----------

    /// <summary>
    /// Increments whenever the build status (the public API's <c>GetStatus</c>) may have changed, also on every <see cref="Revision"/>
    /// change; progress alone (e.g. the component scan's) moves only this one. No event: polled. Process-wide like
    /// <see cref="Revision"/>: it never restarts with a new game session, so it never decreases. Any thread.
    /// </summary>
    public static long StatusRevision => Interlocked.Read(ref statusRevisionCounter);

    private static long revisionCounter;
    private static long statusRevisionCounter;

    /// <summary>Bumps <see cref="StatusRevision"/> only (a status change without a content change). Main thread.</summary>
    public void NotifyStatusChanged() => Interlocked.Increment(ref statusRevisionCounter);

    /// <summary>Bumps <see cref="Revision"/> (and <see cref="StatusRevision"/>) and raises <see cref="Changed"/>. Main thread.</summary>
    public void NotifyChanged()
    {
        Interlocked.Increment(ref revisionCounter);
        Interlocked.Increment(ref statusRevisionCounter);
        Action? handlers;
        lock (ChangedGate)
        {
            handlers = changed;
        }
        if (handlers is null)
        {
            return;
        }
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try
            {
                ((Action)d)();
            }
            catch (Exception ex)
            {
                if (once.First("changed-failed|" + d.Method.DeclaringType?.FullName))
                {
                    logger.Warning("[EvenBetterHandbook] a handbook Changed handler ({0}) failed: {1}", d.Method.DeclaringType?.FullName, ex);
                }
            }
        }
    }

    // ---------- end ----------

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        try
        {
            capi.Event.LevelFinalize -= OnLevelFinalize;
            capi.Event.LeftWorld -= OnLeftWorld;
            capi.Event.HotkeysChanged -= OnHotkeysChanged;
        }
        catch (Exception)
        {
            // The session's event bus may already be gone.
        }
        EndSession();
        DisposeAwaitingPages();
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
        Presenters.Clear();
        HandbookSuppression.Reset();
    }
}
