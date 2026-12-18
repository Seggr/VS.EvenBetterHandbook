using System;
using System.Collections.Generic;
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
/// EvenBetterHandbook's public API for skin mods (e.g. BetterUIX) and other mods, contract <see cref="Version"/> 2 (2 added the tiered
/// search: <see cref="SearchGroups"/>, <see cref="GetCategories"/>, <see cref="GetSearchScopes"/>, <see cref="StatusRevision"/>; every member of 1 is
/// unchanged). Meant to be found
/// by reflection, with no compile-time reference either way: <c>Type.GetType("EvenBetterHandbook.Api.HandbookApi, EvenBetterHandbook")</c>
/// (or a scan of the loaded assemblies for that full name), then bind members by name and signature. Every signature uses only BCL and
/// Vintage Story API types. Names, signatures and semantics are stable within a contract version; any change bumps
/// <see cref="Version"/>. See docs/API.md.
/// <para>
/// Threading: main thread only (the game's client thread), except <see cref="Version"/>. Nothing here throws for a missing session:
/// before the world's LevelFinalize, after leaving the world, or when EvenBetterHandbook is disabled, <see cref="IsReady"/> is false
/// and the queries return empty results.
/// </para>
/// </summary>
public static class HandbookApi
{
    /// <summary>The API contract version. Bumped on any breaking change of a member below.</summary>
    public const int Version = 2;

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
    /// Compare with the last value seen to know whether to refresh.
    /// </summary>
    public static long Revision => (HandbookRuntime.Current?.Revision ?? 0) + HandbookRuntime.Presenters.Revision;

    /// <summary>Raised on the main thread when <see cref="Revision"/> changed. Exceptions of handlers are logged and contained.</summary>
    public static event Action? Changed
    {
        add => HandbookRuntime.Changed += value;
        remove => HandbookRuntime.Changed -= value;
    }

    /// <summary>
    /// Contract 2. Increments whenever <see cref="GetStatus"/> may have changed (polled by the session at most every 250 ms): on every
    /// <see cref="Revision"/> change and on progress alone (e.g. the recipe component scan's count), which does not move
    /// <see cref="Revision"/>. Poll it to refresh a status line without re-filtering; no event.
    /// </summary>
    public static long StatusRevision => HandbookRuntime.Current?.StatusRevision ?? 0;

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
            result[i] = (tabs[i].CategoryCode, Lang.Get(tabs[i].LangKey), tabs[i].GapBefore);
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
    /// domains get none. No "all" entry. Empty without a session. Contract 2 (the mod categories were added within contract 2).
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
    /// <c>("components", "Components")</c>, <c>("body", "Body")</c>; labels localized. Works without a session. Contract 2.
    /// </summary>
    public static IReadOnlyList<(string Code, string Label)> GetSearchScopes()
    {
        IReadOnlyList<HandbookSearchScope> scopes = HandbookSearchScopes.Ordered;
        var result = new (string Code, string Label)[scopes.Count];
        for (int i = 0; i < scopes.Count; i++)
        {
            result[i] = (HandbookSearchScopes.Code(scopes[i]), Lang.Get(HandbookSearchScopes.LangKey(scopes[i])));
        }
        return result;
    }

    /// <summary>
    /// The tiered search. With a non-empty <paramref name="query"/>: the groups <c>"tutorials"</c> (matching tutorial pages, pinned first),
    /// <c>"title"</c>, <c>"components"</c> (the query matches the name of an ingredient or tool of a recipe making the page's item, or of
    /// an output of a recipe using it), <c>"body"</c>, in that order, empty groups left out, each page once in its highest group;
    /// <paramref name="scope"/> <c>"title"</c> / <c>"components"</c> / <c>"body"</c> returns only the tutorials matching that field plus
    /// that one group, null / <c>"all"</c> (or an unknown code) every group. Order inside the groups: title and tutorials vanilla's
    /// order, components search weight then shorter title, body vanilla's text order. With an empty or null query: <c>"tutorials"</c>
    /// (on tabs that list tutorials) then <c>"pages"</c>, in handbook order (the Bookmarks tab: bookmark order).
    /// <paramref name="tabCode"/> as in <see cref="Search"/> (null = everything, <c>"bookmarks"</c> = the bookmarked pages).
    /// <paramref name="category"/> null / empty = no filter; an item category code: only the item pages of that creative tab code stay
    /// (every page that is not an item page stays); a mod category code <c>"mod:" + modid</c>: only that mod's pages stay, of every kind.
    /// The filter applies on Everything, Blocks and Items, Guides and Bookmarks, and is ignored on the other tabs. <c>Total</c> counts the pages across all groups; at most <paramref name="max"/> pages are returned across the
    /// groups in order (0 or less = no limit); a group cut to nothing by the limit is left out. <c>Label</c> is the localized group name.
    /// Only pages that exist right now are listed and counted. Contract 2.
    /// </summary>
    public static (IReadOnlyList<(string Group, string Label, IReadOnlyList<GuiHandbookPage> Pages)> Groups, int Total) SearchGroups(string? query,
        string? tabCode, string? category, string? scope, int max)
    {
        if (HandbookRuntime.Current?.Session is not { } session)
        {
            return (Array.Empty<(string, string, IReadOnlyList<GuiHandbookPage>)>(), 0);
        }
        (List<(HandbookTier Tier, List<GuiHandbookPage> Pages)> groups, int total) =
            session.SearchGroups(query, tabCode, category, HandbookSearchScopes.Parse(scope), max);
        var result = new (string Group, string Label, IReadOnlyList<GuiHandbookPage> Pages)[groups.Count];
        for (int i = 0; i < groups.Count; i++)
        {
            result[i] = (HandbookTierCodes.Code(groups[i].Tier), Lang.Get(HandbookTierCodes.LangKey(groups[i].Tier)), groups[i].Pages);
        }
        return (result, total);
    }

    /// <summary>
    /// Every page of the tab <paramref name="tabCode"/> (null = everything) in handbook order (the Bookmarks tab: bookmark order);
    /// <see cref="Search"/> with no text.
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

    /// <summary>The mod id of the active presenter, or null when EvenBetterHandbook's own window is used.</summary>
    public static string? PresenterOwner => HandbookRuntime.Presenters.Current?.Owner;
}
