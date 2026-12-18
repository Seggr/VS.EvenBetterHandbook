using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// The registrations of the public API's extension points (contract 3; <c>HandbookApi.Register*</c> / <c>Add*</c>), process-wide like the
/// presenter slot: a mod may register in its StartClientSide before EvenBetterHandbook's runtime or the world's build exists. Per game
/// session: <see cref="Clear"/> runs when the game session ends (the mod system's Dispose). Main thread (the registries themselves are
/// thread-safe).
/// <para>
/// How an extension point works (search keywords, search exclusions, page domain overrides, custom categories, custom search scopes and
/// ranking boosts): a <see cref="HandbookRegistry{T}"/> here whose <c>changed</c> callback calls <see cref="OnChanged"/>
/// (a page code when only that page is affected, null for "any page"); the per-page values are computed at index time in
/// <see cref="HandbookPageExtras"/> (main thread, inside the build's frame budget, every consumer callback through
/// <see cref="Guard{T}"/>) and stored on the index entry; a change after the build is applied by the builder's extras pass
/// (<see cref="HandbookBuilder.ExtrasChanged"/>: only the entries whose values changed are patched, <see cref="Search.HandbookIndexer.EnqueuePatch"/>),
/// or by <see cref="HandbookBuilder.RefreshPages"/> for single pages. The recipe component sources are not per page: they are read when
/// the build's component scan starts, and a change makes the builder scan again (<see cref="HandbookBuilder.ComponentSourcesChanged"/>).
/// </para>
/// </summary>
internal static class HandbookExtensions
{
    /// <summary>Search keyword providers (<c>RegisterSearchKeywords</c>): any page may be affected.</summary>
    public static readonly HandbookRegistry<System.Func<GuiHandbookPage, IEnumerable<string>?>> KeywordProviders = new((_, _) => OnChanged(null));

    /// <summary>Fixed keywords of one page (<c>AddSearchKeywords</c>): only that page is affected.</summary>
    public static readonly HandbookRegistry<PageKeywords> PageKeywordsRegistry = new((r, _) => OnChanged(r.Value.PageCode));

    /// <summary>Search exclusions (<c>RegisterSearchExclusion</c>): any page may be affected.</summary>
    public static readonly HandbookRegistry<System.Func<GuiHandbookPage, bool>> SearchExclusions = new((_, _) => OnChanged(null));

    /// <summary>Page domain providers (<c>RegisterPageDomain</c>): any page may be affected.</summary>
    public static readonly HandbookRegistry<System.Func<GuiHandbookPage, string?>> DomainProviders = new((_, _) => OnChanged(null));

    /// <summary>Fixed domains of one page (<c>SetPageDomain</c>): only that page is affected.</summary>
    public static readonly HandbookRegistry<PageDomain> PageDomains = new((r, _) => OnChanged(r.Value.PageCode));

    /// <summary>Recipe component sources (<c>RegisterComponentSource</c>): the component index is made again.</summary>
    public static readonly HandbookRegistry<System.Func<IEnumerable<(ItemStack Output, ItemStack[] Inputs)>?>> ComponentSources =
        new((_, _) => OnComponentSourcesChanged());

    /// <summary>Custom categories (<c>RegisterCategory</c>): any page may be affected.</summary>
    public static readonly HandbookRegistry<CustomCategory> Categories = new((_, _) => OnChanged(null));

    /// <summary>Custom search scopes (<c>RegisterSearchScope</c>): any page may be affected.</summary>
    public static readonly HandbookRegistry<CustomScope> Scopes = new((_, _) => OnChanged(null));

    /// <summary>Ranking boosts (<c>RegisterRankingBoost</c>): any page may be affected.</summary>
    public static readonly HandbookRegistry<System.Func<GuiHandbookPage, float>> RankingBoosts = new((_, _) => OnChanged(null));

    /// <summary>The keywords <c>AddSearchKeywords</c> gave one page.</summary>
    public sealed record PageKeywords(string PageCode, string[] Keywords);

    /// <summary>The domain <c>SetPageDomain</c> gave one page (normalised, <see cref="HandbookDomainOverrides.Normalize"/>).</summary>
    public sealed record PageDomain(string PageCode, string Domain);

    /// <summary>A custom category (<c>RegisterCategory</c>): its full code, raw label (may be <c>"@langkey"</c>) and membership test.</summary>
    public sealed record CustomCategory(string Code, string Label, System.Func<GuiHandbookPage, bool> Contains);

    /// <summary>A custom search scope (<c>RegisterSearchScope</c>): its full code, raw label (may be <c>"@langkey"</c>) and page text.</summary>
    public sealed record CustomScope(string Code, string Label, System.Func<GuiHandbookPage, string?> Text);

    private static readonly HandbookOnceLog Failures = new();
    private static long keywordsIndexRevision = -1;
    private static Dictionary<string, List<string>> keywordsIndex = new(StringComparer.Ordinal);

    private static long domainIndexRevision = -1;
    private static Dictionary<string, string> domainIndex = new(StringComparer.Ordinal);

    /// <summary>Whether a consumer registered anything that is evaluated per page.</summary>
    public static bool HasPageCallbacks => KeywordProviders.Count > 0 || SearchExclusions.Count > 0 || DomainProviders.Count > 0
        || Categories.Count > 0 || Scopes.Count > 0 || RankingBoosts.Count > 0;

