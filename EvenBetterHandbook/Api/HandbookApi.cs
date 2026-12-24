using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using EvenBetterHandbook.Search;
using EvenBetterHandbook.Vanilla;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;
using HandbookTab = EvenBetterHandbook.Search.HandbookTab;

namespace EvenBetterHandbook.Api;

/// <summary>
/// EvenBetterHandbook's public API for skin mods (e.g. BetterUIX) and other mods, contract <see cref="Version"/> 3 (2 added the tiered
/// search: <see cref="SearchGroups"/>, <see cref="GetCategories"/>, <see cref="GetSearchScopes"/>, <see cref="StatusRevision"/>; 3 added
/// the capabilities, search keywords and exclusions, <see cref="OpenSearch"/>, the events, page refreshes, page domain overrides, recipe
/// component sources, custom categories, custom search scopes and ranking boosts; every member of 1 and 2 keeps its signature, the
/// BREAKING behaviour changes (Changed cleared at session end; excluded pages hidden from Search, Browse, SearchGroups and
/// GetCategories; custom scopes / categories in GetSearchScopes, GetCategories and SearchGroups; process-wide Revision and
/// StatusRevision; search links with state) are listed in docs/API.md, "Contract 2 to 3"). Meant to be found
/// by reflection, with no compile-time reference either way: <c>Type.GetType("EvenBetterHandbook.Api.HandbookApi, EvenBetterHandbook")</c>
/// (or a scan of the loaded assemblies for that full name), then bind members by name and signature (several members have overloads:
/// bind with the parameter types). Every signature uses only BCL and Vintage Story API types. Names, signatures and semantics are stable
/// within a contract version; any change bumps <see cref="Version"/>. Features added within a contract are named by
/// <see cref="GetCapabilities"/>. See docs/API.md.
/// <para>
/// Threading: main thread only (the game's client thread), except <see cref="Version"/>, <see cref="ContractVersion"/>,
/// <see cref="HasCapability"/> and <see cref="GetCapabilities"/>. Nothing here throws for a missing session: before the world's
/// LevelFinalize, after leaving the world, or when EvenBetterHandbook is disabled, <see cref="IsReady"/> is false and the queries return
/// empty results.
/// </para>
/// <para>
/// Lifetime (contract 3): registrations (<see cref="RegisterPresenter(string, System.Func{bool}, Action{string?}, System.Func{string, bool}, Action{string}, Action)"/>,
/// <see cref="RegisterSearchKeywords"/>, <see cref="AddSearchKeywords"/>, <see cref="RegisterSearchExclusion"/>,
/// <see cref="RegisterPageDomain"/>, <see cref="SetPageDomain"/>, <see cref="RegisterComponentSource"/>, <see cref="RegisterCategory"/>,
/// <see cref="RegisterSearchScope"/>, <see cref="RegisterRankingBoost"/>) and event subscriptions (<see cref="Changed"/> included) last
/// for the game session and are dropped when it ends: register and subscribe in your mod's StartClientSide, every game session (it may
/// run before EvenBetterHandbook's).
/// </para>
/// </summary>
public static class HandbookApi
{
    /// <summary>
    /// The API contract version. Bumped on any breaking change of a member below. A constant: a caller compiled against EvenBetterHandbook
    /// gets the value it was compiled with (use <see cref="ContractVersion"/> for the running one); reflection callers read it with
    /// <c>GetField("Version").GetRawConstantValue()</c>.
    /// </summary>
    public const int Version = 3;

    /// <summary>
    /// Contract 3. The running EvenBetterHandbook's contract version (<see cref="Version"/> as a runtime value, safe for callers compiled
    /// against an older EvenBetterHandbook). Any thread.
    /// </summary>
    public static int ContractVersion => Version;

    // ---------- capabilities (contract 3) ----------

    /// <summary>Capability: <see cref="ResetRowTextures"/> (added within contract 1).</summary>
    public const string CapabilityResetRowTextures = HandbookCapabilities.ResetRowTextures;

    /// <summary>Capability: the mod categories <c>"mod:" + modid</c> of <see cref="GetCategories"/> / <see cref="SearchGroups"/> (within contract 2).</summary>
    public const string CapabilityModCategories = HandbookCapabilities.ModCategories;

    /// <summary>Capability: the category filter also applies on the Guides tab (within contract 2).</summary>
    public const string CapabilityGuidesCategoryFilter = HandbookCapabilities.GuidesCategoryFilter;

    /// <summary>Capability: <see cref="ContractVersion"/>, <see cref="HasCapability"/>, <see cref="GetCapabilities"/>.</summary>
    public const string CapabilityCapabilities = HandbookCapabilities.Capabilities;

    /// <summary>Capability: <see cref="RegisterSearchKeywords"/>, <see cref="AddSearchKeywords"/>, the attribute <c>handbook.searchKeywords</c>.</summary>
    public const string CapabilitySearchKeywords = HandbookCapabilities.SearchKeywords;

    /// <summary>Capability: <see cref="RegisterSearchExclusion"/> and the attribute <c>handbook.excludeFromSearch</c>.</summary>
    public const string CapabilitySearchExclusion = HandbookCapabilities.SearchExclusion;

    /// <summary>Capability: Attribute Rendering Library's <c>IHandbookARL.ExcludeFromHandbookSearch</c> is honoured when that mod is loaded.</summary>
    public const string CapabilityArlSearchExclusion = HandbookCapabilities.ArlSearchExclusion;

    /// <summary>Capability: <see cref="OpenSearch"/> and the presenter overload taking <c>openSearch</c>.</summary>
    public const string CapabilityOpenSearch = HandbookCapabilities.OpenSearch;

    /// <summary>Capability: <c>handbooksearch://?q=...&amp;tab=...&amp;category=...&amp;scope=...</c> links.</summary>
    public const string CapabilitySearchLinkState = HandbookCapabilities.SearchLinkState;

    /// <summary>Capability: <see cref="PageOpened"/>, <see cref="SearchChanged"/>, <see cref="Ready"/>, <see cref="BookmarksChanged"/>, <see cref="NotifyPageOpened"/>, <see cref="NotifySearchChanged"/>.</summary>
    public const string CapabilityEvents = HandbookCapabilities.Events;

    /// <summary>Capability: <see cref="RefreshPage"/> / <see cref="RefreshPages"/>.</summary>
    public const string CapabilityRefreshPages = HandbookCapabilities.RefreshPages;

    /// <summary>Capability: <see cref="GetPageStack"/>.</summary>
    public const string CapabilityPageStack = HandbookCapabilities.PageStack;

