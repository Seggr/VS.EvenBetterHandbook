using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using EvenBetterHandbook.Search;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using HandbookTab = EvenBetterHandbook.Search.HandbookTab;
using VanillaTab = Vintagestory.GameContent.HandbookTab;

namespace EvenBetterHandbook.Ui;

/// <summary>
/// EvenBetterHandbook's own handbook window, used when no skin presenter is registered. Vanilla's survival handbook behaviour (VS
/// 1.22.7 <c>GuiDialogHandbook</c> / <c>GuiDialogSurvivalHandbook</c>) on one grid (<see cref="HandbookLayout"/>: a left column with
/// the category tabs and the Pause game switch under them at the same x and width; a main column with the top bar (search box with the
/// search options button inside it, category dropdown), the list or page well and the button row (Back, result count, Close Handbook);
/// the index status line in the title bar) with the plain vanilla look (vanilla dialog background, title bar, vertical tabs, text
/// input, icon button, dropdown, inset, flat list, scrollbar and small buttons). Differences from vanilla: the list comes from the
/// Lucene index, grouped (<see cref="HandbookSession.SearchGroups"/>: tutorials, title, component and text matches under small header rows; a browse lists tutorials first), is usable while the pages are
/// still being built, refreshes itself as the index grows (keeping the first row in view), can be narrowed to an item category and to
/// one searched field (both remembered in client settings), and the title bar shows how far the build is (nothing once it is ready).
/// <list type="bullet">
/// <item>Tabs: Tutorials, Everything, Bookmarks, the custom page categories, Blocks and Items; the selection is remembered in vanilla's client
/// setting <c>currentSurvivalHandbookCategoryCode</c>.</item>
/// <item>Detail pages compose themselves (<c>ComposePage</c>) with this window's <see cref="OpenDetailPageFor"/>.</item>
/// <item>History, Back, Overview, search links and the Pause game switch / pause rule as in vanilla.</item>
/// </list>
/// Toggle code <c>handbook</c> (H closes it while focused, like vanilla); the hotkey handlers themselves belong to the runtime.
/// Main thread.
/// </summary>
internal sealed class PlainHandbookDialog : GuiDialog
{
    public const string OverviewComposerKey = "evenbetterhandbook-overview";
    public const string DetailComposerKey = "evenbetterhandbook-detail";

    /// <summary>Vanilla's remembered category tab (client setting).</summary>
    public const string CategorySettingKey = "currentSurvivalHandbookCategoryCode";

    /// <summary>The remembered item category filter (client setting; empty = all categories).</summary>
    public const string ItemCategorySettingKey = "evenbetterhandbookItemCategory";

    /// <summary>
    /// The remembered search scope (client setting; a <see cref="HandbookSearchScopes"/> code or a custom scope's code, API contract 3).
    /// </summary>
    public const string SearchScopeSettingKey = "evenbetterhandbookSearchScope";

    /// <summary>Width of the search options popup list.</summary>
    private const float SearchOptionsMenuWidth = 160f;

    private const string TabsKey = "verticalTabs";
    private const string PauseKey = "pausegame";
    private const string SearchKey = "searchField";
    private const string TitleStatusKey = "titlestatus";

    /// <summary>The title bar status line's text top inside the title bar (centres vanilla's detail font like the title text).</summary>
    private const float TitleStatusTop = 8f;
    private const string CountKey = "count";
    private const string ListKey = "stacklist";
    private const string ScrollbarKey = "scrollbar";
    private const string BackKey = "backButton";
    private const string RichtextKey = "richtext";
    private const string BookmarkKey = "bookmark";
    private const string CategoryKey = "itemcategory";
    private const string SearchOptionsKey = "searchoptions";
    private const string SearchOptionsMenuKey = "searchoptionsmenu";
    private const string SearchOptionsHoverKey = "searchoptionshover";

    /// <summary>The search options button's icon (a gear drawn by <see cref="DrawSearchOptionsIcon"/>; vanilla has no options icon).</summary>
    private const string SearchOptionsIcon = "evenbetterhandbook-searchoptions";

    /// <summary>Width of the search options button's hover text.</summary>
    private const int SearchOptionsHoverWidth = 250;

    /// <summary>The result count's text top inside its button row cell (centres vanilla's detail font in a control-high row).</summary>
    private const float CountTextTop = 7f;

    private const long PollIntervalMs = 250;

    private readonly HandbookSession session;
    private readonly HandbookBrowseHistory history = new();
    private readonly List<IFlatListItem> shown = new();
    /// <summary>Per row of <see cref="shown"/>: the page code, or a header row's anchor key.</summary>
    private readonly List<string> shownKeys = new();
    private readonly Dictionary<HandbookTier, HandbookGroupHeaderRow> headers = new();
    private readonly HashSet<GuiHandbookPage> shownSet = new(ReferenceEqualityComparer.Instance);
    private GuiComposer? overview;
    private GuiComposer? detail;
    private GuiElement? detailPageElement;
    private GuiHandbookPage? detailPage;
    private string? detailCode;
    private IReadOnlyList<HandbookTab> tabs = Array.Empty<HandbookTab>();
    private string searchText = "";
    private string? category;
    private bool failureLogged;
    private int resultTotal;
    private string? itemCategory;
    /// <summary>The remembered scope code (<see cref="ActiveScope"/> is what the search uses).</summary>
    private string scopeCode = HandbookSearchScopes.All;
    private string[] categoryValues = { "" };
    private GuiElementListMenu? searchOptionsMenu;
    /// <summary>The search options button asked to open the list; opened once the press is fully handled (<see cref="OpenPendingSearchOptions"/>).</summary>
    private bool searchOptionsOpenPending;
    private long categoriesSeenRevision = -1;

    private long lastPollMs;
    private long lastStatusPollMs;
    private long lastFilterMs;
    private long seenRevision = -1;
    private int seenBookmarks = -1;
    private HandbookBuildStatusKind? seenKind;
    private long lastBookmarkSyncMs;
    private readonly CairoFont titleStatusFont = CairoFont.WhiteDetailText().WithOrientation(EnumTextOrientation.Right);
    /// <summary>The status line last fitted (<see cref="TitleStatus"/>), the width / GUI scale it was fitted to, and the fitted text.</summary>
    private string statusRaw = "";
    private float statusFitWidth = -1f;
    private float statusFitScale = -1f;
    private string statusShown = "";
    /// <summary>Width of the title bar status line (unscaled), set when a frame is composed.</summary>
    private float titleStatusWidth;
    /// <summary>The search text's right spacing (unscaled, clear of the search options button), set when the overview is composed.</summary>
    private float searchTextSpacing;

    public PlainHandbookDialog(ICoreClientAPI capi, HandbookSession session) : base(capi)
    {
        this.session = session;
        string? saved = capi.Settings.String[CategorySettingKey];
        category = string.IsNullOrEmpty(saved) ? null : saved;
        string? savedItemCategory = capi.Settings.String[ItemCategorySettingKey];
        itemCategory = string.IsNullOrWhiteSpace(savedItemCategory) ? null : savedItemCategory;
        string? savedScope = capi.Settings.String[SearchScopeSettingKey];
        scopeCode = string.IsNullOrWhiteSpace(savedScope) ? HandbookSearchScopes.All : savedScope;
    }

