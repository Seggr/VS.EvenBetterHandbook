using System;
using System.Collections.Generic;
using EvenBetterHandbook.Runtime;
using Vintagestory.API.Client;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// The compat stand-in installed into vanilla's private <c>ModSystemSurvivalHandbook.dialog</c> field, so code that reaches for the
/// vanilla handbook dialog still works: mods reflecting <c>dialog.TryOpen</c> / <c>OpenDetailPageFor</c> (e.g. InfinitumCollections)
/// and the tutorial pages, which close "the first loaded <see cref="GuiDialogSurvivalHandbook"/>" when a tutorial starts. It is a
/// <see cref="GuiDialogSurvivalHandbook"/> whose page loading is switched off (<c>loadEntries</c>, <c>initCustomPages</c>,
/// <c>setupReloadCommand</c> overridden as no-ops, so the base constructors are cheap), and whose open / close / page calls forward to
/// EvenBetterHandbook's router (its plain window or a registered skin presenter). It never draws or takes input itself
/// (<c>ShouldReceive*</c> false, not focusable) and is registered in the game's loaded dialogs only so the tutorial can find it.
/// <para>
/// Limits: vanilla's non-virtual <c>Search</c> / <c>selectTab</c> / <c>ReloadPage</c> cannot be forwarded (they work on vanilla's own
/// composers, which this stand-in never builds; calling them is not supported). Vanilla's GUI scale watcher (registered by the base
/// constructor) still composes an empty, never shown overview on a scale change: harmless.
/// </para>
/// </summary>
internal sealed class HandbookStandInDialog : GuiDialogSurvivalHandbook
{
    private readonly HandbookRuntime runtime;
    private bool disposed;

    public HandbookStandInDialog(ICoreClientAPI capi, HandbookRuntime runtime)
        : base(capi, () => new List<GuiHandbookPage>(), (_, _, _, _) => { })
    {
        this.runtime = runtime;
    }

    // ---------- page loading off (called from the base constructors, before this class's fields are set) ----------

    protected override void loadEntries()
    {
    }

    protected override HashSet<string> initCustomPages() => new();

    protected override void setupReloadCommand(ICoreClientAPI capi)
    {
        // EvenBetterHandbook registers its own .debug reloadhandbook.
    }

    // ---------- forwarding ----------

    public override bool TryOpen() => TryOpen(true);

    public override bool TryOpen(bool withFocus)
    {
        runtime?.Open(null);
        return true;
    }

    public override bool TryClose()
    {
        runtime?.Close();
        return true;
    }

    public override bool IsOpened() => runtime?.IsOpened() ?? false;

    public override bool IsOpened(string dialogComposerName) => IsOpened();

    public override void Toggle()
    {
        if (IsOpened())
        {
            TryClose();
        }
        else
        {
            TryOpen();
        }
    }

    public override bool OpenDetailPageFor(string pageCode) => runtime?.OpenPage(pageCode) ?? false;

    // ---------- inert as a GUI ----------

    public override bool ShouldReceiveRenderEvents() => false;

    public override bool ShouldReceiveKeyboardEvents() => false;

    public override bool ShouldReceiveMouseEvents() => false;

    public override bool Focusable => false;

    public override void OnBlockTexturesLoaded()
    {
        // Vanilla would bind the "handbook" hotkey to this dialog's toggle here; EvenBetterHandbook owns that hotkey.
    }

    public override void OnGuiOpened()
    {
    }

    public override void OnGuiClosed()
    {
    }

    public override void OnRenderGUI(float deltaTime)
    {
    }

    /// <summary>Disposed by vanilla's mod system and by the game's loaded-dialog cleanup: only the first call does anything.</summary>
    public override void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        base.Dispose();
    }
}