    /// <summary>Capability: <see cref="RegisterPageDomain"/>, <see cref="SetPageDomain"/>, <see cref="GetPageDomain"/>.</summary>
    public const string CapabilityPageDomainOverride = HandbookCapabilities.PageDomainOverride;

    /// <summary>Capability: <see cref="RegisterComponentSource"/>.</summary>
    public const string CapabilityRecipeComponentProviders = HandbookCapabilities.RecipeComponentProviders;

    /// <summary>Capability: <see cref="RegisterCategory"/> (custom categories in <see cref="GetCategories"/> / <see cref="SearchGroups"/>).</summary>
    public const string CapabilityCustomCategories = HandbookCapabilities.CustomCategories;

    /// <summary>Capability: <see cref="RegisterSearchScope"/> (custom scopes in <see cref="GetSearchScopes"/> / <see cref="SearchGroups"/>).</summary>
    public const string CapabilityCustomSearchScopes = HandbookCapabilities.CustomSearchScopes;

    /// <summary>Capability: <see cref="RegisterRankingBoost"/>.</summary>
    public const string CapabilityRankingBoosts = HandbookCapabilities.RankingBoosts;

    /// <summary>
    /// Contract 3. Whether this EvenBetterHandbook implements the feature <paramref name="name"/> (a <c>Capability*</c> constant's value;
    /// ordinal, case-sensitive; unknown names: false). A capability says the members exist and work, not that a session exists. Any thread.
    /// </summary>
    public static bool HasCapability(string name) => HandbookCapabilities.Has(name);

    /// <summary>Contract 3. Every capability this EvenBetterHandbook implements, in a stable order (a new array per call). Any thread.</summary>
    public static string[] GetCapabilities() => HandbookCapabilities.Implemented();

    // ---------- state ----------

    /// <summary>
    /// Whether EvenBetterHandbook replaces the vanilla handbook this game session (config enabled, the start succeeded, and it did not
    /// fall back to vanilla because the world's handbook could not be built).
    /// </summary>
    public static bool IsActive => HandbookRuntime.Current is not null;

    /// <summary>Whether a world's handbook exists (pages and search index; possibly still building).</summary>
    public static bool IsReady => HandbookRuntime.Current?.Session is not null;

    /// <summary>
    /// Increments whenever the pages, the index, the status or the presenter changed (polled by the session at most every 250 ms).
    /// Compare with the last value seen to know whether to refresh. Process-wide (since contract 3): it keeps counting across game
    /// sessions and never decreases (before, it restarted with each session).
    /// </summary>
    public static long Revision => HandbookRuntime.Revision + HandbookRuntime.Presenters.Revision;

    /// <summary>
    /// Raised on the main thread when <see cref="Revision"/> changed. Exceptions of handlers are logged and contained. Breaking behaviour
    /// change in contract 3: subscriptions are cleared when the game session ends (before, they leaked into the next one): subscribe in
    /// StartClientSide, every session.
    /// </summary>
    public static event Action? Changed
    {
        add => HandbookRuntime.Changed += value;
        remove => HandbookRuntime.Changed -= value;
    }

    /// <summary>
    /// Contract 2. Increments whenever <see cref="GetStatus"/> may have changed (polled by the session at most every 250 ms): on every
    /// <see cref="Revision"/> change and on progress alone (e.g. the recipe component scan's count), which does not move
    /// <see cref="Revision"/>. Poll it to refresh a status line without re-filtering; no event. Process-wide (since contract 3): it keeps
    /// counting across game sessions and never decreases, also without a session (before, it restarted with each session and was 0
    /// without one).
    /// </summary>
    public static long StatusRevision => HandbookRuntime.StatusRevision + HandbookRuntime.Presenters.Revision;

    /// <summary>
    /// The build status: <c>Phase</c> is one of <c>loading</c>, <c>names</c>, <c>recipes</c>, <c>pages</c>, <c>modpages</c>,
    /// <c>components</c> (every page is built, the recipe component index is still being made: component matches are incomplete),
    /// <c>ready</c>, <c>incomplete</c>, <c>failed</c>, <c>cached</c> (the build runs but started from the index cache: the full text of the
    /// same mod setup's last build is searchable meanwhile) (or <c>inactive</c> without a session); <c>Done</c> / <c>Total</c> the progress
    /// of the current phase (0 / 0 when not counted; <c>components</c>: recipes scanned); <c>Line</c> the localized status line
    /// EvenBetterHandbook's own window shows.
    /// </summary>
    public static (string Phase, int Done, int Total, string Line) GetStatus()
    {
        if (HandbookRuntime.Current?.Session is not { } session)
        {
            return ("inactive", 0, 0, "");
        }
        HandbookSearchStatus status = session.Indexer.Status;
        HandbookBuildPlan plan = session.Builder.Plan;
        HandbookBuildStatusKind kind = HandbookBuildStatus.Kind(status, plan);
        (int done, int total) = kind switch
        {
            HandbookBuildStatusKind.IndexingNames => (status.IndexedCount, plan.Total),
            HandbookBuildStatusKind.Components => (plan.ComponentsDone, plan.ComponentsTotal),
            _ => (plan.Done, plan.Total),
        };
        if (HandbookBuildStatus.IsComplete(kind))
        {
            (done, total) = (0, 0);
        }
        return (HandbookBuildStatus.PhaseName(kind), done, total, HandbookText.Status(kind, plan, status));
    }

    // ---------- data ----------

    /// <summary>
    /// The category tabs in display order: <c>Code</c> is the page category code the tab filters on (null for "Everything",
    /// <c>"bookmarks"</c> for EvenBetterHandbook's Bookmarks tab right after it), <c>Label</c> the localized name, <c>GapBefore</c>
    /// vanilla's spacing above the tab (unscaled GUI units).
    /// </summary>
    public static IReadOnlyList<(string? Code, string Label, float GapBefore)> GetTabs()
    {
        IReadOnlyList<HandbookTab> tabs = HandbookRuntime.Current?.Session?.Tabs ?? HandbookTabs.For(Array.Empty<string?>(), bookmarks: true);
        var result = new (string? Code, string Label, float GapBefore)[tabs.Count];
        for (int i = 0; i < tabs.Count; i++)
        {
            result[i] = (tabs[i].CategoryCode, HandbookText.Tab(tabs[i].LangKey), tabs[i].GapBefore);
        }
        return result;
    }

