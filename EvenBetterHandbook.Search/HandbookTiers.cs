using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Search;

/// <summary>Which page field a tiered search looks at (the search options menu).</summary>
public enum HandbookSearchScope
{
    /// <summary>Title, components and body ("Everything").</summary>
    All = 0,

    /// <summary>The page title only.</summary>
    Title,

    /// <summary>The component names only (<see cref="HandbookEntry.Components"/>).</summary>
    Components,

    /// <summary>The page text only (vanilla's body text).</summary>
    Body,
}

/// <summary>The stable codes of <see cref="HandbookSearchScope"/> (public API strings) and what each scope searches (pure).</summary>
public static class HandbookSearchScopes
{
    /// <summary>Code of <see cref="HandbookSearchScope.All"/>.</summary>
    public const string All = "all";

    /// <summary>Code of <see cref="HandbookSearchScope.Title"/>.</summary>
    public const string Title = "title";

    /// <summary>Code of <see cref="HandbookSearchScope.Components"/>.</summary>
    public const string Components = "components";

    /// <summary>Code of <see cref="HandbookSearchScope.Body"/>.</summary>
    public const string Body = "body";

    /// <summary>The scopes in menu order: Everything, Title, Components, Body.</summary>
    public static IReadOnlyList<HandbookSearchScope> Ordered { get; } =
        new[] { HandbookSearchScope.All, HandbookSearchScope.Title, HandbookSearchScope.Components, HandbookSearchScope.Body };

    /// <summary>The scope of <paramref name="code"/> (ordinal); null, empty or unknown codes give <see cref="HandbookSearchScope.All"/>.</summary>
    public static HandbookSearchScope Parse(string? code) => code switch
    {
        Title => HandbookSearchScope.Title,
        Components => HandbookSearchScope.Components,
        Body => HandbookSearchScope.Body,
        _ => HandbookSearchScope.All,
    };

    /// <summary>The code of <paramref name="scope"/> (<see cref="All"/> for values out of range).</summary>
    public static string Code(HandbookSearchScope scope) => scope switch
    {
        HandbookSearchScope.Title => Title,
        HandbookSearchScope.Components => Components,
        HandbookSearchScope.Body => Body,
        _ => All,
    };

    /// <summary>The lang key of the scope's label (<c>evenbetterhandbook:scope-{code}</c>).</summary>
    public static string LangKey(HandbookSearchScope scope) => "evenbetterhandbook:scope-" + Code(scope);

    /// <summary>Whether <paramref name="scope"/> looks at the title.</summary>
    public static bool SearchesTitle(HandbookSearchScope scope) => scope is HandbookSearchScope.All or HandbookSearchScope.Title;

    /// <summary>Whether <paramref name="scope"/> looks at the component names.</summary>
    public static bool SearchesComponents(HandbookSearchScope scope) => scope is HandbookSearchScope.All or HandbookSearchScope.Components;

    /// <summary>Whether <paramref name="scope"/> looks at the body text.</summary>
    public static bool SearchesBody(HandbookSearchScope scope) => scope is HandbookSearchScope.All or HandbookSearchScope.Body;
}

/// <summary>A result group of the tiered search, in display order.</summary>
public enum HandbookTier
{
    /// <summary>Matching tutorial pages, pinned first.</summary>
    Tutorials = 0,

    /// <summary>Pages whose title matches.</summary>
    Title,

    /// <summary>Pages whose component names match (and whose title does not).</summary>
    Components,

    /// <summary>Pages whose text matches (and whose title and components do not).</summary>
    Body,

    /// <summary>Browse (no search text): every other page in handbook order.</summary>
    Pages,

    /// <summary>
    /// Pages whose text for a custom search scope matches (API contract 3, <c>HandbookApi.RegisterSearchScope</c>): the only group besides
    /// the tutorials when a custom scope is searched.
    /// </summary>
    Scope,
}