    public override string ToggleKeyCombinationCode => "handbook";

    public override double DrawOrder => 0.2;

    public override bool PrefersUngrabbedMouse => true;

    public override bool CaptureAllInputs() => false;

    public string DialogTitle => HandbookText.Game("Survival Handbook", "handbook-title");

    private static string PauseText => HandbookText.Game("Pause game", "pause-game");

    private bool ShowsPause => capi.IsSinglePlayer && !capi.OpenedToLan;

    /// <summary>Whether this window draws <paramref name="page"/> now (its list or its detail page).</summary>
    public bool Shows(GuiHandbookPage page) => shownSet.Contains(page) || ReferenceEquals(page, detailPage);

    public override void OnBlockTexturesLoaded()
    {
        // The "handbook" hotkey handler belongs to EvenBetterHandbook's runtime (vanilla would bind this dialog's toggle here).
    }

    // ---------- open / close ----------

    public override void OnGuiOpened()
    {
        if (TryComposeOverview())
        {
            Filter(resetScroll: true);
        }
        base.OnGuiOpened();
        try
        {
            if (ShowsPause && !capi.Settings.Bool["noHandbookPause"])
            {
                capi.PauseGame(true);
            }
        }
        catch (Exception ex)
        {
            LogFailure("the pause", ex);
        }
    }

    public override void OnGuiClosed()
    {
        history.Clear();
        searchText = "";
        try
        {
            shown.Clear();
            shownKeys.Clear();
            shownSet.Clear();
            detailPage = null;
            // Vanilla unpauses on close unless character creation is open.
            if (ShowsPause && !capi.Settings.Bool["noHandbookPause"] && !capi.OpenedGuis.OfType<GuiDialogCreateCharacter>().Any())
            {
                capi.PauseGame(false);
            }
        }
        catch (Exception ex)
        {
            LogFailure("closing", ex);
        }
        base.OnGuiClosed();
    }

    // ---------- composers ----------