    /// <summary>
    /// Vanilla's handbook search over the index: pages whose title or text match <paramref name="query"/> (vanilla's matching and
    /// order; empty or null = browse in handbook order), in the tab <paramref name="tabCode"/> (null = everything; <c>"bookmarks"</c> =
    /// the bookmarked pages, browsed in bookmark order, duplicates included), duplicates left out, at most <paramref name="max"/> pages
    /// (&lt;= 0 = all) best first. <c>Total</c> is the number of listable matches before the limit. Pages are
    /// the handbook's own <see cref="GuiHandbookPage"/> objects (draw rows with <c>RenderListEntryTo</c>, compose with
    /// <c>ComposePage</c>); an item page may be a lightweight stand-in until its real page is built: composing it builds the real one.
    /// Breaking behaviour change in contract 3: pages hidden by a search exclusion (<see cref="RegisterSearchExclusion"/>) are left out,
    /// with or without text (only the Bookmarks tab's browse keeps them).
    /// </summary>
    public static (IReadOnlyList<GuiHandbookPage> Pages, int Total) Search(string? query, string? tabCode, int max)
    {
        if (HandbookRuntime.Current?.Session is not { } session)
        {
            return (Array.Empty<GuiHandbookPage>(), 0);
        }
        (List<GuiHandbookPage> pages, int total) = session.Search(query, tabCode, max);
        return (pages, total);
    }

    // ---------- tiered search (contract 2) ----------

    /// <summary>
    /// The categories of the category filter: first the item categories (creative inventory tab codes) that have item pages in the current
    /// world, with their localized names (vanilla <c>tabname-{code}</c>, else the code), sorted by name; then one mod category per
    /// installed mod with pages in the world (<c>"mod:" + modid</c>, label <c>"Mod: {name}"</c>), sorted by mod name; the base game's
    /// domains get none; then (contract 3) the custom categories registered with <see cref="RegisterCategory"/> that contain a page,
    /// sorted by label. No "all" entry. Empty without a session. Contract 2 (the mod categories were added within contract 2).
    /// Breaking behaviour changes in contract 3: the custom categories may follow the built-in ones, and pages hidden by a search
    /// exclusion count for no category.
    /// </summary>
    public static IReadOnlyList<(string Code, string Label)> GetCategories()
    {
        if (HandbookRuntime.Current?.Session is not { } session)
        {
            return Array.Empty<(string, string)>();
        }
        IReadOnlyList<(string Code, string Label)> list = session.Categories();
        var copy = new (string Code, string Label)[list.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = list[i];
        }
        return copy;
    }

    /// <summary>
    /// The search scopes of the search options menu, in order: <c>("all", "Everything")</c>, <c>("title", "Title")</c>,
    /// <c>("components", "Components")</c>, <c>("body", "Body")</c>, then (contract 3) the custom scopes registered with
    /// <see cref="RegisterSearchScope"/> in registration order; labels localized. Works without a session. Contract 2.
    /// Breaking behaviour change in contract 3: the custom scopes may follow the four built-in ones.
    /// </summary>
    public static IReadOnlyList<(string Code, string Label)> GetSearchScopes() => HandbookSession.SearchScopes().ToArray();

    /// <summary>
    /// The tiered search. With a non-empty <paramref name="query"/>: the groups <c>"tutorials"</c> (matching tutorial pages, pinned first),
    /// <c>"title"</c>, <c>"components"</c> (the query matches the name of an ingredient or tool of a recipe making the page's item, or of
    /// an output of a recipe using it), <c>"body"</c>, in that order, empty groups left out, each page once in its highest group;
    /// <paramref name="scope"/> <c>"title"</c> / <c>"components"</c> / <c>"body"</c> returns only the tutorials matching that field plus
    /// that one group, null / <c>"all"</c> (or an unknown code) every group; a custom scope's code (contract 3, <see cref="RegisterSearchScope"/>)
    /// returns the tutorials whose text for that scope matches plus the group <c>"scope"</c> (labelled with the scope's name), searching only
    /// the text the scope gives each page. Order inside the groups: title and tutorials vanilla's
    /// order, components search weight then shorter title, body vanilla's text order. With an empty or null query: <c>"tutorials"</c>
    /// (on tabs that list tutorials) then <c>"pages"</c>, in handbook order (the Bookmarks tab: bookmark order).
    /// <paramref name="tabCode"/> as in <see cref="Search"/> (null = everything, <c>"bookmarks"</c> = the bookmarked pages).
    /// <paramref name="category"/> null / empty = no filter; an item category code: only the item pages of that creative tab code stay
    /// (every page that is not an item page stays); a mod category code <c>"mod:" + modid</c>: only that mod's pages stay, of every kind;
    /// a custom category code (contract 3, <see cref="RegisterCategory"/>): only the pages it contains stay, of every kind.
    /// The filter applies on Everything, Blocks and Items, Guides and Bookmarks, and is ignored on the other tabs. <c>Total</c> counts the pages across all groups; at most <paramref name="max"/> pages are returned across the
    /// groups in order (0 or less = no limit); a group cut to nothing by the limit is left out. <c>Label</c> is the localized group name.
    /// Only pages that exist right now are listed and counted; pages hidden by a search exclusion (<see cref="RegisterSearchExclusion"/>)
    /// are left out of every group, a browse included (except the Bookmarks tab's browse). Contract 2.
    /// Breaking behaviour changes in contract 3: the search exclusions above, and custom category / scope codes are accepted (the group
    /// <c>"scope"</c>).
    /// </summary>
    public static (IReadOnlyList<(string Group, string Label, IReadOnlyList<GuiHandbookPage> Pages)> Groups, int Total) SearchGroups(string? query,
        string? tabCode, string? category, string? scope, int max)
    {
        if (HandbookRuntime.Current?.Session is not { } session)
        {
            return (Array.Empty<(string, string, IReadOnlyList<GuiHandbookPage>)>(), 0);
        }
        (List<(HandbookTier Tier, List<GuiHandbookPage> Pages)> groups, int total) = session.SearchGroups(query, tabCode, category, scope, max);
        var result = new (string Group, string Label, IReadOnlyList<GuiHandbookPage> Pages)[groups.Count];
        for (int i = 0; i < groups.Count; i++)
        {
            HandbookTier tier = groups[i].Tier;
            string label = tier == HandbookTier.Scope ? ScopeLabel(scope) : Lang.Get(HandbookTierCodes.LangKey(tier));
            result[i] = (HandbookTierCodes.Code(tier), label, groups[i].Pages);
        }
        return (result, total);
    }

    /// <summary>The label <see cref="GetSearchScopes"/> gives <paramref name="code"/>, else the code.</summary>
    private static string ScopeLabel(string? code)
    {
        foreach ((string known, string label) in HandbookSession.SearchScopes())
        {
            if (string.Equals(known, code, StringComparison.Ordinal))
            {
                return label;
            }
        }
        return code ?? "";
    }