/// <summary>The stable codes of <see cref="HandbookTier"/> (public API strings).</summary>
public static class HandbookTierCodes
{
    /// <summary>
    /// The code of <paramref name="tier"/>: <c>tutorials</c>, <c>title</c>, <c>components</c>, <c>body</c>, <c>scope</c> (a custom search
    /// scope's group) or <c>pages</c>.
    /// </summary>
    public static string Code(HandbookTier tier) => tier switch
    {
        HandbookTier.Tutorials => "tutorials",
        HandbookTier.Title => "title",
        HandbookTier.Components => "components",
        HandbookTier.Body => "body",
        HandbookTier.Scope => "scope",
        _ => "pages",
    };

    /// <summary>The lang key of the group label (<c>evenbetterhandbook:group-{code}</c>).</summary>
    public static string LangKey(HandbookTier tier) => "evenbetterhandbook:group-" + Code(tier);
}

/// <summary>One non-empty group of a tiered result.</summary>
/// <param name="Tier">The group.</param>
/// <param name="Hits">Its pages, best first.</param>
public sealed record HandbookTierGroup(HandbookTier Tier, IReadOnlyList<HandbookHit> Hits);

/// <summary>
/// The tiered handbook search (pure): matching tutorials pinned first, then title matches, then component matches, then body matches;
/// each page appears once, in its highest group. Matching uses vanilla's search text rules (<see cref="HandbookRanking"/>: the words
/// OR-ed, substring, case-insensitive). Order inside the groups: tutorials, title and body vanilla's comparator
/// (<see cref="HandbookRanking.Compare"/>: strict title matches, title matches, keyword matches, search weight, shorter title, text
/// matches, page order); components search weight, then shorter title, then page order (<see cref="CompareComponents"/>).
/// <para>
/// Search keywords (<see cref="HandbookEntry.Keywords"/>) count as the title: a keyword match puts a page into the title group (scopes
/// all and title; the other scopes ignore keywords), after the pages whose title itself matches. Pages
/// <see cref="HandbookEntry.ExcludedFromSearch"/> are left out of every group, also of a browse (empty text).
/// </para>
/// <para>
/// A custom search scope (API contract 3, <see cref="HandbookEntry.ScopeTexts"/>; <see cref="RankScope"/>) looks only at
/// the page's text for that scope: matching tutorials, then the group <see cref="HandbookTier.Scope"/> (order: search weight with the
/// boost, then shorter title, then page order, <see cref="CompareComponents"/>; the tutorials likewise).
/// </para>
/// </summary>
public static class HandbookTiers
{
    /// <summary>
    /// Groups <paramref name="candidates"/> (already passing the query filters) for <paramref name="text"/> in <paramref name="scope"/>:
    /// a page matches a group when the scope looks at that field and the field matches. <see cref="HandbookSearchScope.All"/> gives the
    /// groups Tutorials, Title, Components, Body; a single-field scope gives Tutorials (tutorial pages matching that field) and that
    /// field's group. Empty groups are left out. Empty <paramref name="text"/> browses (<see cref="Browse"/> in page order).
    /// </summary>
    public static List<HandbookTierGroup> Rank(IEnumerable<HandbookEntry> candidates, string text, HandbookSearchScope scope)
        => RankCore(candidates, text, scope, customScope: null);

    /// <summary>
    /// The tiered search over a custom search scope (API contract 3): only the text each page has for the scope
    /// <paramref name="customScope"/> (<see cref="HandbookEntry.ScopeTexts"/>) is looked at, giving the groups Tutorials (tutorial pages
    /// whose text matches) and <see cref="HandbookTier.Scope"/> (every other page whose text matches), each sorted by
    /// <see cref="CompareComponents"/>. Empty text browses like <see cref="Rank"/>; pages <see cref="HandbookEntry.ExcludedFromSearch"/>
    /// are left out of every group, the browse included. A null / empty <paramref name="customScope"/> is <see cref="Rank"/> with
    /// <see cref="HandbookSearchScope.All"/>.
    /// </summary>
    public static List<HandbookTierGroup> RankScope(IEnumerable<HandbookEntry> candidates, string text, string? customScope)
        => RankCore(candidates, text, HandbookSearchScope.All, customScope);

