using System;
using System.Collections.Generic;
using System.Reflection;
using EvenBetterHandbook.Runtime;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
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
/// It is installed in vanilla's LevelFinalize slot (where vanilla constructs its dialog), so the field is never null for LevelFinalize
/// subscribers after vanilla's. Code that reads the vanilla dialog's page lists by reflection (e.g. Vastly Enough Items) finds
/// EvenBetterHandbook's pages there: <see cref="SetPages"/> fills <c>allHandbookPages</c>, <c>pageNumberByPageCode</c>,
/// <c>categoryCodes</c>, each page's <c>PageNumber</c> and <c>loadingPagesAsync</c> (true while EvenBetterHandbook's build runs) from
/// EvenBetterHandbook's page list, in place (the list and dictionary objects stay the same). The pages stay owned by
/// EvenBetterHandbook's session: the stand-in never disposes them, and its lists are emptied when the world session ends. Item pages
/// not built yet are EvenBetterHandbook's stub pages (a <see cref="GuiHandbookPage"/>, not a <see cref="GuiHandbookItemStackPage"/>)
/// until the build replaces them.
/// </para>
/// <para>
/// Limits: vanilla's non-virtual <c>Search</c> / <c>selectTab</c> / <c>ReloadPage</c> / <c>FilterItems</c> cannot be forwarded (they work
/// on vanilla's own composers, which this stand-in never builds; calling them is not supported). Vanilla's GUI scale watcher (registered
/// by the base constructor; it composes an overview, filters every page and disposes the shown ones) is removed again; if that fails,
/// <c>loadingPagesAsync</c> stays true so the watcher's filter touches no page.
/// </para>
/// </summary>
internal sealed class HandbookStandInDialog : GuiDialogSurvivalHandbook
{
    private const string GuiScaleSetting = "guiScale";

    private readonly HandbookRuntime runtime;
    private readonly ILogger logger;
    private readonly bool scaleWatcherRemoved;
    private bool disposed;
    private bool missingPagesFieldLogged;

    public HandbookStandInDialog(ICoreClientAPI capi, HandbookRuntime runtime, ILogger logger)
        : base(capi, () => new List<GuiHandbookPage>(), (_, _, _, _) => { })
    {
        this.runtime = runtime;
        this.logger = logger;
        // Like vanilla's dialog while its pages load; EvenBetterHandbook's build fills the lists (SetPages).
        loadingPagesAsync = true;
        scaleWatcherRemoved = RemoveScaleWatcher(capi);
        if (!scaleWatcherRemoved)
        {
            logger.VerboseDebug("[EvenBetterHandbook] the vanilla handbook dialog's GUI scale watcher was not found on the stand-in; its page lists are still filled, loadingPagesAsync stays true.");
        }
    }

    /// <summary>
    /// Removes the GUI scale watcher the base constructor registered (a compiler-generated instance method of
    /// <see cref="GuiDialogHandbook"/>'s constructor taking the new scale, VS 1.22.7 <c>&lt;.ctor&gt;b__20_0</c>; matched by shape, not by
    /// the exact name). On this stand-in it would filter EvenBetterHandbook's pages and dispose the shown ones. Never throws.
    /// </summary>
    private bool RemoveScaleWatcher(ICoreClientAPI capi)
    {
        try
        {
            foreach (MethodInfo method in typeof(GuiDialogHandbook).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!method.Name.StartsWith("<.ctor>", StringComparison.Ordinal) || method.ReturnType != typeof(void)
                    || method.GetParameters() is not { Length: 1 } parameters || parameters[0].ParameterType != typeof(float))
                {
                    continue;
                }
                var handler = (OnSettingsChanged<float>)Delegate.CreateDelegate(typeof(OnSettingsChanged<float>), this, method);
                if (capi.Settings.Float.RemoveWatcher(GuiScaleSetting, handler))
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            // Not removed: SetPages keeps loadingPagesAsync true. Once per stand-in (one per game session).
            logger.Warning("[EvenBetterHandbook] removing the vanilla handbook dialog's GUI scale watcher from the stand-in failed; loadingPagesAsync stays true: {0}",
                ex.Message);
        }
        return false;
    }

    // ---------- vanilla's page lists (for reflective readers) ----------

    /// <summary>
    /// Mirrors EvenBetterHandbook's page list into vanilla's fields (see the class summary): <paramref name="pages"/> in vanilla's order,
    /// <paramref name="customCategories"/> the custom pages' categories (tabs; "stack" is added like vanilla), <paramref name="loading"/>
    /// whether EvenBetterHandbook's build still runs. A page code several pages share maps to the later page (like vanilla). Main thread.
    /// </summary>
    public void SetPages(IReadOnlyList<GuiHandbookPage> pages, IReadOnlyList<string?> customCategories, bool loading)
    {
        if (disposed)
        {
            return;
        }
        if (VanillaHandbook.AllPages(this) is not { } all)
        {
            if (!missingPagesFieldLogged)
            {
                missingPagesFieldLogged = true;
                logger.Warning("[EvenBetterHandbook] the vanilla handbook dialog's page list (GuiDialogHandbook.allHandbookPages) was not found; mods that read it from the dialog see no pages.");
            }
            return;
        }
        all.Clear();
        pageNumberByPageCode.Clear();
        for (int i = 0; i < pages.Count; i++)
        {
            GuiHandbookPage page = pages[i];
            all.Add(page);
            page.PageNumber = i;
            string? code;
            try
            {
                code = page.PageCode;
            }
            catch (Exception)
            {
                code = null;
            }
            if (!string.IsNullOrEmpty(code))
            {
                pageNumberByPageCode[code] = i;
            }
        }
        var categories = new List<string>();
        foreach (string? category in customCategories)
        {
            if (!string.IsNullOrEmpty(category) && !categories.Contains(category))
            {
                categories.Add(category);
            }
        }
        if (!categories.Contains("stack"))
        {
            categories.Add("stack");
        }
        categoryCodes.Clear();
        categoryCodes.AddRange(categories);
        loadingPagesAsync = loading || !scaleWatcherRemoved;
    }

    /// <summary>Empties vanilla's page lists (the world session ended: its pages are disposed). Main thread.</summary>
    public void ClearPages()
    {
        VanillaHandbook.AllPages(this)?.Clear();
        pageNumberByPageCode.Clear();
        shownHandbookPages.Clear();
        loadingPagesAsync = true;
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

    /// <summary>
    /// Disposed by vanilla's mod system and by the game's loaded-dialog cleanup: only the first call does anything. The pages belong to
    /// EvenBetterHandbook's session (vanilla's Dispose disposes every page in its list), so the lists are emptied first.
    /// </summary>
    public override void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        ClearPages();
        base.Dispose();
    }
}