    /// <summary>
    /// Every page of the tab <paramref name="tabCode"/> (null = everything) in handbook order (the Bookmarks tab: bookmark order);
    /// <see cref="Search"/> with no text. Breaking behaviour change in contract 3: pages hidden by a search exclusion are left out (the
    /// Bookmarks tab keeps them).
    /// </summary>
    public static (IReadOnlyList<GuiHandbookPage> Pages, int Total) Browse(string? tabCode, int max) => Search(null, tabCode, max);

    /// <summary>Whether a page exists for <paramref name="pageCode"/>.</summary>
    public static bool HasPage(string pageCode) => HandbookRuntime.Current?.Session?.Pages.Knows(pageCode) ?? false;

    /// <summary>
    /// The page for <paramref name="pageCode"/>, ready to compose (an item page not built yet is built now), or null when unknown.
    /// </summary>
    public static GuiHandbookPage? TryGetPage(string pageCode)
    {
        if (HandbookRuntime.Current?.Session is not { } session || string.IsNullOrEmpty(pageCode))
        {
            return null;
        }
        try
        {
            return session.Pages.Materialize(pageCode);
        }
        catch (Exception ex)
        {
            session.Logger.Warning("[EvenBetterHandbook] building the page {0} failed: {1}", pageCode, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Every stack the handbook shows (vanilla's <c>handbookallstacks</c>); pass it as <c>allstacks</c> to
    /// <see cref="GuiHandbookPage.ComposePage"/>. Empty before the world's handbook exists.
    /// </summary>
    public static ItemStack[] GetAllStacks() => HandbookRuntime.Current?.Session?.AllStacks ?? Array.Empty<ItemStack>();

    /// <summary>
    /// The page code the handbook opens for <paramref name="stack"/> (vanilla's hotkey rule: the collectible's
    /// <c>IHandBookPageCodeProvider</c>, else the item page code).
    /// </summary>
    public static string PageCodeForStack(ItemStack stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        return HandbookRuntime.Current is { } runtime
            ? VanillaHandbook.PageCodeToOpen(runtime.Api, stack)
            : VanillaHandbook.PageCodeForStack(stack);
    }

    // ---------- bookmarks (global: one list for every world, saved in ModConfig/evenbetterhandbook-bookmarks.json) ----------

    /// <summary>
    /// Every bookmarked page code in bookmark order (oldest first), including pages the current world does not have (e.g. of a mod that
    /// is not installed: kept, but not listed by the Bookmarks tab). A copy. Empty when EvenBetterHandbook is not active.
    /// </summary>
    public static IReadOnlyList<string> GetBookmarks()
    {
        if (HandbookRuntime.Current is not { } runtime)
        {
            return Array.Empty<string>();
        }
        IReadOnlyList<string> codes = runtime.Bookmarks.Codes;
        var copy = new string[codes.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = codes[i];
        }
        return copy;
    }

    /// <summary>Whether <paramref name="pageCode"/> is bookmarked (false for null / empty, or when EvenBetterHandbook is not active).</summary>
    public static bool IsBookmarked(string pageCode) => HandbookRuntime.Current?.Bookmarks.Contains(pageCode) ?? false;

    /// <summary>
    /// Bookmarks <paramref name="pageCode"/> (appended at the end) or removes its bookmark, and saves at once. Raises
    /// <see cref="Changed"/> when the bookmarks changed. Null / empty codes and calls while EvenBetterHandbook is not active do nothing.
    /// </summary>
    public static void SetBookmarked(string pageCode, bool bookmarked) => HandbookRuntime.Current?.SetBookmarked(pageCode, bookmarked);

    // ---------- opening (routed to the presenter, else EvenBetterHandbook's own window) ----------

    /// <summary>Whether the handbook is open (the presenter's window, else EvenBetterHandbook's own).</summary>
    public static bool IsOpened() => HandbookRuntime.Current?.IsOpened() ?? false;

    /// <summary>Opens the handbook; with <paramref name="searchText"/> not null it also searches (like a <c>handbooksearch://</c> link).</summary>
    public static void Open(string? searchText) => HandbookRuntime.Current?.Open(searchText);

    /// <summary>Opens the handbook at <paramref name="pageCode"/> (like a <c>handbook://</c> link). False when the page is unknown.</summary>
    public static bool OpenPage(string pageCode) => HandbookRuntime.Current?.OpenPage(pageCode) ?? false;

    /// <summary>Opens the handbook on a category tab (like a <c>handbook://tab-{code}</c> link).</summary>
    public static void SelectTab(string tabCode) => HandbookRuntime.Current?.SelectTab(tabCode);

    /// <summary>Closes the handbook.</summary>
    public static void Close() => HandbookRuntime.Current?.Close();

    /// <summary>Rebuilds every page (like <c>.debug reloadhandbook</c> without the asset reload).</summary>
    public static void Rebuild() => HandbookRuntime.Current?.Rebuild();

    /// <summary>
    /// Drops the list row textures of the handbook's pages, so the next <c>RenderListEntryTo</c> draws them again with the current fonts
    /// and colours (e.g. after a skin changed its theme). Never disposes a page: vanilla's item, text, tutorial, meal recipe and command
    /// pages lose only their row texture (they make it again when drawn); EvenBetterHandbook's item stand-ins reset their own; pages of
    /// other types (other mods' page classes) are left as they are. Does nothing without a session. Main thread.
    /// </summary>
    public static void ResetRowTextures()
    {
        if (HandbookRuntime.Current?.Session is not { } session)
        {
            return;
        }
        try
        {
            session.Pages.ResetRowTextures();
        }
        catch (Exception ex)
        {
            session.Logger.Warning("[EvenBetterHandbook] resetting the handbook list rows failed: {0}", ex.Message);
        }
    }

    // ---------- presenter slot ----------

    /// <summary>
    /// Registers a skin's handbook window: from now on the hotkeys (H / Shift+H), the <c>handbook://</c> and <c>handbooksearch://</c>
    /// links, the vanilla dialog stand-in and <see cref="Open"/> / <see cref="OpenPage"/> / <see cref="SelectTab"/> /
    /// <see cref="Close"/> go to these callbacks instead of EvenBetterHandbook's own window (which closes if it was open). The newest
    /// registration wins; disposing the result removes exactly this registration (the one below it, if any, takes over again; every
    /// call is a registration of its own). A callback that throws is logged and the presenter unregistered. Registrations last for the
    /// game session (register once, e.g. in StartClientSide) but are only called while a world session exists (between the world's
    /// LevelFinalize and leaving it); without one the opening members do nothing.
    /// </summary>
    /// <param name="ownerModId">The registering mod's id (for the log).</param>
    /// <param name="isOpened">Whether the skin's window is open.</param>
    /// <param name="open">Open the window; a non-null argument also searches that text (vanilla <c>Search</c>: all categories, pushes a
    /// history step).</param>
    /// <param name="openPage">Open the window (if needed) at a page code; return false when the page is unknown (the hotkey then tries the
    /// plain item page). After a hotkey open, set the window's <c>ignoreNextKeyPress</c>.</param>
    /// <param name="selectTab">Open the window (if needed) on a category tab code.</param>
    /// <param name="close">Close the window.</param>
    public static IDisposable RegisterPresenter(string ownerModId, System.Func<bool> isOpened, Action<string?> open, System.Func<string, bool> openPage,
        Action<string> selectTab, Action close)
    {
        ArgumentNullException.ThrowIfNull(isOpened);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(openPage);
        ArgumentNullException.ThrowIfNull(selectTab);
        ArgumentNullException.ThrowIfNull(close);
        var presenter = new HandbookPresenter(string.IsNullOrEmpty(ownerModId) ? "?" : ownerModId, isOpened, open, openPage, selectTab, close);
        IDisposable registration = HandbookRuntime.Presenters.Register(presenter);
        HandbookRuntime.Current?.Session?.Logger.Notification("[EvenBetterHandbook] {0} presents the handbook from now on.", presenter.Owner);
        HandbookRuntime.Current?.SyncPresenter();
        return registration;
    }

    /// <summary>
    /// Contract 3: <see cref="RegisterPresenter(string, System.Func{bool}, Action{string?}, System.Func{string, bool}, Action{string}, Action)"/>
    /// with <paramref name="openSearch"/>, which <see cref="OpenSearch"/> and <c>handbooksearch://?...</c> links call with the full search
    /// state: open the window (if needed) and search <c>query</c> (null: keep your text) on the tab <c>tabCode</c> (null: keep; "":
    /// Everything), with the category filter <c>category</c> (null: keep; "": none) and the scope <c>scope</c> (null: keep; "": your
    /// default); ignore codes you do not know. Without it (the first overload), <see cref="OpenSearch"/> calls <c>open(query)</c> and then
    /// <c>selectTab(tabCode)</c> (category and scope are left out). Everything else as the first overload.
    /// </summary>
    public static IDisposable RegisterPresenter(string ownerModId, System.Func<bool> isOpened, Action<string?> open, System.Func<string, bool> openPage,
        Action<string> selectTab, Action close, Action<string?, string?, string?, string?> openSearch)
    {
        ArgumentNullException.ThrowIfNull(isOpened);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(openPage);
        ArgumentNullException.ThrowIfNull(selectTab);
        ArgumentNullException.ThrowIfNull(close);
        ArgumentNullException.ThrowIfNull(openSearch);
        var presenter = new HandbookPresenter(string.IsNullOrEmpty(ownerModId) ? "?" : ownerModId, isOpened, open, openPage, selectTab, close, openSearch);
        IDisposable registration = HandbookRuntime.Presenters.Register(presenter);
        HandbookRuntime.Current?.Session?.Logger.Notification("[EvenBetterHandbook] {0} presents the handbook from now on.", presenter.Owner);
        HandbookRuntime.Current?.SyncPresenter();
        return registration;
    }

    /// <summary>The mod id of the active presenter, or null when EvenBetterHandbook's own window is used.</summary>
    public static string? PresenterOwner => HandbookRuntime.Presenters.Current?.Owner;

    // ---------- open with the full search state (contract 3) ----------

    /// <summary>
    /// Contract 3. Opens the handbook and searches with the full state: <paramref name="query"/> the search text (null: keep the current
    /// text), <paramref name="tabCode"/> a tab code from <see cref="GetTabs"/> (null: keep the current tab; "": Everything),
    /// <paramref name="category"/> a code from <see cref="GetCategories"/> (null: keep; "": no category filter), <paramref name="scope"/> a
    /// code from <see cref="GetSearchScopes"/> (null: keep; "": Everything). Unknown codes are ignored (debug log). Routed like
    /// <see cref="Open"/>: to the presenter's <c>openSearch</c> (see the <see cref="RegisterPresenter(string, System.Func{bool}, Action{string?}, System.Func{string, bool}, Action{string}, Action, Action{string?, string?, string?, string?})"/>
    /// overload), else <c>open(query)</c> + <c>selectTab(tabCode)</c>, else EvenBetterHandbook's own window (which applies all four and
    /// remembers them like the user's own choices). Pushes a history step like a <c>handbooksearch://</c> link. Raises
    /// <see cref="SearchChanged"/> once. Does nothing without a session.
    /// </summary>
    public static void OpenSearch(string? query, string? tabCode, string? category, string? scope)
        => HandbookRuntime.Current?.OpenSearch(query, tabCode, category, scope);

    // ---------- search keywords and exclusions (contract 3) ----------

    /// <summary>
    /// Contract 3. Registers search keywords / aliases: <paramref name="provider"/> is asked for every page when it is indexed and returns
    /// extra search words for it (null or empty: none). Keywords count like the page title: a keyword match lists the page in the
    /// <c>"title"</c> group of <see cref="SearchGroups"/> (scopes <c>"all"</c> and <c>"title"</c>; ignored by <c>"components"</c> and
    /// <c>"body"</c>) after the pages whose title itself matches, and makes it a match of <see cref="Search"/> (ranked after title matches,
    /// before body-only matches). Matching is vanilla's (substring per word, case-insensitive, diacritics ignored). A keyword starting with
    /// <c>@</c> is a lang key, translated in the client's language (<c>"@mymod:keywords-copper"</c>; the translation may hold several
    /// keywords separated by <c>;</c> or new lines; no translation: dropped); <c>@@</c> escapes a literal <c>@</c>.
    /// <para>
    /// Thread and timing: called on the main thread, inside the build's per-frame budget (keep it cheap: up to ~20k pages per build),
    /// once per page per build; an item page is asked twice (first as EvenBetterHandbook's lightweight stand-in, a plain
    /// <see cref="GuiHandbookPage"/>, then as the real <c>GuiHandbookItemStackPage</c>; use <see cref="GetPageStack"/> for the stack of
    /// either), and again by <see cref="RefreshPage"/>, by a rebuild, and when a registration changes after the build (registering or
    /// disposing this one: every page is asked again, a frame's budget at a time, and only the pages whose keywords changed are
    /// re-indexed). Never per keystroke.
    /// </para>
    /// <para>
    /// Lifetime: until the result is disposed or the game session ends (register in StartClientSide; registrations made before the world's
    /// build need no refresh). A provider that throws is logged once per mod as a Warning and its result ignored; the build goes on.
    /// </para>
    /// </summary>
    /// <param name="ownerModId">The registering mod's id (for the log).</param>
    /// <param name="provider">The page's extra search words, or null.</param>
    public static IDisposable RegisterSearchKeywords(string ownerModId, System.Func<GuiHandbookPage, IEnumerable<string>?> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return HandbookExtensions.KeywordProviders.Register(ownerModId, provider);
    }

    /// <summary>
    /// Contract 3. Adds fixed search keywords to the page <paramref name="pageCode"/> (see <see cref="RegisterSearchKeywords"/> for how
    /// keywords match and the <c>@</c> lang key rule). The page need not exist yet (they apply when it is indexed); registering or disposing
    /// after the build re-indexes only that page. Several calls add up. Disposing the result removes exactly these keywords. Main thread.
    /// </summary>
    /// <param name="ownerModId">The registering mod's id (for the log).</param>
    /// <param name="pageCode">The page code (e.g. <c>item-game:ingot-copper</c>, see <see cref="PageCodeForStack"/>).</param>
    /// <param name="keywords">The keywords (null / empty entries are skipped).</param>
    public static IDisposable AddSearchKeywords(string ownerModId, string pageCode, params string[] keywords)
    {
        ArgumentException.ThrowIfNullOrEmpty(pageCode);
        var list = new List<string>();
        if (keywords is not null)
        {
            foreach (string keyword in keywords)
            {
                if (!string.IsNullOrWhiteSpace(keyword))
                {
                    list.Add(keyword);
                }
            }
        }
        return HandbookExtensions.PageKeywordsRegistry.Register(ownerModId, new HandbookExtensions.PageKeywords(pageCode, list.ToArray()));
    }

    /// <summary>
    /// Contract 3. Registers a search exclusion: pages for which <paramref name="exclude"/> returns true are hidden from the handbook's lists:
    /// left out of every search (<see cref="Search"/>, <see cref="SearchGroups"/>, EvenBetterHandbook's own window, the "did you mean"
    /// suggestions) and of every browse without text (<see cref="Browse"/>, <see cref="SearchGroups"/> with no query, the window's list),
    /// like Attribute Rendering Library's own filter, and they count for no category of <see cref="GetCategories"/>. The page still exists:
    /// <see cref="HasPage"/> / <see cref="TryGetPage"/> / <see cref="OpenPage"/> and <c>handbook://</c> links reach it, it can be bookmarked,
    /// and the Bookmarks tab lists it when browsed (a search with text there skips it). Thread, timing and lifetime as
    /// <see cref="RegisterSearchKeywords"/> (asked once per page per build, main thread; a throwing callback counts as "not excluded",
    /// logged once per mod). Data-only alternative: the collectible attribute <c>attributes.handbook.excludeFromSearch: true</c>.
    /// </summary>
    /// <param name="ownerModId">The registering mod's id (for the log).</param>
    /// <param name="exclude">Whether to leave the page out of search results.</param>
    public static IDisposable RegisterSearchExclusion(string ownerModId, System.Func<GuiHandbookPage, bool> exclude)
    {
        ArgumentNullException.ThrowIfNull(exclude);
        return HandbookExtensions.SearchExclusions.Register(ownerModId, exclude);
    }

    /// <summary>
    /// Contract 3. The stack <paramref name="page"/> shows: a <c>GuiHandbookItemStackPage</c>'s <c>Stack</c>, or that of EvenBetterHandbook's
    /// lightweight stand-in for an item page that is not built yet; null for every other page (and null).
    /// </summary>
    public static ItemStack? GetPageStack(GuiHandbookPage page) => HandbookBuilder.StackOf(page);

    // ---------- page domains (contract 3) ----------

    /// <summary>
    /// Contract 3. Registers a page domain provider: <paramref name="domainOf"/> is asked for every page when it is indexed and returns the
    /// mod id (domain) the page belongs to, or null for no opinion. The domain decides the page's mod category (<c>"mod:" + modid</c> of
    /// <see cref="GetCategories"/> / <see cref="SearchGroups"/>) and <see cref="GetPageDomain"/>; use it for pages EvenBetterHandbook
    /// credits to the base game (a mod's meal / pie recipe pages, text pages a mod creates in code with a page code without a domain).
    /// Precedence: <see cref="SetPageDomain"/> for the page code, else the oldest provider still registered that gives a non-null domain,
    /// else EvenBetterHandbook's own rules (docs/API.md, "Mod categories"). The value is trimmed and lower-cased; one that is blank or holds
    /// whitespace or <c>':'</c> counts as no opinion. A base game domain (<c>game</c>, <c>survival</c>, <c>creative</c>, <c>essentials</c>)
    /// is allowed (the page then has no mod category). Thread, timing and lifetime as <see cref="RegisterSearchKeywords"/> (main thread,
    /// once per page per build, again over every page when a registration changes after the build; a throwing provider counts as no
    /// opinion, logged once per mod).
    /// </summary>
    /// <param name="ownerModId">The registering mod's id (for the log).</param>
    /// <param name="domainOf">The page's domain (a mod id), or null for no opinion.</param>
    public static IDisposable RegisterPageDomain(string ownerModId, System.Func<GuiHandbookPage, string?> domainOf)
    {
        ArgumentNullException.ThrowIfNull(domainOf);
        return HandbookExtensions.DomainProviders.Register(ownerModId, domainOf);
    }

    /// <summary>
    /// Contract 3. Sets the domain (mod id) of the page <paramref name="pageCode"/> (see <see cref="RegisterPageDomain"/> for what the
    /// domain decides). It wins over every provider; for one page code the oldest registration still alive wins. The page need not exist
    /// yet; registering or disposing after the build re-indexes only that page. Disposing the result removes exactly this registration.
    /// Main thread.
    /// </summary>
    /// <param name="ownerModId">The registering mod's id (for the log).</param>
    /// <param name="pageCode">The page code.</param>
    /// <param name="modId">The domain: a mod id (trimmed, lower-cased).</param>
    /// <exception cref="ArgumentException"><paramref name="pageCode"/> is null / empty, or <paramref name="modId"/> is blank or holds
    /// whitespace or <c>':'</c>.</exception>
    public static IDisposable SetPageDomain(string ownerModId, string pageCode, string modId)
    {
        ArgumentException.ThrowIfNullOrEmpty(pageCode);
        string domain = HandbookDomainOverrides.Normalize(modId)
            ?? throw new ArgumentException("A page domain must be a mod id (no whitespace, no ':').", nameof(modId));
        return HandbookExtensions.PageDomains.Register(ownerModId, new HandbookExtensions.PageDomain(pageCode, domain));
    }

    /// <summary>
    /// Contract 3. The domain (mod id) the page <paramref name="pageCode"/> counts for, as indexed now (overrides included; lower-case for
    /// an override, else as resolved), or null when the page does not exist or is not indexed yet (or without a session). Main thread.
    /// </summary>
    public static string? GetPageDomain(string pageCode)
    {
        if (string.IsNullOrEmpty(pageCode) || HandbookRuntime.Current?.Session is not { } session || !session.Pages.Knows(pageCode)
            || !session.Indexer.Index.TryGet(pageCode, out HandbookEntry? entry) || entry is null)
        {
            return null;
        }
        return string.IsNullOrEmpty(entry.Domain) ? null : entry.Domain;
    }

    // ---------- recipe component sources (contract 3) ----------

    /// <summary>
    /// Contract 3. Registers a recipe component source for a mod with a recipe system of its own: <paramref name="recipes"/> returns
    /// recipes as <c>(Output, Inputs)</c>, "<c>Output</c> is made from <c>Inputs</c>" (ingredients and tools alike). They feed the
    /// <c>"components"</c> group of <see cref="SearchGroups"/> (scopes <c>"all"</c> and <c>"components"</c>) like the game's recipes, in both
    /// directions: the output's page is found by the names of its inputs ("made from"), and each input's page by the output's name ("used
    /// in"). Pages are matched by page code (<see cref="PageCodeForStack"/>; a stack whose own page code the handbook lacks maps to every
    /// page of its item); names are the stacks' <c>GetName()</c>.
    /// <para>
    /// Thread and timing: called on the main thread, once per build, when the build's recipe component scan starts (after the recipe pages);
    /// enumerate everything there (the stacks are copied then and read on a background thread). Registering or disposing a source once the
    /// scan has started makes EvenBetterHandbook scan again (the next frame; after the build quietly, the status stays <c>ready</c>). Null
    /// outputs, null inputs and recipes without an input are skipped. A source that throws is logged once per mod as a Warning and all its
    /// recipes of that scan are ignored. Lifetime as <see cref="RegisterSearchKeywords"/>.
    /// </para>
    /// </summary>
    /// <param name="ownerModId">The registering mod's id (for the log).</param>
    /// <param name="recipes">The recipes (null: none).</param>
    public static IDisposable RegisterComponentSource(string ownerModId, System.Func<IEnumerable<(ItemStack Output, ItemStack[] Inputs)>?> recipes)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        return HandbookExtensions.ComponentSources.Register(ownerModId, recipes);
    }

    // ---------- custom categories and search scopes (contract 3) ----------

    /// <summary>
    /// Contract 3. Registers a custom category for the category filter: its code is <c>"custom:" + ownerModId + ":" + code</c> (a
    /// <paramref name="code"/> that already is that full code is kept as it is). <paramref name="contains"/> is asked for every page when it
    /// is indexed; the category keeps exactly the pages it returns true for, of every kind (like a mod category). It is listed by
    /// <see cref="GetCategories"/> after the mod categories (sorted by label) while it contains a page that exists, appears in
    /// EvenBetterHandbook's own category dropdown (on every tab the filter applies to, Guides included) and is taken by
    /// <see cref="SearchGroups"/>, <see cref="OpenSearch"/> and <c>handbooksearch://?category=...</c>. <paramref name="label"/> is shown
    /// as it is, or, starting with <c>@</c>, translated as a lang key (<c>"@mymod:category-alloys"</c>; no translation: the key; <c>@@</c>
    /// escapes a literal <c>@</c>). The same full code registered twice is one category (the oldest registration's label; a page is in it
    /// when either says so). Thread, timing and lifetime as <see cref="RegisterSearchKeywords"/> (a throwing callback counts as "not in it",
    /// logged once per mod).
    /// </summary>
    /// <param name="ownerModId">The registering mod's id: part of the code (no <c>':'</c>, no whitespace).</param>
    /// <param name="code">The category's own code (no whitespace).</param>
    /// <param name="label">The label, or <c>"@langkey"</c>.</param>
    /// <param name="contains">Whether the page is in the category.</param>
    /// <exception cref="ArgumentException">The owner or the code is blank or invalid.</exception>
    public static IDisposable RegisterCategory(string ownerModId, string code, string label, System.Func<GuiHandbookPage, bool> contains)
    {
        ArgumentNullException.ThrowIfNull(contains);
        string full = HandbookCustomCodes.Make(ownerModId, code);
        return HandbookExtensions.Categories.Register(ownerModId, new HandbookExtensions.CustomCategory(full, label ?? "", contains));
    }

    /// <summary>
    /// Contract 3. Registers a custom search scope: its code is <c>"custom:" + ownerModId + ":" + code</c> (a <paramref name="code"/>
    /// that already is that full code is kept as it is). <paramref name="text"/> is asked for every page when it is indexed and returns
    /// the text this scope searches for the page (null / empty: the page is not found by this scope); it is indexed as a field of its own,
    /// made search friendly like the page text, matched with vanilla's rule (each search word a case-insensitive substring, the words
    /// OR-ed). The scope is listed by <see cref="GetSearchScopes"/> after the built-in scopes, appears in EvenBetterHandbook's own search
    /// options menu and is taken by <see cref="SearchGroups"/>, <see cref="OpenSearch"/> and <c>handbooksearch://?scope=...</c>. With it,
    /// <see cref="SearchGroups"/> searches ONLY those texts and returns the matching tutorials (group <c>"tutorials"</c>) and the other
    /// matching pages in the group <c>"scope"</c>, labelled with the scope's name, ordered by search weight (with ranking boosts), then
    /// shorter title, then page order. The scope <c>"all"</c> does not search custom scope texts. Label as <see cref="RegisterCategory"/>.
    /// The same full code registered twice is one scope (the oldest registration's label; the texts of both are searched). Thread, timing
    /// and lifetime as <see cref="RegisterSearchKeywords"/> (a throwing callback gives no text, logged once per mod).
    /// </summary>
    /// <param name="ownerModId">The registering mod's id: part of the code (no <c>':'</c>, no whitespace).</param>
    /// <param name="code">The scope's own code (no whitespace).</param>
    /// <param name="label">The label, or <c>"@langkey"</c>.</param>
    /// <param name="text">The page's text for this scope, or null.</param>
    /// <exception cref="ArgumentException">The owner or the code is blank or invalid.</exception>
    public static IDisposable RegisterSearchScope(string ownerModId, string code, string label, System.Func<GuiHandbookPage, string?> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string full = HandbookCustomCodes.Make(ownerModId, code);
        return HandbookExtensions.Scopes.Register(ownerModId, new HandbookExtensions.CustomScope(full, label ?? "", text));
    }

    // ---------- ranking boosts (contract 3) ----------

    /// <summary>
    /// Contract 3. Registers a ranking boost: <paramref name="boost"/> is asked for every page when it is indexed and returns a static boost
    /// for it (0: none). The boosts of every registration are summed (NaN and infinite values count as 0) and clamped to [-10, 10], then
    /// added to the page's search weight (vanilla <c>1 + SearchWeightOffset</c>; text pages 2, item pages usually 1) wherever the weight
    /// orders results: in <see cref="Search"/> and the <c>"tutorials"</c>, <c>"title"</c> and <c>"body"</c> groups after the title and
    /// keyword match counts (so it reorders pages that match equally well), and first in the <c>"components"</c> and custom scope groups.
    /// It never changes which pages match, nor the browse order. Evaluated at index time only, never per keystroke. Thread, timing and
    /// lifetime as <see cref="RegisterSearchKeywords"/> (a throwing callback gives 0, logged once per mod).
    /// </summary>
    /// <param name="ownerModId">The registering mod's id (for the log).</param>
    /// <param name="boost">The page's boost.</param>
    public static IDisposable RegisterRankingBoost(string ownerModId, System.Func<GuiHandbookPage, float> boost)
    {
        ArgumentNullException.ThrowIfNull(boost);
        return HandbookExtensions.RankingBoosts.Register(ownerModId, boost);
    }

    // ---------- page refresh (contract 3) ----------

    /// <summary>
    /// Contract 3. Reads the page <paramref name="pageCode"/> again (its <c>GetPageText</c> title and text, <c>CategoryCode</c>,
    /// <c>IsDuplicate</c>, <c>SearchWeightOffset</c>, <c>Visible</c>, and the values of the registrations: search keywords, exclusion,
    /// domain, custom categories, custom scope texts, ranking boost) and re-indexes it, without a rebuild: for a page whose content or flags changed with game state. While the build still runs the refresh waits for its end.
    /// False when the page does not exist (or without a session). Main thread.
    /// </summary>
    public static bool RefreshPage(string pageCode)
        => !string.IsNullOrEmpty(pageCode) && (HandbookRuntime.Current?.Session?.RefreshPages(new[] { pageCode }) ?? 0) > 0;

    /// <summary>Contract 3. <see cref="RefreshPage"/> for every code; returns how many of them exist. Main thread.</summary>
    public static int RefreshPages(IEnumerable<string> pageCodes)
    {
        ArgumentNullException.ThrowIfNull(pageCodes);
        return HandbookRuntime.Current?.Session?.RefreshPages(pageCodes) ?? 0;
    }

    // ---------- events (contract 3) ----------

    /// <summary>
    /// Contract 3. A page was opened (shown): by EvenBetterHandbook's own window (list click, link, Back, hotkey, API), or routed to the
    /// presenter (<see cref="OpenPage"/>, links, hotkeys, the vanilla dialog stand-in) when its <c>openPage</c> returned true, or reported by
    /// the presenter (<see cref="NotifyPageOpened"/>). Once per open. Main thread; exceptions of handlers are logged and contained.
    /// Subscriptions end with the game session: subscribe in StartClientSide.
    /// </summary>
    public static event Action<string>? PageOpened
    {
        add => HandbookEvents.PageOpened += value;
        remove => HandbookEvents.PageOpened -= value;
    }

    /// <summary>
    /// Contract 3. A search was executed with a new state <c>(query, tabCode, category, scope)</c> (query "" = browse; tabCode null =
    /// Everything; category null = no filter; scope a code of <see cref="GetSearchScopes"/>). Debounced: typed text is raised once the typing
    /// pauses (400 ms), a tab / category / scope change or an <see cref="Open"/> / <see cref="OpenSearch"/> / link search at once, and a
    /// search equal to the last one raised is not raised again (re-filters while the index fills are not searches). For a search routed to
    /// a presenter that does not report it itself (<see cref="NotifySearchChanged"/>), the values are the requested ones (null: not
    /// given). Main thread. Subscriptions end with the game session.
    /// </summary>
    public static event Action<string, string?, string?, string?>? SearchChanged
    {
        add => HandbookEvents.SearchChanged += value;
        remove => HandbookEvents.SearchChanged -= value;
    }

    /// <summary>
    /// Contract 3. The handbook build finished (<see cref="GetStatus"/> phase <c>ready</c> or <c>incomplete</c>): once per build, also after
    /// <see cref="Rebuild"/>, <c>.debug reloadhandbook</c> and a hotkey change rebuild. Main thread. Subscriptions end with the game
    /// session.
    /// </summary>
    public static event Action? Ready
    {
        add => HandbookEvents.Ready += value;
        remove => HandbookEvents.Ready -= value;
    }

    /// <summary>
    /// Contract 3. A bookmark was added (<c>true</c>) or removed (<c>false</c>), by EvenBetterHandbook's window or <see cref="SetBookmarked"/>
    /// (raised after <see cref="Changed"/>). Main thread. Subscriptions end with the game session.
    /// </summary>
    public static event Action<string, bool>? BookmarksChanged
    {
        add => HandbookEvents.BookmarksChanged += value;
        remove => HandbookEvents.BookmarksChanged -= value;
    }

    /// <summary>
    /// Contract 3, for skin presenters: report that your window showed the page <paramref name="pageCode"/> through its own navigation
    /// (list clicks, Back, links inside composed pages your <c>openDetailPageFor</c> follows), so <see cref="PageOpened"/> is raised.
    /// Calling it from your <c>openPage</c> callback is fine too: an open EvenBetterHandbook routes to you is raised once either way. Main
    /// thread.
    /// </summary>
    public static void NotifyPageOpened(string pageCode) => HandbookEvents.RaisePageOpened(pageCode);

    /// <summary>
    /// Contract 3, for skin presenters: report every search your window executes (each keystroke is fine: typing is debounced), so
    /// <see cref="SearchChanged"/> is raised with your real state. Calling it from <c>open</c> / <c>openSearch</c> is fine too (an
    /// <see cref="Open"/> / <see cref="OpenSearch"/> routed to you is then raised from your report, once). Main thread.
    /// </summary>
    public static void NotifySearchChanged(string? query, string? tabCode, string? category, string? scope)
        => HandbookEvents.ObserveSearch(new HandbookSearchState(query ?? "", string.IsNullOrEmpty(tabCode) ? null : tabCode,
            string.IsNullOrEmpty(category) ? null : category, string.IsNullOrEmpty(scope) ? null : scope),
            HandbookRuntime.Current?.NowMs ?? Environment.TickCount64);
}