    /// <summary>
    /// The domain <c>SetPageDomain</c> gave <paramref name="pageCode"/>: the oldest registration still alive wins; null when none. Main
    /// thread.
    /// </summary>
    public static string? DomainFor(string pageCode)
    {
        if (PageDomains.Count == 0 || string.IsNullOrEmpty(pageCode))
        {
            return null;
        }
        long revision = PageDomains.Revision;
        if (revision != domainIndexRevision)
        {
            var index = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (HandbookRegistration<PageDomain> registration in PageDomains.Snapshot)
            {
                index.TryAdd(registration.Value.PageCode, registration.Value.Domain);
            }
            domainIndex = index;
            domainIndexRevision = revision;
        }
        return domainIndex.TryGetValue(pageCode, out string? domain) ? domain : null;
    }

    /// <summary>The custom categories in registration order, one per code (the oldest registration of a code gives the label): (code, raw label).</summary>
    public static List<(string Code, string Label)> CategoryList() => Distinct(Categories.Snapshot, r => (r.Value.Code, r.Value.Label));

    /// <summary>The custom search scopes in registration order, one per code (the oldest registration of a code gives the label).</summary>
    public static List<(string Code, string Label)> ScopeList() => Distinct(Scopes.Snapshot, r => (r.Value.Code, r.Value.Label));

    /// <summary>Whether a custom search scope with the code <paramref name="code"/> is registered (ordinal).</summary>
    public static bool HasScope(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return false;
        }
        foreach (HandbookRegistration<CustomScope> registration in Scopes.Snapshot)
        {
            if (string.Equals(registration.Value.Code, code, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static List<(string Code, string Label)> Distinct<T>(IReadOnlyList<HandbookRegistration<T>> registrations,
        System.Func<HandbookRegistration<T>, (string Code, string Label)> read)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<(string Code, string Label)>();
        foreach (HandbookRegistration<T> registration in registrations)
        {
            (string code, string label) = read(registration);
            if (seen.Add(code))
            {
                list.Add((code, label));
            }
        }
        return list;
    }

    /// <summary>The raw keywords <c>AddSearchKeywords</c> gave <paramref name="pageCode"/> (every registration, in order), or null. Main thread.</summary>
    public static IReadOnlyList<string>? KeywordsFor(string pageCode)
    {
        if (PageKeywordsRegistry.Count == 0 || string.IsNullOrEmpty(pageCode))
        {
            return null;
        }
        long revision = PageKeywordsRegistry.Revision;
        if (revision != keywordsIndexRevision)
        {
            var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (HandbookRegistration<PageKeywords> registration in PageKeywordsRegistry.Snapshot)
            {
                if (!index.TryGetValue(registration.Value.PageCode, out List<string>? list))
                {
                    list = new List<string>();
                    index[registration.Value.PageCode] = list;
                }
                list.AddRange(registration.Value.Keywords);
            }
            keywordsIndex = index;
            keywordsIndexRevision = revision;
        }
        return keywordsIndex.TryGetValue(pageCode, out List<string>? keywords) ? keywords : null;
    }

    /// <summary>
    /// Calls a consumer's callback: an exception is contained, logged once per owner and <paramref name="what"/> per game session as a
    /// Warning naming the mod, and gives <paramref name="failed"/> (its result is ignored).
    /// </summary>
    public static T Guard<T>(string owner, string what, Func<T> call, T failed)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            ReportFailure(owner, what, ex);
            return failed;
        }
    }

    /// <summary>Logs a consumer's failure once per owner and <paramref name="what"/> per game session (Warning).</summary>
    public static void ReportFailure(string owner, string what, Exception ex)
    {
        if (!Failures.First(owner + "|" + what))
        {
            return;
        }
        ILogger? logger = HandbookRuntime.Current?.Logger;
        logger?.Warning("[EvenBetterHandbook] the {0} of {1} failed; its result is ignored (further failures of it this session are not logged): {2}",
            what, owner, ex);
    }

    /// <summary>
    /// A registration changed: the running session's builder refreshes the affected pages (<paramref name="pageCode"/>, or every page for
    /// null) once its build is done. Nothing to do without a session (the next build reads every registration).
    /// </summary>
    private static void OnChanged(string? pageCode)
    {
        try
        {
            HandbookRuntime.Current?.Session?.Builder.ExtrasChanged(pageCode);
        }
        catch (Exception ex)
        {
            HandbookRuntime.Current?.Logger.Warning("[EvenBetterHandbook] applying a changed handbook API registration failed: {0}", ex);
        }
    }

    /// <summary>
    /// A recipe component source was registered or disposed: the running session's builder makes the component index again (once its
    /// scan has started in the current build). Nothing to do without a session (the next build reads every source).
    /// </summary>
    private static void OnComponentSourcesChanged()
    {
        try
        {
            HandbookRuntime.Current?.Session?.Builder.ComponentSourcesChanged();
        }
        catch (Exception ex)
        {
            HandbookRuntime.Current?.Logger.Warning("[EvenBetterHandbook] applying a changed recipe component source failed: {0}", ex);
        }
    }

    /// <summary>The game session ended: every registration, event subscription and failure note is dropped.</summary>
    public static void Clear()
    {
        KeywordProviders.Clear();
        PageKeywordsRegistry.Clear();
        SearchExclusions.Clear();
        DomainProviders.Clear();
        PageDomains.Clear();
        ComponentSources.Clear();
        Categories.Clear();
        Scopes.Clear();
        RankingBoosts.Clear();
        domainIndex = new Dictionary<string, string>(StringComparer.Ordinal);
        domainIndexRevision = -1;
        keywordsIndex = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        keywordsIndexRevision = -1;
        Failures.Clear();
        HandbookEvents.Clear();
    }
}
