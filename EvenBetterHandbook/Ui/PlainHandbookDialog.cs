using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using EvenBetterHandbook.Search;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;
using HandbookTab = EvenBetterHandbook.Search.HandbookTab;
using VanillaTab = Vintagestory.GameContent.HandbookTab;

namespace EvenBetterHandbook.Ui;

/// <summary>
/// EvenBetterHandbook's own handbook window, used when no skin presenter is registered. Vanilla's survival handbook behaviour (VS
/// 1.22.7 <c>GuiDialogHandbook</c> / <c>GuiDialogSurvivalHandbook</c>) in the LAYOUT of the BetterUIX handbook window
/// (<see cref="HandbookLayout"/>: category tabs and the Pause game switch in a column inside the window, search row with status line
/// and result count, list or page well, one button row) with the plain vanilla look (vanilla dialog background, title bar, vertical
/// tabs, text input, inset, flat list, scrollbar and small buttons). Differences from vanilla: the list comes from the Lucene index
/// (vanilla's matching and order), is usable while the pages are still being built, refreshes itself as the index grows, and the
/// status line shows how far the build is.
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

    private const string TabsKey = "verticalTabs";
    private const string PauseKey = "pausegame";
    private const string SearchKey = "searchField";
    private const string StatusKey = "status";
    private const string CountKey = "count";
    private const string ListKey = "stacklist";
    private const string ScrollbarKey = "scrollbar";
    private const string BackKey = "backButton";
    private const string RichtextKey = "richtext";
    private const string BookmarkKey = "bookmark";

    private const long PollIntervalMs = 250;

    private readonly HandbookSession session;
    private readonly HandbookBrowseHistory history = new();
    private readonly List<IFlatListItem> shown = new();
    private readonly List<string> shownKeys = new();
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

    private long lastPollMs;
    private long lastFilterMs;
    private long seenRevision = -1;
    private int seenBookmarks = -1;
    private HandbookBuildStatusKind? seenKind;
    private long lastBookmarkSyncMs;
    private string statusText = "";

    public PlainHandbookDialog(ICoreClientAPI capi, HandbookSession session) : base(capi)
    {
        this.session = session;
        string? saved = capi.Settings.String[CategorySettingKey];
        category = string.IsNullOrEmpty(saved) ? null : saved;
    }

    public override string ToggleKeyCombinationCode => "handbook";

    public override double DrawOrder => 0.2;

    public override bool PrefersUngrabbedMouse => true;

    public override bool CaptureAllInputs() => false;

    public string DialogTitle => Lang.Get("Survival Handbook");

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
                Name = Lang.Get(tabs[i].LangKey),
                PaddingTop = tabs[i].GapBefore,
                CategoryCode = tabs[i].CategoryCode,
            };
        }
        return guiTabs;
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
        if (ShowsPause)
        {
            composer.AddToggleButton(Lang.Get("Pause game"), CairoFont.WhiteDetailText(), OnTogglePause, B(g.Pause), PauseKey);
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
        HandbookGeometry g = HandbookLayout.Compute();
        GuiTab[] guiTabs = BuildTabs(out int selected);
        GuiComposer composer = BeginFrame(OverviewComposerKey, g, guiTabs, onDetail: false);

        statusText = session.StatusLine;
        HandbookRect status = g.Status with { Y = g.Status.Y + 7f, Height = Math.Max(1f, g.Status.Height - 7f) };
        HandbookRect count = g.ResultCount with { Y = g.ResultCount.Y + 7f, Height = Math.Max(1f, g.ResultCount.Height - 7f) };
        ElementBounds listBounds = B(g.List);
        ElementBounds listClip = listBounds.ForkBoundingParent();
        composer
            .AddTextInput(B(g.Search), OnSearchChanged, CairoFont.WhiteSmallishText(), SearchKey)
            .AddDynamicText(statusText, CairoFont.WhiteDetailText(), B(status), StatusKey)
            .AddDynamicText("", CairoFont.WhiteDetailText().WithOrientation(EnumTextOrientation.Right), B(count), CountKey)
            .AddInset(B(g.ListWell), 3)
            .BeginClip(listClip)
            .AddFlatList(listBounds, OnListClick, shown, ListKey)
            .EndClip()
            .AddVerticalScrollbar(OnOverviewScroll, B(g.ListScrollbar), ScrollbarKey)
            .AddSmallButton(Lang.Get("general-back"), OnBack, B(g.Back), EnumButtonStyle.Normal, BackKey)
            .AddSmallButton(Lang.Get("Close Handbook"), OnCloseButton, B(g.CloseHandbook))
            .EndChildElements()
            .Compose();
        overview = composer;
        FinishFrame(composer, selected);
        GuiElementTextInput search = composer.GetTextInput(SearchKey);
        search.SetPlaceHolderText(Lang.Get("Search..."));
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
        HandbookGeometry g = HandbookLayout.Compute();
        GuiTab[] guiTabs = BuildTabs(out int selected);

        capi.World?.FrameProfiler?.Mark("evenbetterhandbook-opendetailpage-1");
        // CreateCompo disposes the previous composer of this name: drop our reference first, assign after a successful compose.
        detail = null;
        detailPageElement = null;
        detailPage = null;
        detailCode = null;
        GuiComposer composer = BeginFrame(DetailComposerKey, g, guiTabs, onDetail: true);
        // Header row: the Bookmark switch (pressed = bookmarked), like vanilla's Pause game switch.
        composer.AddToggleButton(HandbookText.L("bookmark"), CairoFont.WhiteDetailText(), OnToggleBookmark, B(g.Bookmark), BookmarkKey);
        composer.AddInset(B(g.PageWell), 3);
        ElementBounds textBounds = B(g.Page);
        ElementBounds clip = textBounds.ForkBoundingParent();
        composer.BeginClip(clip);
        page.ComposePage(composer, textBounds, session.AllStacks, OpenDetailPageFor);
        GuiElement pageElement = composer.LastAddedElement;
        composer.EndClip()
            .AddVerticalScrollbar(OnDetailScroll, B(g.PageScrollbar), ScrollbarKey)
            .AddSmallButton(Lang.Get("general-back"), OnBack, B(g.Back))
            .AddSmallButton(Lang.Get("handbook-overview"), OnOverviewButton, B(g.Overview))
            .AddSmallButton(Lang.Get("general-close"), OnCloseButton, B(g.Close))
            .EndChildElements()
            .Compose();
        detail = composer;
        detailPageElement = pageElement;
        detailPage = page;
        detailCode = code;
        FinishFrame(composer, selected);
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
    /// Vanilla <c>FilterItems</c> over the index: the current tab's category and the search text (empty: vanilla's page order),
    /// duplicates left out.
    /// </summary>
    private void Filter(bool resetScroll)
    {
        shown.Clear();
        shownKeys.Clear();
        shownSet.Clear();
        resultTotal = 0;
        try
        {
            (List<GuiHandbookPage> pages, int total) = session.Search(searchText, category, 0);
            foreach (GuiHandbookPage page in pages)
            {
                shown.Add(page);
                shownKeys.Add(page.PageCode);
                shownSet.Add(page);
            }
            resultTotal = total;
        }
        catch (Exception ex)
        {
            LogFailure("the search", ex);
        }
        lastFilterMs = capi.ElapsedMilliseconds;
        seenRevision = session.Revision;
        seenBookmarks = session.Runtime.Bookmarks.Revision;
        seenKind = SafeKind();
        if (overview is null)
        {
            return;
        }
        overview.GetDynamicText(CountKey)?.SetNewText(HandbookText.L("result-count", resultTotal));
        if (overview.GetFlatList(ListKey) is not { } list)
        {
            return;
        }
        list.CalcTotalHeight();
        GuiElementScrollbar scrollbar = overview.GetScrollbar(ScrollbarKey);
        scrollbar.SetHeights(HandbookLayout.DefaultListHeight, (float)list.insideBounds.fixedHeight);
        if (resetScroll)
        {
            scrollbar.CurrentYPosition = 0f;
        }
        OnOverviewScroll(scrollbar.CurrentYPosition);
    }

    private void OnSearchChanged(string text)
    {
        if (string.Equals(text, searchText, StringComparison.Ordinal))
        {
            return;
        }
        searchText = text ?? "";
        Filter(resetScroll: true);
    }

    private void OnListClick(int index)
    {
        if (index < 0 || index >= shownKeys.Count)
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
        Filter(resetScroll: true);
    }

    private void SyncOverviewTab()
    {
        if (overview?.GetVerticalTab(TabsKey) is { } nav && tabs.Count > 0)
        {
            nav.SetValue(HandbookTabs.IndexOf(tabs, category), false);
        }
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
                PollIndex();
            }
            else
            {
                SyncBookmarkSwitch();
            }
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
    /// While the overview shows: every <see cref="PollIntervalMs"/> the status line follows the build, and the list is re-filtered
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
            string text = session.StatusLine;
            if (!string.Equals(text, statusText, StringComparison.Ordinal) && overview?.GetDynamicText(StatusKey) is { } label)
            {
                statusText = text;
                label.SetNewText(text);
            }
            HandbookBuildStatusKind? kind = SafeKind();
            if (HandbookRefilter.Due(changed: session.Revision != seenRevision, phaseChanged: kind != seenKind,
                    bookmarksChanged: session.Runtime.Bookmarks.Revision != seenBookmarks, building: session.Builder.Plan.IsBuilding,
                    sinceLastMs: now - lastFilterMs))
            {
                Filter(resetScroll: false);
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
        o?.Dispose();
        if (d is not null && !ReferenceEquals(d, o))
        {
            d.Dispose();
        }
        shown.Clear();
        shownKeys.Clear();
        shownSet.Clear();
        base.Dispose();
    }
}