    private static ElementBounds Placement()
        => ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.None).WithAlignment(EnumDialogArea.CenterFixed).WithFixedPosition(0.0, 70.0);

    private static ElementBounds B(HandbookRect r) => ElementBounds.Fixed(r.X, r.Y, r.Width, r.Height);

    private GuiTab[] BuildTabs(out int selected)
    {
        tabs = session.Tabs;
        selected = HandbookTabs.IndexOf(tabs, category);
        if (!string.Equals(tabs[selected].CategoryCode, category, StringComparison.Ordinal))
        {
            category = tabs[selected].CategoryCode;
        }
        var guiTabs = new GuiTab[tabs.Count];
        for (int i = 0; i < tabs.Count; i++)
        {
            guiTabs[i] = new VanillaTab
            {
                DataInt = i,
                Name = HandbookText.Tab(tabs[i].LangKey),
                // One contiguous column: vanilla's group gap before "Everything" (HandbookTab.GapBefore, 20 SCREEN pixels: the tabs
                // add PaddingTop unscaled) is left out here; the tabs sit inside the window, not hanging off its left edge as in vanilla.
                PaddingTop = 0,
                CategoryCode = tabs[i].CategoryCode,
            };
        }
        return guiTabs;
    }

    /// <summary>The Pause game switch's and the Bookmark switch's font: the button row's font (vanilla <c>AddSmallButton</c>).</summary>
    private static CairoFont SwitchFont() => CairoFont.SmallButtonText();

    /// <summary>
    /// The nav column width for <paramref name="guiTabs"/> (<see cref="HandbookLayout.NavColumnWidth"/>): as wide as vanilla's vertical
    /// tabs draw (measured with their font, vanilla <c>AddVerticalTabs</c>: detail text at 17), so they start on the column's left edge
    /// like the Pause game switch under them. <see cref="HandbookLayout.NavWidth"/> when it cannot be measured.
    /// </summary>
    private float NavColumnWidth(GuiTab[] guiTabs)
    {
        try
        {
            double scale = RuntimeEnv.GUIScale;
            CairoFont tabFont = CairoFont.WhiteDetailText().WithFontSize(17f);
            double widest = 0;
            foreach (GuiTab tab in guiTabs)
            {
                widest = Math.Max(widest, tabFont.GetTextExtents(tab.Name ?? "").Width);
            }
            double pause = ShowsPause ? SwitchFont().GetTextExtents(PauseText).Width : 0;
            return HandbookLayout.NavColumnWidth(widest, pause, scale);
        }
        catch (Exception ex)
        {
            LogFailure("the category tabs", ex);
            return HandbookLayout.NavWidth;
        }
    }

    /// <summary>
    /// Both pages' geometry: the default sizes with the nav column fitted to <paramref name="guiTabs"/> and the title bar status line kept
    /// clear of what a skin mod draws at the bar's right end (<see cref="TitleBarReserve"/>; asked at every compose, so a language or
    /// theme change is picked up by the next one).
    /// </summary>
    private HandbookGeometry Geometry(GuiTab[] guiTabs)
    {
        float nav = NavColumnWidth(guiTabs);
        HandbookGeometry g = HandbookLayout.Compute(navWidth: nav);
        float reserve = TitleBarReserve(g.Width, g.TitleStatus.Height);
        return reserve > HandbookLayout.TitleBarIconsWidth ? HandbookLayout.Compute(navWidth: nav, titleBarReserve: reserve) : g;
    }

    /// <summary>BetterUIX's event bus query for its title bar reserve (no reference: the strings are BetterUIX's public contract).</summary>
    private const string BetterUixTitleBarReserveEvent = "betteruix:title-bar-reserve";

    /// <summary>
    /// How much of this window's (vanilla) title bar BetterUIX occupies at the right end (unscaled; BetterUIX replaces vanilla's menu icon
    /// with a wider inline "Movable" label and switch): BetterUIX's <c>betteruix:title-bar-reserve</c> reply for a bar
    /// <paramref name="barWidth"/> x <paramref name="barHeight"/>. 0 without BetterUIX, without a reply, with its switch off or on any
    /// failure (the layout then keeps vanilla's icons free, <see cref="HandbookLayout.TitleBarIconsWidth"/>). Not a workaround: a plain
    /// cross-mod contract, nobody is wrong.
    /// </summary>
    private float TitleBarReserve(float barWidth, float barHeight)
    {
        try
        {
            var tree = new TreeAttribute();
            tree.SetFloat("width", barWidth);
            tree.SetFloat("height", barHeight);
            capi.Event.PushEvent(BetterUixTitleBarReserveEvent, tree);
            if (!tree.GetBool("handled") || !tree.HasAttribute("reserve"))
            {
                return 0f;
            }
            float reserve = (float)tree.GetDecimal("reserve");
            return float.IsFinite(reserve) && reserve > 0f ? reserve : 0f;
        }
        catch (Exception ex)
        {
            LogFailure("the title bar reserve", ex);
            return 0f;
        }
    }

    /// <summary>Background, title bar, category tabs and the Pause switch; leaves the composer inside the background's child elements.</summary>
    private GuiComposer BeginFrame(string key, HandbookGeometry g, GuiTab[] guiTabs, bool onDetail)
    {
        ElementBounds bg = ElementBounds.Fixed(0, 0, g.Width, g.Height);
        GuiComposer composer = capi.Gui.CreateCompo(key, Placement())
            .AddShadedDialogBG(bg)
            .AddDialogTitleBar(DialogTitle, () => TryClose())
            .BeginChildElements(bg)
            .AddVerticalTabs(guiTabs, B(g.Nav), (index, _) => OnTab(index, onDetail), TabsKey);
        // The index status line in the title bar, right-aligned before its icons, after the title text; updated in place (SyncTitleStatus).
        HandbookRect titleStatus = HandbookLayout.TitleStatusAfter(g.TitleStatus, TitleTextWidth());
        titleStatusWidth = titleStatus.Width;
        HandbookRect titleStatusText = titleStatus with { Y = titleStatus.Y + TitleStatusTop, Height = Math.Max(1f, titleStatus.Height - TitleStatusTop) };
        composer.AddDynamicText(TitleStatus(), titleStatusFont, B(titleStatusText), TitleStatusKey);
        if (ShowsPause)
        {
            composer.AddToggleButton(PauseText, SwitchFont(), OnTogglePause, B(g.Pause), PauseKey);
        }
        return composer;
    }

    private void FinishFrame(GuiComposer composer, int selected)
    {
        composer.GetVerticalTab(TabsKey)?.SetValue(selected, false);
        composer.GetToggleButton(PauseKey)?.SetValue(!capi.Settings.Bool["noHandbookPause"]);
    }

    /// <summary>
    /// Builds the overview composer. It becomes <see cref="overview"/> only after a successful <c>Compose()</c>; on failure the field
    /// is null (the same-name composer it replaced is already disposed by <c>CreateCompo</c>) and the exception propagates.
    /// </summary>
    private void ComposeOverview()
    {
        overview = null;
        searchOptionsMenu = null;
        searchOptionsOpenPending = false;
        GuiTab[] guiTabs = BuildTabs(out int selected);
        HandbookGeometry g = Geometry(guiTabs);
        GuiComposer composer = BeginFrame(OverviewComposerKey, g, guiTabs, onDetail: false);
        RegisterSearchOptionsIcon();

        HandbookRect count = g.ResultCount with { Y = g.ResultCount.Y + CountTextTop, Height = Math.Max(1f, g.ResultCount.Height - CountTextTop) };
        ElementBounds listBounds = B(g.List);
        ElementBounds listClip = listBounds.ForkBoundingParent();
        (string[] categoryCodes, string[] categoryNames) = VisibleCategoryOptions();
        categoryValues = categoryCodes;
        int categoryIndex = Math.Max(0, Array.IndexOf(categoryCodes, itemCategory ?? ""));
        List<(string Code, string Label)> scopes = HandbookSession.SearchScopes();
        string[] scopeCodes = scopes.Select(sc => sc.Code).ToArray();
        string[] scopeNames = scopes.Select(sc => sc.Label).ToArray();
        var optionsMenu = new GuiElementListMenu(capi, scopeCodes, scopeNames, Math.Max(0, Array.IndexOf(scopeCodes, ActiveScope)),
            OnSearchScopeSelected, B(HandbookLayout.SearchOptionsMenu(g, SearchOptionsMenuWidth)), CairoFont.WhiteSmallText(), false);
        composer
            // The composer hands a mouse press to its elements in the order they were added and stops at the first that handles it.
            // Icon button first (it sits inside the search box, over the input). Then the text input: a press in it focuses it, and
            // the open options list, which is focused while open, then loses the focus and closes (vanilla: an element after the one
            // that handled the press loses its focus). Then the options list: its bounds are the search box row
            // (HandbookLayout.SearchOptionsMenu), so its open list starts BELOW the search box and never covers the input, and it takes
            // no press while closed; it comes before the dropdown and the result list it opens over. The button does NOT open the list
            // inside its press: the composer goes on handing the same press to the elements after the one that handled it and takes
            // the focus from each of them, which would close the list again at once (OnSearchOptions / OpenPendingSearchOptions).
            // The input's text stops left of the button (SetSearchTextSpacing, between AddTextInput and Compose).
            .AddIconButton(SearchOptionsIcon, OnSearchOptions, B(g.SearchOptions), SearchOptionsKey)
            .AddTextInput(B(g.SearchInput), OnSearchChanged, CairoFont.WhiteSmallishText(), SearchKey);
        searchTextSpacing = HandbookLayout.SearchTextSpacing(g);
        SetSearchTextSpacing(composer.GetTextInput(SearchKey), searchTextSpacing);
        composer
            .AddInteractiveElement(optionsMenu, SearchOptionsMenuKey)
            // Takes no press (vanilla hover text), so its place in the press order does not matter.
            .AddAutoSizeHoverText(HandbookText.L("search-options"), CairoFont.WhiteDetailText(), SearchOptionsHoverWidth, B(g.SearchOptions), SearchOptionsHoverKey)
            .AddDropDown(categoryCodes, categoryNames, categoryIndex, OnItemCategoryChanged, B(g.CategoryFilter), CairoFont.WhiteSmallText(), CategoryKey)
            .AddDynamicText("", CairoFont.WhiteDetailText().WithOrientation(EnumTextOrientation.Center), B(count), CountKey)
            .AddInset(B(g.ListWell), 3)
            .BeginClip(listClip)
            .AddInteractiveElement(new HandbookFlatList(capi, listBounds, OnListClick, shown), ListKey)
            .EndClip()
            .AddVerticalScrollbar(OnOverviewScroll, B(g.ListScrollbar), ScrollbarKey)
            .AddSmallButton(Lang.Get("general-back"), OnBack, B(g.Back), EnumButtonStyle.Normal, BackKey)
            .AddSmallButton(HandbookText.Game("Close Handbook", "close-handbook"), OnCloseButton, B(g.CloseHandbook))
            .EndChildElements()
            .Compose();
        overview = composer;
        searchOptionsMenu = optionsMenu;
        FinishFrame(composer, selected);
        SyncCategoryEnabled();
        GuiElementTextInput search = composer.GetTextInput(SearchKey);
        SetSearchPlaceholder(search);
        search.SetValue(searchText);
        if (composer.GetFlatList(ListKey) is { } list)
        {
            composer.GetScrollbar(ScrollbarKey).SetHeights(g.List.Height, (float)list.insideBounds.fixedHeight);
        }
        composer.FocusElement(search.TabIndex);
    }

    /// <summary>
    /// <see cref="ComposeOverview"/> contained: false (logged) when it failed; <see cref="overview"/> is then null and the next frame
    /// closes the dialog (closing from inside <c>TryOpen</c> would leave the game's open-dialog list inconsistent).
    /// </summary>
    private bool TryComposeOverview()
    {
        try
        {
            ComposeOverview();
            return true;
        }
        catch (Exception ex)
        {
            overview = null;
            LogFailure("the overview", ex);
            return false;
        }
    }

    /// <summary>
    /// The category dropdown's values and names: "All categories" (value "") first, then the item categories with item pages and the
    /// mod categories (<see cref="HandbookSession.Categories"/>). The remembered category is kept while the build runs even when no page offers it yet
    /// (BetterUIX's rule); once the build is done a category nobody offers is dropped.
    /// </summary>
    private (string[] Codes, string[] Names) CategoryOptions()
    {
        IReadOnlyList<(string Code, string Label)> categories = Array.Empty<(string, string)>();
        try
        {
            categories = session.Categories();
        }
        catch (Exception ex)
        {
            LogFailure("the item categories", ex);
        }
        var codes = new List<string>(categories.Count + 2) { "" };
        var names = new List<string>(categories.Count + 2) { HandbookText.L("category-all") };
        foreach ((string code, string label) in categories)
        {
            codes.Add(code);
            names.Add(label);
        }
        if (itemCategory is { } current && !codes.Contains(current))
        {
            if (session.Builder.Plan.IsBuilding || session.Builder.Plan.ComponentsPending)
            {
                codes.Add(current);
                names.Add(session.CategoryLabel(current));
            }
            else
            {
                itemCategory = null;
                capi.Settings.String[ItemCategorySettingKey] = "";
            }
        }
        return (codes.ToArray(), names.ToArray());
    }

    /// <summary>
    /// <see cref="CategoryOptions"/> as the dropdown shows them on the current tab (<see cref="HandbookItemCategories.ShowsOn"/>): on
    /// Guides only "All categories" and the mod categories, the item categories would keep every guide. The remembered selection is not
    /// changed by the tab: a remembered item category shows as "All categories" on Guides and is back on the other tabs.
    /// </summary>
    private (string[] Codes, string[] Names) VisibleCategoryOptions()
    {
        (string[] codes, string[] names) = CategoryOptions();
        var visibleCodes = new List<string>(codes.Length);
        var visibleNames = new List<string>(codes.Length);
        for (int i = 0; i < codes.Length; i++)
        {
            if (HandbookItemCategories.ShowsOn(category, codes[i]))
            {
                visibleCodes.Add(codes[i]);
                visibleNames.Add(names[i]);
            }
        }
        return (visibleCodes.ToArray(), visibleNames.ToArray());
    }

    /// <summary>The item category the list is filtered by now: the selection, on the tabs the filter applies to.</summary>
    private string? ActiveItemCategory => HandbookItemCategories.AppliesTo(category) ? itemCategory : null;

    private void SyncCategoryEnabled()
    {
        if (overview?.GetDropDown(CategoryKey) is { } dropdown)
        {
            bool enabled = HandbookItemCategories.AppliesTo(category) && categoryValues.Length > 1;
            dropdown.Enabled = enabled;
            // Vanilla 1.22.7 GuiElementDropDown.Enabled recomposes the shown value BEFORE it stores the new state, and that compose sets
            // Font.Color alpha to 0.35 while the OLD state is disabled and never sets it back. So disabled -> enabled (the dropdown is
            // disabled while the build has no categories yet, or on a tab the filter does not apply to) leaves the font dimmed for
            // good, and the list menu shares that CairoFont instance: the open list and the shown value then draw greyed out, unlike
            // the search options list. Undo it once enabled and recompose the shown value (the list recomposes when it opens).
            if (enabled && dropdown.Font.Color[3] != GuiStyle.DialogDefaultTextColor[3])
            {
                dropdown.Font.Color[3] = GuiStyle.DialogDefaultTextColor[3];
                dropdown.SetSelectedIndex(dropdown.listMenu.SelectedIndex);
            }
        }
    }

    /// <summary>
    /// While the overview shows: the dropdown follows the categories as item pages arrive and the tab (<see cref="VisibleCategoryOptions"/>;
    /// the selection is kept). False when it could not sync now (no overview, or the dropdown's list is open): the caller retries later.
    /// </summary>
    private bool SyncCategoryOptions()
    {
        if (overview?.GetDropDown(CategoryKey) is not { } dropdown || dropdown.listMenu.IsOpened)
        {
            return false;
        }
        string? before = itemCategory;
        (string[] codes, string[] names) = VisibleCategoryOptions();
        if (!codes.SequenceEqual(categoryValues, StringComparer.Ordinal))
        {
            categoryValues = codes;
            dropdown.SetList(codes, names);
            dropdown.SetSelectedIndex(Math.Max(0, Array.IndexOf(codes, itemCategory ?? "")));
            SyncCategoryEnabled();
        }
        if (!string.Equals(before, itemCategory, StringComparison.Ordinal))
        {
            capi.Settings.String[ItemCategorySettingKey] = itemCategory ?? "";
            Filter(resetScroll: true);
        }
        return true;
    }

    private void OnItemCategoryChanged(string code, bool selected)
    {
        try
        {
            string? value = string.IsNullOrEmpty(code) ? null : code;
            if (string.Equals(value, itemCategory, StringComparison.Ordinal))
            {
                return;
            }
            itemCategory = value;
            capi.Settings.String[ItemCategorySettingKey] = value ?? "";
            Filter(resetScroll: true);
        }
        catch (Exception ex)
        {
            LogFailure("the item category", ex);
        }
    }

    private string SearchPlaceholder() => ActiveScope == HandbookSearchScopes.All
        ? HandbookText.Game("Search...", "search-placeholder")
        : HandbookText.L("search-placeholder-scoped", ScopeLabel(ActiveScope));

    /// <summary>
    /// The scope the search uses: the remembered one when it exists (a built-in scope, or a custom scope registered now), else Everything
    /// (the remembered code is kept: a mod may register its scope later).
    /// </summary>
    private string ActiveScope => HandbookSession.SearchScopes().Any(sc => string.Equals(sc.Code, scopeCode, StringComparison.Ordinal))
        ? scopeCode
        : HandbookSearchScopes.All;

    /// <summary>The label of the scope <paramref name="code"/> (<see cref="HandbookSession.SearchScopes"/>), else the code.</summary>
    private static string ScopeLabel(string code)
    {
        foreach ((string known, string label) in HandbookSession.SearchScopes())
        {
            if (string.Equals(known, code, StringComparison.Ordinal))
            {
                return label;
            }
        }
        return code;
    }

    /// <summary>
    /// Sets the search placeholder (<see cref="SearchPlaceholder"/>) ellipsized to the input's inner width less the scaled
    /// <see cref="searchTextSpacing"/>: vanilla draws the placeholder unclipped (VS 1.22.7 <c>GuiElementTextInput</c> renders its texture
    /// 3 px right of the inner left edge with no scissor), so a long scoped placeholder would run under the search options button. Call
    /// after <c>Compose</c> (the bounds must be calculated); the overview recomposes on a GUI scale change, which refits it.
    /// </summary>
    private void SetSearchPlaceholder(GuiElementTextInput search)
    {
        string text = SearchPlaceholder();
        try
        {
            // 3 px: vanilla's placeholder offset from the inner left edge (screen pixels, not scaled).
            double max = search.Bounds.InnerWidth - GuiElement.scaled(searchTextSpacing) - 3.0;
            CairoFont font = search.Font ?? CairoFont.WhiteSmallishText();
            text = HandbookTextFit.Ellipsize(text, max, t => font.GetTextExtents(t).XAdvance);
        }
        catch (Exception ex)
        {
            LogFailure("the search placeholder", ex);
        }
        search.SetPlaceHolderText(text);
    }

    /// <summary>
    /// The search options button: closes the scope list when it is open, else asks for it to open under the button
    /// (<see cref="OpenPendingSearchOptions"/>, once the press is fully handled).
    /// Opening it here would not last: VS 1.22.7 <c>GuiComposer.OnMouseDown</c> hands the press to every interactive element in the
    /// order they were added and, once one has handled it, calls <c>OnFocusLost</c> on every later element that has the focus. The
    /// list comes after this button and closes in <c>OnFocusLost</c>, so a list opened and focused in this handler was closed again by
    /// the same press (the button seemed to do nothing).
    /// </summary>
    private void OnSearchOptions(bool on)
    {
        try
        {
            if (searchOptionsMenu is not { } menu || overview is null)
            {
                return;
            }
            if (menu.IsOpened)
            {
                searchOptionsOpenPending = false;
                overview.UnfocusOwnElements();
                return;
            }
            searchOptionsOpenPending = true;
        }
        catch (Exception ex)
        {
            LogFailure("the search options", ex);
        }
    }

    /// <summary>
    /// Opens the scope list the search options button asked for (<see cref="OnSearchOptions"/>): after the composer's press handling
    /// (<see cref="OnMouseDown"/>) or, for the keyboard, on the next frame. The list is a vanilla list menu: focused while open, it closes
    /// when it loses the focus (a press anywhere else in the window).
    /// </summary>
    private void OpenPendingSearchOptions()
    {
        if (!searchOptionsOpenPending)
        {
            return;
        }
        searchOptionsOpenPending = false;
        try
        {
            if (searchOptionsMenu is not { } menu || overview is null || !ReferenceEquals(SingleComposer, overview) || menu.IsOpened)
            {
                return;
            }
            menu.SetSelectedIndex(Math.Max(0, HandbookSession.SearchScopes().FindIndex(sc => string.Equals(sc.Code, ActiveScope, StringComparison.Ordinal))));
            menu.Open();
            overview.FocusElement(menu.TabIndex);
        }
        catch (Exception ex)
        {
            LogFailure("the search options", ex);
        }
    }

    public override void OnMouseDown(MouseEvent args)
    {
        base.OnMouseDown(args);
        OpenPendingSearchOptions();
    }

    /// <summary>Registers the search options icon with the client's icon set (idempotent; <see cref="DrawSearchOptionsIcon"/>).</summary>
    private void RegisterSearchOptionsIcon()
    {
        try
        {
            capi.Gui.Icons.CustomIcons[SearchOptionsIcon] = DrawSearchOptionsIcon;
        }
        catch (Exception ex)
        {
            LogFailure("the search options icon", ex);
        }
    }

    /// <summary>The search options icon: a gear (<see cref="HandbookIconShapes.GearOutline"/> with its hole), filled in the button's text colour.</summary>
    private static void DrawSearchOptionsIcon(Cairo.Context ctx, int x, int y, float width, float height, double[] rgba)
    {
        IReadOnlyList<(double X, double Y)> outline = HandbookIconShapes.GearOutline(x, y, width, height);
        if (outline.Count == 0)
        {
            return;
        }
        (double hx, double hy, double hr) = HandbookIconShapes.GearHole(x, y, width, height);
        ctx.Save();
        ctx.NewPath();
        ctx.MoveTo(outline[0].X, outline[0].Y);
        for (int i = 1; i < outline.Count; i++)
        {
            ctx.LineTo(outline[i].X, outline[i].Y);
        }
        ctx.ClosePath();
        ctx.NewSubPath();
        ctx.Arc(hx, hy, hr, 0, 2 * Math.PI);
        ctx.ClosePath();
        ctx.FillRule = Cairo.FillRule.EvenOdd;
        double[] color = rgba is { Length: >= 4 } ? rgba : GuiStyle.DialogDefaultTextColor;
        ctx.SetSourceRGBA(color[0], color[1], color[2], color[3]);
        ctx.Fill();
        ctx.Restore();
    }

    private void OnSearchScopeSelected(string code, bool selected)
    {
        try
        {
            string value = string.IsNullOrEmpty(code) ? HandbookSearchScopes.All : code;
            if (string.Equals(value, ActiveScope, StringComparison.Ordinal))
            {
                return;
            }
            scopeCode = value;
            capi.Settings.String[SearchScopeSettingKey] = value;
            if (overview?.GetTextInput(SearchKey) is { } search)
            {
                SetSearchPlaceholder(search);
                overview.FocusElement(search.TabIndex);
            }
            Filter(resetScroll: true);
        }
        catch (Exception ex)
        {
            LogFailure("the search scope", ex);
        }
    }

    private void ComposeDetail()
    {
        HandbookHistoryEntry? entry = history.Top;
        if (entry?.PageCode is not { } code)
        {
            return;
        }
        GuiHandbookPage? page = session.Pages.Materialize(code);
        if (page is null)
        {
            history.Back();
            return;
        }
        GuiTab[] guiTabs = BuildTabs(out int selected);
        HandbookGeometry g = Geometry(guiTabs);

        capi.World?.FrameProfiler?.Mark("evenbetterhandbook-opendetailpage-1");
        // CreateCompo disposes the previous composer of this name: drop our reference first, assign after a successful compose.
        detail = null;
        detailPageElement = null;
        detailPage = null;
        detailCode = null;
        GuiComposer composer = BeginFrame(DetailComposerKey, g, guiTabs, onDetail: true);
        // Header row: the Bookmark switch (pressed = bookmarked), like vanilla's Pause game switch.
        composer.AddToggleButton(HandbookText.L("bookmark"), SwitchFont(), OnToggleBookmark, B(g.Bookmark), BookmarkKey);
        composer.AddInset(B(g.PageWell), 3);
        ElementBounds textBounds = B(g.Page);
        ElementBounds clip = textBounds.ForkBoundingParent();
        composer.BeginClip(clip);
        page.ComposePage(composer, textBounds, session.AllStacks, OpenDetailPageFor);
        GuiElement pageElement = composer.LastAddedElement;
        composer.EndClip()
            .AddVerticalScrollbar(OnDetailScroll, B(g.PageScrollbar), ScrollbarKey)
            .AddSmallButton(Lang.Get("general-back"), OnBack, B(g.Back))
            .AddSmallButton(HandbookText.Game("handbook-overview", "overview"), OnOverviewButton, B(g.Overview))
            .AddSmallButton(HandbookText.Game("general-close", "close"), OnCloseButton, B(g.Close))
            .EndChildElements()
            .Compose();
        detail = composer;
        detailPageElement = pageElement;
        detailPage = page;
        detailCode = code;
        FinishFrame(composer, selected);
        // Public API event (contract 3): every page this window shows (list clicks, links, Back, API opens).
        HandbookEvents.RaisePageOpened(code);
        composer.GetToggleButton(BookmarkKey)?.SetValue(session.Runtime.Bookmarks.Contains(code));
        capi.World?.FrameProfiler?.Mark("evenbetterhandbook-opendetailpage-compose");

        float pageHeight = (float)pageElement.Bounds.fixedHeight;
        string text = searchText;
        float pos = HandbookLayout.InitialPageScroll(entry.PosY, pageHeight, g.Page.Height, () => page.GetSearchTextPosRel(text));
        GuiElementScrollbar scrollbar = composer.GetScrollbar(ScrollbarKey);
        scrollbar.SetHeights(g.Page.Height, pageHeight);
        scrollbar.CurrentYPosition = pos;
        OnDetailScroll(pos);
    }

    // ---------- list ----------

    /// <summary>
    /// Vanilla <c>FilterItems</c> over the index, grouped (<see cref="HandbookSession.SearchGroups"/>): the current tab's category, the
    /// item category (on the tabs it applies to), the search scope and the search text (empty: tutorials, then vanilla's page order),
    /// duplicates left out; a header row above each group (none for a plain browse). Without <paramref name="resetScroll"/> the first row
    /// in view stays in place (<see cref="HandbookListAnchor"/>).
    /// </summary>
    /// <param name="resetScroll">Scroll to the top (else the first row in view stays).</param>
    /// <param name="report">Report the executed search to the public API's SearchChanged event (not for a re-filter of the same search
    /// because the index changed).</param>
    /// <param name="typed">The search text was typed (the event waits until the typing pauses).</param>
    private void Filter(bool resetScroll, bool report = true, bool typed = false)
    {
        string[] oldKeys = resetScroll ? Array.Empty<string>() : shownKeys.ToArray();
        float oldScroll = !resetScroll && overview?.GetScrollbar(ScrollbarKey) is { } bar ? bar.CurrentYPosition : 0f;
        shown.Clear();
        shownKeys.Clear();
        shownSet.Clear();
        resultTotal = 0;
        try
        {
            (List<(HandbookTier Tier, List<GuiHandbookPage> Pages)> groups, int total) =
                session.SearchGroups(searchText, category, ActiveItemCategory, ActiveScope, 0);
            bool withHeaders = HandbookTiers.ShowHeaders(groups.Select(gr => gr.Tier).ToList());
            foreach ((HandbookTier tier, List<GuiHandbookPage> pages) in groups)
            {
                if (withHeaders)
                {
                    HandbookGroupHeaderRow header = Header(tier);
                    shown.Add(header);
                    shownKeys.Add(header.Key);
                }
                foreach (GuiHandbookPage page in pages)
                {
                    shown.Add(page);
                    shownKeys.Add(page.PageCode);
                    shownSet.Add(page);
                }
            }
            resultTotal = total;
        }
        catch (Exception ex)
        {
            LogFailure("the search", ex);
        }
        if (report)
        {
            HandbookEvents.ObserveSearch(new HandbookSearchState(searchText, category, ActiveItemCategory, ActiveScope),
                capi.ElapsedMilliseconds, immediate: !typed);
        }
        lastFilterMs = capi.ElapsedMilliseconds;
        seenRevision = session.Revision;
        seenBookmarks = session.Runtime.Bookmarks.Revision;
        seenKind = SafeKind();
        if (overview is null)
        {
            return;
        }
        overview.GetDynamicText(CountKey)?.SetNewText(HandbookText.ResultCount(resultTotal));
        if (overview.GetFlatList(ListKey) is not { } list)
        {
            return;
        }
        list.CalcTotalHeight();
        GuiElementScrollbar scrollbar = overview.GetScrollbar(ScrollbarKey);
        scrollbar.SetHeights(HandbookLayout.DefaultListHeight, (float)list.insideBounds.fixedHeight);
        scrollbar.CurrentYPosition = resetScroll
            ? 0f
            : HandbookListAnchor.Keep(oldKeys, shownKeys, oldScroll, HandbookLayout.DefaultListHeight);
        OnOverviewScroll(scrollbar.CurrentYPosition);
    }

    /// <summary>
    /// The header row of <paramref name="tier"/> (one per group, kept across re-filters; a custom scope's group is labelled with the scope's
    /// name and made again when the scope changed).
    /// </summary>
    private HandbookGroupHeaderRow Header(HandbookTier tier)
    {
        string label = tier == HandbookTier.Scope ? ScopeLabel(ActiveScope) : Lang.Get(HandbookTierCodes.LangKey(tier));
        if (!headers.TryGetValue(tier, out HandbookGroupHeaderRow? header) || !string.Equals(header.Label, label, StringComparison.Ordinal))
        {
            header?.Dispose();
            header = new HandbookGroupHeaderRow(tier, label);
            headers[tier] = header;
        }
        return header;
    }

    private void OnSearchChanged(string text)
    {
        if (string.Equals(text, searchText, StringComparison.Ordinal))
        {
            return;
        }
        searchText = text ?? "";
        Filter(resetScroll: true, typed: true);
    }

    private void OnListClick(int index)
    {
        if (index < 0 || index >= shownKeys.Count || shown[index] is HandbookGroupHeaderRow)
        {
            return;
        }
        history.PushListClick(shownKeys[index]);
        TryComposeDetail();
    }

    private void OnOverviewScroll(float value)
    {
        if (overview?.GetFlatList(ListKey) is { } list)
        {
            list.insideBounds.fixedY = 3f - value;
            list.insideBounds.CalcWorldBounds();
        }
    }

    private void OnDetailScroll(float value)
    {
        if (detail is null)
        {
            return;
        }
        GuiElement? page = detail.GetElement(RichtextKey) ?? detailPageElement;
        if (page is null)
        {
            return;
        }
        page.Bounds.fixedY = 3f - value;
        page.Bounds.CalcWorldBounds();
        if (history.Top is { IsSearch: false } top && detail.GetElement(ScrollbarKey) is GuiElementScrollbar bar)
        {
            top.PosY = bar.CurrentYPosition;
        }
    }

    // ---------- navigation (vanilla semantics) ----------

    /// <summary>
    /// Vanilla <c>OpenDetailPageFor</c> (links, item slots in pages, the hotkey): false when the page is unknown; the same page already
    /// on top stays as it is.
    /// </summary>
    public bool OpenDetailPageFor(string pageCode)
    {
        capi.Gui.PlaySound("menubutton_press");
        if (string.IsNullOrEmpty(pageCode) || !session.Pages.Knows(pageCode))
        {
            return false;
        }
        if (!history.PushPage(pageCode))
        {
            return true;
        }
        return TryComposeDetail();
    }

    private bool TryComposeDetail()
    {
        try
        {
            ComposeDetail();
            return !history.ShowsOverview;
        }
        catch (Exception ex)
        {
            LogFailure("a page", ex);
            detail?.Dispose();
            detail = null;
            detailPageElement = null;
            detailPage = null;
            history.Clear();
            return false;
        }
    }

    /// <summary>Vanilla <c>Search(text)</c> (<c>handbooksearch://</c> links): all categories, the text in the search box.</summary>
    public void Search(string text)
    {
        text ??= "";
        category = null;
        if (overview is null && !TryComposeOverview())
        {
            return;
        }
        if (history.PushSearch(text))
        {
            capi.Gui.PlaySound("menubutton_press");
        }
        SyncOverviewTab();
        SetSearchBox(text);
    }

    /// <summary>
    /// Public API contract 3 <c>OpenSearch</c> (and <c>handbooksearch://?...</c> links): the overview with the search text
    /// <paramref name="query"/> (null: keep the current text), on the tab <paramref name="tab"/> (null: keep; "": Everything), with the
    /// category filter <paramref name="itemCategoryCode"/> (null: keep; "": none) and the search scope <paramref name="scopeCode"/> (null:
    /// keep; "": Everything). Unknown codes are ignored (debug log): a tab must be one of the window's tabs, a category one
    /// <see cref="HandbookSession.Categories"/> offers (any code while the build still runs), a scope one of
    /// <see cref="HandbookSession.SearchScopes"/> (built-in or registered). Pushes a history step like <see cref="Search"/>; the choices are remembered like the
    /// user's own.
    /// </summary>
    public void OpenSearch(string? query, string? tab, string? itemCategoryCode, string? scopeCode)
    {
        if (overview is null && !TryComposeOverview())
        {
            return;
        }
        if (tab is not null)
        {
            string? code = tab.Length == 0 ? null : tab;
            if (code is null || session.Tabs.Any(t => string.Equals(t.CategoryCode, code, StringComparison.Ordinal)))
            {
                category = code;
                capi.Settings.String[CategorySettingKey] = code ?? "";
            }
            else
            {
                session.Logger.VerboseDebug("[EvenBetterHandbook] OpenSearch: unknown tab code {0} ignored.", code);
            }
        }
        if (itemCategoryCode is not null)
        {
            string? code = itemCategoryCode.Length == 0 ? null : itemCategoryCode;
            if (code is null || session.Builder.Plan.IsBuilding || session.Categories().Any(c => string.Equals(c.Code, code, StringComparison.Ordinal)))
            {
                itemCategory = code;
                capi.Settings.String[ItemCategorySettingKey] = code ?? "";
            }
            else
            {
                session.Logger.VerboseDebug("[EvenBetterHandbook] OpenSearch: unknown category code {0} ignored.", code);
            }
        }
        if (scopeCode is not null)
        {
            if (scopeCode.Length == 0 || HandbookSession.SearchScopes().Any(sc => string.Equals(sc.Code, scopeCode, StringComparison.Ordinal)))
            {
                this.scopeCode = scopeCode.Length == 0 ? HandbookSearchScopes.All : scopeCode;
                capi.Settings.String[SearchScopeSettingKey] = this.scopeCode;
                if (overview?.GetTextInput(SearchKey) is { } search)
                {
                    SetSearchPlaceholder(search);
                }
            }
            else
            {
                session.Logger.VerboseDebug("[EvenBetterHandbook] OpenSearch: unknown search scope {0} ignored.", scopeCode);
            }
        }
        string text = query ?? searchText;
        if (history.PushSearch(text))
        {
            capi.Gui.PlaySound("menubutton_press");
        }
        // The dropdown follows the tab (its entries) and the selection.
        if (!SyncCategoryOptions())
        {
            categoriesSeenRevision = -1;
        }
        overview?.GetDropDown(CategoryKey)?.SetSelectedIndex(Math.Max(0, Array.IndexOf(categoryValues, itemCategory ?? "")));
        SyncOverviewTab();
        SetSearchBox(text);
    }

    /// <summary>A <c>handbook://tab-{code}</c> link (vanilla <c>selectTab</c>); a detail page on top is closed so the tab shows.</summary>
    public void SelectTabFromLink(string code)
    {
        history.Clear();
        SelectCategory(code);
        SyncOverviewTab();
    }

    private void OnTab(int index, bool onDetail)
    {
        try
        {
            if (index < 0 || index >= tabs.Count)
            {
                return;
            }
            if (onDetail)
            {
                history.Clear();
            }
            SelectCategory(tabs[index].CategoryCode);
            SyncOverviewTab();
        }
        catch (Exception ex)
        {
            LogFailure("a tab", ex);
        }
    }

    private void SelectCategory(string? code)
    {
        category = code;
        capi.Settings.String[CategorySettingKey] = code ?? "";
        // The dropdown's entries depend on the tab (Guides hides the item categories); retried by the poll when it cannot sync now.
        if (!SyncCategoryOptions())
        {
            categoriesSeenRevision = -1;
        }
        SyncCategoryEnabled();
        Filter(resetScroll: true);
    }

    private void SyncOverviewTab()
    {
        if (overview?.GetVerticalTab(TabsKey) is { } nav && tabs.Count > 0)
        {
            nav.SetValue(HandbookTabs.IndexOf(tabs, category), false);
        }
        SyncCategoryEnabled();
    }

    private void SetSearchBox(string text)
    {
        // Set first: the input's change callback then sees no change and does not filter a second time.
        searchText = text;
        overview?.GetTextInput(SearchKey)?.SetValue(text);
        Filter(resetScroll: true);
    }

    private bool OnBack()
    {
        try
        {
            if (history.Count == 0)
            {
                return true;
            }
            HandbookHistoryEntry? top = history.Back();
            if (top is null)
            {
                return true;
            }
            if (top.IsSearch)
            {
                Search(top.SearchText!);
            }
            else
            {
                TryComposeDetail();
            }
        }
        catch (Exception ex)
        {
            LogFailure("Back", ex);
        }
        return true;
    }

    private bool OnOverviewButton()
    {
        history.Clear();
        return true;
    }

    private bool OnCloseButton()
    {
        TryClose();
        return true;
    }

    private void OnTogglePause(bool on)
    {
        try
        {
            capi.PauseGame(on);
            capi.Settings.Bool["noHandbookPause"] = !on;
        }
        catch (Exception ex)
        {
            LogFailure("the pause switch", ex);
        }
    }

    // ---------- frame ----------

    public override void OnRenderGUI(float deltaTime)
    {
        try
        {
            GuiComposer? current = history.ShowsOverview ? overview : detail ?? overview;
            if (current is null)
            {
                TryClose();
                return;
            }
            if (!ReferenceEquals(SingleComposer, current))
            {
                SingleComposer = current;
            }
            if (ReferenceEquals(current, overview))
            {
                if (current.GetButton(BackKey) is { } back)
                {
                    back.Enabled = history.CanGoBack;
                }
                // The search options button pressed with the keyboard (a press with the mouse opens the list in OnMouseDown).
                OpenPendingSearchOptions();
                // The button's hover text follows the mouse and would cover the open list's first rows.
                if (current.GetElement(SearchOptionsHoverKey) is GuiElementHoverText hover)
                {
                    hover.SetAutoDisplay(searchOptionsMenu is not { IsOpened: true });
                }
                PollIndex();
            }
            else
            {
                SyncBookmarkSwitch();
            }
            SyncTitleStatus(current);
            base.OnRenderGUI(deltaTime);
        }
        catch (Exception ex)
        {
            // Never into the game loop: log once and close (the next open rebuilds everything).
            LogFailure("a frame", ex);
            history.Clear();
            overview = null;
            detail = null;
            detailPageElement = null;
            detailPage = null;
            TryClose();
        }
    }

    /// <summary>The build status kind now, or null when it cannot be read.</summary>
    private HandbookBuildStatusKind? SafeKind()
    {
        try
        {
            return session.StatusKind;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// While the overview shows: every <see cref="PollIntervalMs"/> the category list follows the build, and the list is re-filtered
    /// (scroll kept) when the session changed (<see cref="HandbookRefilter"/>: at most every 2 s while the build runs, at once on a
    /// phase or bookmark change and when the build is ready).
    /// </summary>
    private void PollIndex()
    {
        long now = capi.ElapsedMilliseconds;
        if (now - lastPollMs < PollIntervalMs)
        {
            return;
        }
        lastPollMs = now;
        try
        {
            HandbookBuildStatusKind? kind = SafeKind();
            if (session.Revision != categoriesSeenRevision && SyncCategoryOptions())
            {
                categoriesSeenRevision = session.Revision;
            }
            if (HandbookRefilter.Due(changed: session.Revision != seenRevision, phaseChanged: kind != seenKind,
                    bookmarksChanged: session.Runtime.Bookmarks.Revision != seenBookmarks, building: session.Builder.Plan.IsBuilding,
                    sinceLastMs: now - lastFilterMs))
            {
                Filter(resetScroll: false, report: false);
            }
        }
        catch (Exception ex)
        {
            LogFailure("the index status", ex);
        }
    }

    /// <summary>The Bookmark switch of the detail page: bookmarks / un-bookmarks the page shown (saved at once).</summary>
    private void OnToggleBookmark(bool on)
    {
        try
        {
            if (detailCode is { } code)
            {
                session.Runtime.SetBookmarked(code, on);
            }
        }
        catch (Exception ex)
        {
            LogFailure("the bookmark", ex);
        }
    }

    /// <summary>While a detail page shows: the Bookmark switch follows bookmark changes made elsewhere (API), checked every poll.</summary>
    private void SyncBookmarkSwitch()
    {
        long now = capi.ElapsedMilliseconds;
        if (now - lastBookmarkSyncMs < PollIntervalMs || detailCode is not { } code)
        {
            return;
        }
        lastBookmarkSyncMs = now;
        if (detail?.GetToggleButton(BookmarkKey) is { } toggle)
        {
            bool on = session.Runtime.Bookmarks.Contains(code);
            if (toggle.On != on)
            {
                toggle.SetValue(on);
            }
        }
    }

    // ---------- title bar status ----------

    /// <summary>The build status for the title bar: the status line, nothing once the build is ready; one line, ellipsized to fit.</summary>
    private string TitleStatus()
    {
        string raw;
        try
        {
            raw = session.StatusKind == HandbookBuildStatusKind.Ready ? "" : session.StatusLine;
        }
        catch (Exception ex)
        {
            LogFailure("the index status", ex);
            raw = "";
        }
        float scale = RuntimeEnv.GUIScale;
        if (string.Equals(raw, statusRaw, StringComparison.Ordinal) && statusFitWidth == titleStatusWidth && statusFitScale == scale)
        {
            return statusShown;
        }
        statusRaw = raw;
        statusFitWidth = titleStatusWidth;
        statusFitScale = scale;
        CairoFont font = titleStatusFont;
        // 2 px slack: the text element wraps at its own width.
        double max = GuiElement.scaled(titleStatusWidth) - GuiElement.scaled(2.0);
        statusShown = HandbookTextFit.Ellipsize(raw, max, text => font.GetTextExtents(text).XAdvance);
        return statusShown;
    }

    /// <summary>Every <see cref="PollIntervalMs"/>: the shown frame's title bar status follows the build (updated in place, no recompose).</summary>
    private void SyncTitleStatus(GuiComposer composer)
    {
        long now = capi.ElapsedMilliseconds;
        if (now - lastStatusPollMs < PollIntervalMs)
        {
            return;
        }
        lastStatusPollMs = now;
        try
        {
            // SetNewText does nothing when the text is unchanged.
            composer.GetDynamicText(TitleStatusKey)?.SetNewText(TitleStatus());
        }
        catch (Exception ex)
        {
            LogFailure("the index status", ex);
        }
    }

    /// <summary>Width of the dialog title text (vanilla's title bar font), unscaled; 0 when it cannot be measured.</summary>
    private float TitleTextWidth()
    {
        try
        {
            double scale = RuntimeEnv.GUIScale;
            return scale > 0 ? (float)(CairoFont.WhiteSmallText().GetTextExtents(DialogTitle).XAdvance / scale) : 0f;
        }
        catch (Exception)
        {
            return 0f;
        }
    }

    // ---------- search box ----------

    private static readonly FieldInfo? RightSpacingField = AccessTools.Field(typeof(GuiElementEditableTextBase), "rightSpacing");
    private static bool rightSpacingMissingLogged;

    /// <summary>
    /// Makes the search text stop <paramref name="spacing"/> (unscaled) before the input's right edge, left of the search options button
    /// inside the box: vanilla's own right spacing of an editable text (internal, set by reflection). Without the field (another game
    /// version) the text may run under the button (logged once per game session).
    /// VS 1.22.7 <c>GuiElementEditableTextBase.rightSpacing</c>: <c>internal double</c>, in scaled (screen) pixels like
    /// <c>Bounds.InnerWidth</c>, 0 by default and set by nothing in the game. It is read live, never cached at construction: by
    /// <c>RecomposeText</c> (text texture width; runs from <c>ComposeTextElements</c> at <c>Compose</c> and on every text change),
    /// <c>SetCaretPos</c> (horizontal scroll that keeps the caret left of the spacing), <c>GuiElementTextInput.RenderInteractiveElements</c>
    /// (the scissor width, every frame) and <c>OnKeyPress</c> (wrap width, multi-line only). So setting it after <c>AddTextInput</c> and
    /// before <c>Compose</c> takes effect from the first compose. Not covered: the placeholder text, which vanilla draws unclipped
    /// (<see cref="SetSearchPlaceholder"/> ellipsizes it instead).
    /// </summary>
    private void SetSearchTextSpacing(GuiElementTextInput? input, float spacing)
    {
        if (input is null)
        {
            return;
        }
        if (RightSpacingField is null || RightSpacingField.FieldType != typeof(double))
        {
            if (!rightSpacingMissingLogged)
            {
                rightSpacingMissingLogged = true;
                session.Logger.Notification("[EvenBetterHandbook] GuiElementEditableTextBase.rightSpacing not found; the search text is not kept clear of the search options button.");
            }
            return;
        }
        try
        {
            RightSpacingField.SetValue(input, GuiElement.scaled(spacing));
        }
        catch (Exception ex)
        {
            LogFailure("the search box", ex);
        }
    }

    private void LogFailure(string what, Exception ex)
    {
        if (!failureLogged)
        {
            failureLogged = true;
            session.Logger.Error("[EvenBetterHandbook] the handbook window: building {0} failed: {1}", what, ex);
        }
        else
        {
            session.Logger.VerboseDebug("[EvenBetterHandbook] the handbook window: building {0} failed: {1}", what, ex.Message);
        }
    }

    public override void Dispose()
    {
        // SingleComposer is one of these two: take it out of the dialog's composers so base.Dispose does not dispose it again.
        Composers.Remove("single");
        GuiComposer? o = overview;
        GuiComposer? d = detail;
        overview = null;
        detail = null;
        detailPageElement = null;
        detailPage = null;
        searchOptionsMenu = null;
        o?.Dispose();
        if (d is not null && !ReferenceEquals(d, o))
        {
            d.Dispose();
        }
        foreach (HandbookGroupHeaderRow header in headers.Values)
        {
            header.Dispose();
        }
        headers.Clear();
        shown.Clear();
        shownKeys.Clear();
        shownSet.Clear();
        base.Dispose();
    }
}
