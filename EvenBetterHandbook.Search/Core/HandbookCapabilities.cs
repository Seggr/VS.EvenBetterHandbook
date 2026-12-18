using System;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The stable capability names of the public API (<c>HandbookApi.HasCapability</c> / <c>GetCapabilities</c>), pure. A capability names a
/// feature a caller may want to check for without comparing contract versions: the additions made within a contract without a version bump
/// and every contract 3 feature. Names never change meaning; <see cref="Implemented"/> lists the ones this build has (every name defined
/// here).
/// </summary>
public static class HandbookCapabilities
{
    // ---------- added within contract 1 / 2 (shipped without a version bump) ----------

    /// <summary><c>HandbookApi.ResetRowTextures</c> (added within contract 1).</summary>
    public const string ResetRowTextures = "resetRowTextures";

    /// <summary><c>GetCategories</c> lists the mod categories <c>"mod:" + modid</c> and <c>SearchGroups</c> takes them (within contract 2).</summary>
    public const string ModCategories = "modCategories";

    /// <summary>The category filter also applies on the Guides tab (<c>"guide"</c>) (within contract 2).</summary>
    public const string GuidesCategoryFilter = "guidesCategoryFilter";

    // ---------- contract 3 ----------

    /// <summary><c>ContractVersion</c>, <c>HasCapability</c>, <c>GetCapabilities</c>.</summary>
    public const string Capabilities = "capabilities";

    /// <summary><c>RegisterSearchKeywords</c>, <c>AddSearchKeywords</c> and the collectible attribute <c>handbook.searchKeywords</c>.</summary>
    public const string SearchKeywords = "searchKeywords";

    /// <summary><c>RegisterSearchExclusion</c> and the collectible attribute <c>handbook.excludeFromSearch</c>.</summary>
    public const string SearchExclusion = "searchExclusion";

    /// <summary>Attribute Rendering Library's <c>IHandbookARL.ExcludeFromHandbookSearch</c> is honoured (when that mod is loaded).</summary>
    public const string ArlSearchExclusion = "arlSearchExclusion";

    /// <summary><c>OpenSearch(query, tabCode, category, scope)</c> and the <c>RegisterPresenter</c> overload taking <c>openSearch</c>.</summary>
    public const string OpenSearch = "openSearch";

    /// <summary><c>handbooksearch://?q=...&amp;tab=...&amp;category=...&amp;scope=...</c> links.</summary>
    public const string SearchLinkState = "searchLinkState";

    /// <summary>The events <c>PageOpened</c>, <c>SearchChanged</c>, <c>Ready</c>, <c>BookmarksChanged</c> and <c>NotifyPageOpened</c> / <c>NotifySearchChanged</c>.</summary>
    public const string Events = "events";

    /// <summary><c>RefreshPage</c> / <c>RefreshPages</c>.</summary>
    public const string RefreshPages = "refreshPages";

    /// <summary><c>GetPageStack</c> (the stack an item page or its stand-in shows).</summary>
    public const string PageStack = "pageStack";

    /// <summary><c>RegisterPageDomain</c>, <c>SetPageDomain</c>, <c>GetPageDomain</c>: overriding the domain (mod) a page counts for.</summary>
    public const string PageDomainOverride = "pageDomainOverride";

    /// <summary><c>RegisterComponentSource</c>: other mods' recipes feed the components search.</summary>
    public const string RecipeComponentProviders = "recipeComponentProviders";

    /// <summary><c>RegisterCategory</c>: custom categories (<c>"custom:" + owner + ":" + code</c>) for the category filter.</summary>
    public const string CustomCategories = "customCategories";

    /// <summary><c>RegisterSearchScope</c>: custom search scopes (<c>"custom:" + owner + ":" + code</c>).</summary>
    public const string CustomSearchScopes = "customSearchScopes";

    /// <summary><c>RegisterRankingBoost</c>: static per-page ranking boosts.</summary>
    public const string RankingBoosts = "rankingBoosts";

    /// <summary>Every name this build implements, in a stable order (a copy per call).</summary>
    public static string[] Implemented() => new[]
    {
        ResetRowTextures, ModCategories, GuidesCategoryFilter, Capabilities, SearchKeywords, SearchExclusion, ArlSearchExclusion, OpenSearch,
        SearchLinkState, Events, RefreshPages, PageStack, PageDomainOverride, RecipeComponentProviders, CustomCategories, CustomSearchScopes,
        RankingBoosts,
    };

    /// <summary>Every name defined (implemented or planned), in a stable order (a copy per call). Every defined name is implemented now.</summary>
    public static string[] Defined() => Implemented();

    /// <summary>Whether <paramref name="name"/> is implemented (ordinal, case-sensitive; null / empty: false).</summary>
    public static bool Has(string? name) => !string.IsNullOrEmpty(name) && Array.IndexOf(Implemented(), name) >= 0;
}