    private static List<HandbookTierGroup> RankCore(IEnumerable<HandbookEntry> candidates, string text, HandbookSearchScope scope, string? customScope)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            var all = new List<HandbookHit>();
            foreach (HandbookEntry entry in candidates)
            {
                if (entry is not null && !entry.ExcludedFromSearch)
                {
                    all.Add(new HandbookHit(entry, default));
                }
            }
            all.Sort(HandbookRanking.CompareByOrder);
            return Browse(all);
        }
        var ranking = new HandbookRanking(text);
        if (!string.IsNullOrEmpty(customScope))
        {
            return RankCustom(candidates, ranking, customScope);
        }
        bool title = HandbookSearchScopes.SearchesTitle(scope);
        bool components = HandbookSearchScopes.SearchesComponents(scope);
        bool body = HandbookSearchScopes.SearchesBody(scope);
        var tutorials = new List<HandbookHit>();
        var titles = new List<HandbookHit>();
        var parts = new List<HandbookHit>();
        var bodies = new List<HandbookHit>();
        foreach (HandbookEntry entry in candidates)
        {
            if (entry is null || entry.ExcludedFromSearch)
            {
                continue;
            }
            HandbookMatch match = ranking.Match(entry);
            if (!title)
            {
                // The keywords count as the title: a scope that does not look at the title ignores them (also for the order).
                match = match with { KeywordMatches = 0 };
            }
            bool inTitle = title && (match.TitleMatches > 0 || match.KeywordMatches > 0);
            bool inComponents = !inTitle && components && ranking.ComponentMatches(entry) > 0;
            bool inBody = !inTitle && !inComponents && body && match.TextMatches > 0;
            if (!inTitle && !inComponents && !inBody)
            {
                continue;
            }
            var hit = new HandbookHit(entry, match);
            if (entry.Kind == HandbookKind.Tutorial)
            {
                tutorials.Add(hit);
            }
            else if (inTitle)
            {
                titles.Add(hit);
            }
            else if (inComponents)
            {
                parts.Add(hit);
            }
            else
            {
                bodies.Add(hit);
            }
        }
        tutorials.Sort(HandbookRanking.Compare);
        titles.Sort(HandbookRanking.Compare);
        parts.Sort(CompareComponents);
        bodies.Sort(HandbookRanking.Compare);
        var groups = new List<HandbookTierGroup>(4);
        Add(groups, HandbookTier.Tutorials, tutorials);
        Add(groups, HandbookTier.Title, titles);
        Add(groups, HandbookTier.Components, parts);
        Add(groups, HandbookTier.Body, bodies);
        return groups;
    }

    /// <summary>
    /// The browse groups of <paramref name="ordered"/> (order kept): tutorial pages (<see cref="HandbookKind.Tutorial"/>) first, then every
    /// other page (<see cref="HandbookTier.Pages"/>). Empty groups are left out.
    /// </summary>
    public static List<HandbookTierGroup> Browse(IEnumerable<HandbookHit> ordered)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        var groups = new List<HandbookTierGroup>(2);
        foreach ((HandbookTier tier, List<HandbookHit> items) in SplitBrowse(ordered, h => h?.Entry.Kind == HandbookKind.Tutorial))
        {
            groups.Add(new HandbookTierGroup(tier, items));
        }
        return groups;
    }

    /// <summary>
    /// Splits <paramref name="ordered"/> (order kept, nulls skipped) into <see cref="HandbookTier.Tutorials"/> (items
    /// <paramref name="isTutorial"/> says are tutorials) and <see cref="HandbookTier.Pages"/> (the rest), leaving out an empty group.
    /// </summary>
    public static List<(HandbookTier Tier, List<T> Items)> SplitBrowse<T>(IEnumerable<T> ordered, Func<T, bool> isTutorial)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(isTutorial);
        var tutorials = new List<T>();
        var pages = new List<T>();
        foreach (T item in ordered)
        {
            if (item is null)
            {
                continue;
            }
            (isTutorial(item) ? tutorials : pages).Add(item);
        }
        var groups = new List<(HandbookTier Tier, List<T> Items)>(2);
        if (tutorials.Count > 0)
        {
            groups.Add((HandbookTier.Tutorials, tutorials));
        }
        if (pages.Count > 0)
        {
            groups.Add((HandbookTier.Pages, pages));
        }
        return groups;
    }

    /// <summary>
    /// Resolves the items of <paramref name="groups"/> (in group order) with <paramref name="resolve"/> (null = not listable, skipped and
    /// not counted), keeps at most <paramref name="max"/> resolved items across all groups (<c>&lt;= 0</c>: no limit) and leaves out
    /// groups that keep no item. <c>Total</c> counts every resolved item, before the limit.
    /// </summary>
    public static (List<(HandbookTier Tier, List<TOut> Items)> Groups, int Total) Take<TIn, TOut>(
        IEnumerable<(HandbookTier Tier, IEnumerable<TIn> Items)> groups, Func<TIn, TOut?> resolve, int max) where TOut : class
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(resolve);
        int limit = max <= 0 ? int.MaxValue : max;
        int kept = 0;
        int total = 0;
        var result = new List<(HandbookTier Tier, List<TOut> Items)>();
        foreach ((HandbookTier tier, IEnumerable<TIn> items) in groups)
        {
            if (items is null)
            {
                continue;
            }
            List<TOut>? list = null;
            foreach (TIn item in items)
            {
                if (resolve(item) is not { } resolved)
                {
                    continue;
                }
                total++;
                if (kept < limit)
                {
                    (list ??= new List<TOut>()).Add(resolved);
                    kept++;
                }
            }
            if (list is not null)
            {
                result.Add((tier, list));
            }
        }
        return (result, total);
    }

    /// <summary>
    /// Whether a list shows group header rows for the groups <paramref name="tiers"/> (in order): yes when there are two or more groups
    /// or the one group is a search group; a plain browse (the one group <see cref="HandbookTier.Pages"/>) has none, like vanilla's list.
    /// </summary>
    public static bool ShowHeaders(IReadOnlyList<HandbookTier> tiers)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        return tiers.Count > 1 || (tiers.Count == 1 && tiers[0] != HandbookTier.Pages);
    }

    /// <summary>
    /// The order inside the components group (and a custom scope's group): search weight with the ranking boost
    /// (<see cref="HandbookEntry.RankWeight"/>) desc, title length asc, component matches are not counted (every page here
    /// matched); then page order and key (<see cref="HandbookRanking.CompareByOrder"/>).
    /// </summary>
    public static int CompareComponents(HandbookHit a, HandbookHit b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int c = b.Entry.RankWeight.CompareTo(a.Entry.RankWeight);
        if (c != 0)
        {
            return c;
        }
        c = (a.Entry.Title?.Length ?? 0) - (b.Entry.Title?.Length ?? 0);
        return c != 0 ? c : HandbookRanking.CompareByOrder(a, b);
    }

    private static List<HandbookTierGroup> RankCustom(IEnumerable<HandbookEntry> candidates, HandbookRanking ranking, string customScope)
    {
        var tutorials = new List<HandbookHit>();
        var hits = new List<HandbookHit>();
        foreach (HandbookEntry entry in candidates)
        {
            if (entry is null || entry.ExcludedFromSearch || ranking.ScopeMatches(entry, customScope) == 0)
            {
                continue;
            }
            var hit = new HandbookHit(entry, default);
            (entry.Kind == HandbookKind.Tutorial ? tutorials : hits).Add(hit);
        }
        tutorials.Sort(CompareComponents);
        hits.Sort(CompareComponents);
        var groups = new List<HandbookTierGroup>(2);
        Add(groups, HandbookTier.Tutorials, tutorials);
        Add(groups, HandbookTier.Scope, hits);
        return groups;
    }

    private static void Add(List<HandbookTierGroup> groups, HandbookTier tier, List<HandbookHit> hits)
    {
        if (hits.Count > 0)
        {
            groups.Add(new HandbookTierGroup(tier, hits));
        }
    }
}
