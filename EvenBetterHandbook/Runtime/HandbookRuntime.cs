using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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

/// <summary>A registered skin presenter (public API <c>HandbookApi.RegisterPresenter</c>).</summary>
internal sealed record HandbookPresenter(string Owner, System.Func<bool> IsOpened, Action<string?> Open, System.Func<string, bool> OpenPage,
    Action<string> SelectTab, Action Close);

/// <summary>
/// EvenBetterHandbook for one game session (created in the mod system's StartClientSide when the config enables it): switches the
/// vanilla handbook build off (<see cref="HandbookSuppression"/>), takes over vanilla's hotkeys (<c>handbook</c> H,
/// <c>selectionhandbook</c> Shift+H) and link protocols (<c>handbook://</c>, <c>handbooksearch://</c>), creates the world's
/// <see cref="HandbookSession"/> at LevelFinalize (ended at LeftWorld / Dispose, replaced if LevelFinalize fires again), installs the
/// compat stand-in (<see cref="HandbookStandInDialog"/>) and <c>.debug reloadhandbook</c>, and routes every open / page / tab / close
/// request to the registered skin presenter or, without one, to the plain window. If the session cannot be created at LevelFinalize,
/// vanilla's handbook is restored for the session (its build runs, its hotkeys and links come back). Every handler contains its
/// exceptions. Main thread.
/// </summary>
internal sealed class HandbookRuntime : IDisposable
{
    public const string HandbookHotkey = "handbook";
    public const string SelectionHotkey = "selectionhandbook";

    /// <summary>Skin presenters (process-wide: a skin may register before the runtime starts; cleared when the session ends).</summary>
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

    /// <summary>The world's session (null before LevelFinalize, after leaving, or after a failed start).</summary>
    public HandbookSession? Session { get; private set; }

    /// <summary>The user's bookmarks (global, loaded on first use; they outlive the world's session).</summary>
    public HandbookBookmarkStore Bookmarks { get; }

    /// <summary>Increments whenever the session, its content, the bookmarks or the presenter changed (the public API's Revision).</summary>
    public long Revision { get; private set; }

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

    private void Hook()
    {
        capi.Input.SetHotKeyHandler(HandbookHotkey, OnHotkey);
        capi.Input.SetHotKeyHandler(SelectionHotkey, OnHotkey);
        Dictionary<string, Action<LinkTextComponent>> protocols = capi.LinkProtocols;
        protocols.TryGetValue(HandbookLink.PageProtocol, out previousHandbookLink);
        protocols.TryGetValue(HandbookLink.SearchProtocol, out previousSearchLink);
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
            ActionConsumable<KeyCombination> vanilla = VanillaHandbook.HotkeyHandler(system);
            capi.Input.SetHotKeyHandler(HandbookHotkey, vanilla);
            capi.Input.SetHotKeyHandler(SelectionHotkey, vanilla);
            RestoreLinkProtocols();
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] restoring the vanilla handbook hotkeys / links failed: {0}", ex.Message);
        }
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
        InstallStandIn();
        RegisterReloadCommand();
        BetterHandbookCompat.OnHandbookBuilt(capi, logger, once);
        HandbookPatchReport.Log(logger, once, config.RunForeignPagePatches);
        NotifyChanged();
    }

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

    /// <summary>Rebuilds every page (keeps the index until the new build replaced it). Main thread.</summary>
    public void Rebuild()
    {
        if (Session is not { } session)
        {
            return;
        }
        session.Rebuild();
        BetterHandbookCompat.OnHandbookBuilt(capi, logger, once);
        HandbookPatchReport.Log(logger, once, config.RunForeignPagePatches);
        NotifyChanged();
    }

    private void InstallStandIn()
    {
        if (standIn is not null)
        {
            return;
        }
        try
        {
            standIn = new HandbookStandInDialog(capi, this);
            VanillaHandbook.SetDialog(system, standIn);
            // Only so the tutorial pages, which close "the first loaded GuiDialogSurvivalHandbook", find it.
            capi.Gui.RegisterDialog(standIn);
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] the compat stand-in for vanilla's handbook dialog could not be installed; mods that open the vanilla dialog directly will not reach the handbook: {0}", ex);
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
            capi.ChatCommands.GetOrCreate("debug").BeginSub("reloadhandbook").WithDesc(HandbookText.L("command-reload-desc"))
                .HandleWith(_ =>
                {
                    try
                    {
                        capi.Assets.Reload(AssetCategory.config);
                        Lang.Load(capi.World.Logger, capi.Assets, capi.Settings.String["language"]);
                        Rebuild();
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
        fellBack = true;
        try
        {
            ActionConsumable<KeyCombination> vanilla = VanillaHandbook.HotkeyHandler(system);
            capi.Input.SetHotKeyHandler(HandbookHotkey, vanilla);
            capi.Input.SetHotKeyHandler(SelectionHotkey, vanilla);
            RestoreLinkProtocols();
            HandbookSuppression.Restore(system);
            NotifyChanged();
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] restoring the vanilla handbook failed too; the handbook is unavailable this session: {0}", ex);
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

    private HandbookPresenter? Presenter
    {
        get
        {
            SyncPresenter();
            return Presenters.Current;
        }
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
        if (Presenter is { } p && Call(p, () => { p.Open(searchText); return true; }, false))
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
        if (searchText is not null)
        {
            dialog.Search(searchText);
        }
    }

    /// <summary>Opens the handbook at <paramref name="pageCode"/>. False when the page is unknown (the window still opens).</summary>
    public bool OpenPage(string pageCode)
    {
        if (Presenter is { } p)
        {
            bool ok = false;
            if (Call(p, () => { ok = p.OpenPage(pageCode); return true; }, false))
            {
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

    /// <summary>Opens the handbook on the category tab <paramref name="categoryCode"/>.</summary>
    public void SelectTab(string categoryCode)
    {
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

    private PlainHandbookDialog? Plain()
    {
        if (Session is not { } session)
        {
            capi.ShowChatMessage(HandbookText.L("unavailable"));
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

    /// <summary>
    /// The <c>handbook</c> / <c>selectionhandbook</c> hotkeys (vanilla <c>OnSurvivalHandbookHotkey</c>): closes the open handbook, else
    /// opens it and, when an inventory slot with a stack is hovered (or, with Shift held, a block is targeted), opens that stack's page
    /// (falling back to the plain collectible's).
    /// </summary>
    private bool OnHotkey(KeyCombination key)
    {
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

    private void OnLink(LinkTextComponent comp)
    {
        try
        {
            HandbookLink link = HandbookLink.Parse(comp?.Href);
            switch (link.Kind)
            {
                case HandbookLinkKind.Page:
                    OpenPage(link.Value);
                    break;
                case HandbookLinkKind.Tab:
                    SelectTab(link.Value);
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
        }
    }

    // ---------- change notification ----------

    /// <summary>Bumps <see cref="Revision"/> and raises <see cref="Changed"/>. Main thread.</summary>
    public void NotifyChanged()
    {
        Revision++;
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
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
        Presenters.Clear();
        HandbookSuppression.Reset();
    }
}
