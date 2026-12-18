using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace EvenBetterHandbook.Search;

/// <summary>Vanilla's per-page match counts for one search text (regex <c>Matches().Count</c>).</summary>
/// <param name="TitleMatches">Matches of the alternation in the title.</param>
/// <param name="StrictTitleMatches">Matches of the <c>\b</c>-wrapped alternation in the title.</param>
/// <param name="TextMatches">Matches of the alternation in the body.</param>
/// <param name="KeywordMatches">Matches of the alternation in the search keywords (<see cref="HandbookEntry.Keywords"/>, EvenBetterHandbook
/// extension; 0 for a page without keywords, so vanilla's rule and order are unchanged then).</param>
public readonly record struct HandbookMatch(int TitleMatches, int StrictTitleMatches, int TextMatches, int KeywordMatches = 0)
{
    /// <summary>Vanilla's inclusion rule (a title or a body match), plus a keyword match.</summary>
    public bool IsMatch => TitleMatches > 0 || TextMatches > 0 || KeywordMatches > 0;
}

/// <summary>One page of a search or browse result.</summary>
/// <param name="Entry">The page.</param>
/// <param name="Match">Its match counts (all zero for a browse).</param>
public sealed record HandbookHit(HandbookEntry Entry, HandbookMatch Match)
{
    /// <summary>The page key (<see cref="HandbookEntry.Key"/>).</summary>
    public string Key => Entry.Key;
}

/// <summary>
/// Vanilla-equivalent matching and ordering (VS 1.22.7 <c>GuiDialogHandbook.FilterItems</c>), pure and stateless apart from the
/// compiled regexes of one search text. Used by both the Lucene path (to re-rank its candidates) and the linear path.
/// </summary>
public sealed class HandbookRanking
{
    private readonly Regex regex;
    private readonly Regex strictRegex;

    /// <summary>Builds vanilla's two regexes for <paramref name="text"/>.</summary>
    public HandbookRanking(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
        regex = HandbookSearchText.CreateRegex(text, strict: false);
        strictRegex = HandbookSearchText.CreateRegex(text, strict: true);
        matchesEverywhere = regex.ToString() == EmptyPattern;
        strictMatchesEverywhere = strictRegex.ToString() == EmptyPattern;
    }

    // Whitespace-only text (and e.g. "(") gives vanilla's pattern "()": an empty match at every position, i.e. Length + 1 matches.
    // Counted analytically - running it over every body took over a second at 20k pages.
    private const string EmptyPattern = "()";
    private readonly bool matchesEverywhere;
    private readonly bool strictMatchesEverywhere;

    private static int Count(Regex pattern, bool everywhere, string text) => everywhere ? text.Length + 1 : pattern.Matches(text).Count;

    /// <summary>The search text this ranking was built for.</summary>
    public string Text { get; }

    /// <summary>Vanilla sorts only when the text is non-empty (whitespace-only text IS sorted, with the match-everything regex).</summary>
    public bool Sorts => Text.Length > 0;

    /// <summary>
    /// Vanilla's counts for <paramref name="entry"/>, plus its keyword matches (<see cref="KeywordMatches"/>; 0 without keywords).
    /// </summary>
    public HandbookMatch Match(HandbookEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string title = entry.Title ?? "";
        return new HandbookMatch(
            Count(regex, matchesEverywhere, title),
            Count(strictRegex, strictMatchesEverywhere, title),
            Count(regex, matchesEverywhere, entry.Body ?? ""),
            KeywordMatches(entry));
    }

    /// <summary>
    /// Matches of the search alternation in <paramref name="entry"/>'s <see cref="HandbookEntry.Keywords"/> (EvenBetterHandbook extension,
    /// same counting as the title); always 0 for a page without keywords, also for a text that matches everywhere.
    /// </summary>
    public int KeywordMatches(HandbookEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string keywords = entry.Keywords ?? "";
        return keywords.Length == 0 ? 0 : Count(regex, matchesEverywhere, keywords);
    }

    /// <summary>
    /// Matches of the search alternation in <paramref name="entry"/>'s <see cref="HandbookEntry.Components"/> (EvenBetterHandbook
    /// extension for the tiered search; vanilla has no such field). Same counting as the title and body.
    /// </summary>
    public int ComponentMatches(HandbookEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Count(regex, matchesEverywhere, entry.Components ?? "");
    }

    /// <summary>
    /// Matches of the search alternation in <paramref name="entry"/>'s text for the custom search scope <paramref name="scopeCode"/>
    /// (<see cref="HandbookEntry.ScopeTexts"/>, EvenBetterHandbook extension, API contract 3); always 0 for a page without a text for that
    /// scope, also for a text that matches everywhere.
    /// </summary>
    public int ScopeMatches(HandbookEntry entry, string? scopeCode)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string text = (entry.ScopeTexts ?? HandbookScopeTexts.Empty).Get(scopeCode);
        return text.Length == 0 ? 0 : Count(regex, matchesEverywhere, text);
    }

    /// <summary>
    /// Vanilla's comparator: StrictTitleMatches desc, TitleMatches desc, (EvenBetterHandbook: KeywordMatches desc, 0 for every page
    /// without keywords, so it changes nothing then), SearchWeight desc (EvenBetterHandbook: plus the page's ranking boost,
    /// <see cref="HandbookEntry.RankWeight"/>; 0 without boosts), title length asc, TextMatches desc; then
    /// <see cref="HandbookEntry.Order"/> asc and key (ordinal) so the order is total and stable (vanilla's List.Sort is not).
    /// </summary>
    public static int Compare(HandbookHit a, HandbookHit b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int c = b.Match.StrictTitleMatches - a.Match.StrictTitleMatches;
        if (c != 0) return c;
        c = b.Match.TitleMatches - a.Match.TitleMatches;
        if (c != 0) return c;
        c = b.Match.KeywordMatches - a.Match.KeywordMatches;
        if (c != 0) return c;
        c = b.Entry.RankWeight.CompareTo(a.Entry.RankWeight);
        if (c != 0) return c;
        c = (a.Entry.Title?.Length ?? 0) - (b.Entry.Title?.Length ?? 0);
        if (c != 0) return c;
        c = b.Match.TextMatches - a.Match.TextMatches;
        if (c != 0) return c;
        return CompareByOrder(a, b);
    }

    /// <summary>Browse order: <see cref="HandbookEntry.Order"/> asc, then key (ordinal).</summary>
    public static int CompareByOrder(HandbookHit a, HandbookHit b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int c = a.Entry.Order.CompareTo(b.Entry.Order);
        return c != 0 ? c : string.CompareOrdinal(a.Entry.Key, b.Entry.Key);
    }

    /// <summary>
    /// Matches every candidate, keeps vanilla's inclusion rule (plus keyword matches), sorts with <see cref="Compare"/> (or by order when
    /// the text is empty). Candidates must already pass the query filters. Pages <see cref="HandbookEntry.ExcludedFromSearch"/> are left
    /// out, with or without text (like a browse: API contract 3 hides them from browsing too).
    /// </summary>
    public List<HandbookHit> Rank(IEnumerable<HandbookEntry> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var hits = new List<HandbookHit>();
        foreach (HandbookEntry entry in candidates)
        {
            if (entry.ExcludedFromSearch)
            {
                continue;
            }
            HandbookMatch match = Match(entry);
            if (match.IsMatch)
            {
                hits.Add(new HandbookHit(entry, match));
            }
        }
        hits.Sort(Sorts ? Compare : CompareByOrder);
        return hits;
    }
}

/// <summary>How a result was produced.</summary>
public enum HandbookSearchPath
{
    /// <summary>Empty text: every filtered page in order.</summary>
    Browse,

    /// <summary>Lucene candidates, re-ranked with <see cref="HandbookRanking"/>.</summary>
    Lucene,

    /// <summary>A linear vanilla-equivalent scan of every page (<see cref="HandbookLinearSearch"/>).</summary>
    Linear,
}

/// <summary>A search or browse result.</summary>
/// <param name="Hits">The pages, best first, at most the requested maximum.</param>
/// <param name="TotalHits">How many pages matched before the maximum was applied.</param>
/// <param name="Path">How the result was produced.</param>
public sealed record HandbookResults(IReadOnlyList<HandbookHit> Hits, int TotalHits, HandbookSearchPath Path)
{
    /// <summary>No hits.</summary>
    public static HandbookResults Empty { get; } = new(Array.Empty<HandbookHit>(), 0, HandbookSearchPath.Browse);

    internal static HandbookResults From(List<HandbookHit> sorted, int max, HandbookSearchPath path)
    {
        int total = sorted.Count;
        if (max < 0)
        {
            max = 0;
        }
        if (sorted.Count > max)
        {
            sorted.RemoveRange(max, sorted.Count - max);
        }
        return new HandbookResults(sorted, total, path);
    }
}

/// <summary>
/// The vanilla search algorithm as a plain linear scan (no Lucene): filter, regex-count every page, keep matches, sort. The reference
/// the Lucene path must agree with, and the fallback when a search text cannot be expressed as Lucene candidates.
/// </summary>
public static class HandbookLinearSearch
{
    /// <summary>
    /// Searches <paramref name="entries"/> (any order) exactly like vanilla; empty text lists every filtered page in order
    /// (<see cref="Browse"/>). Pages <see cref="HandbookEntry.ExcludedFromSearch"/> are left out either way.
    /// </summary>
    public static HandbookResults Search(IEnumerable<HandbookEntry> entries, HandbookQuery query, int max = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(query);
        string text = query.Text ?? "";
        if (text.Length == 0)
        {
            return Browse(entries, query, max);
        }
        var ranking = new HandbookRanking(text);
        var filtered = new List<HandbookEntry>();
        foreach (HandbookEntry entry in entries)
        {
            if (query.Matches(entry))
            {
                filtered.Add(entry);
            }
        }
        return HandbookResults.From(ranking.Rank(filtered), max, HandbookSearchPath.Linear);
    }

    /// <summary>
    /// Every page passing the query filters (the text is ignored), in <see cref="HandbookEntry.Order"/>; pages
    /// <see cref="HandbookEntry.ExcludedFromSearch"/> are left out (API contract 3: hidden from browsing too).
    /// </summary>
    public static HandbookResults Browse(IEnumerable<HandbookEntry> entries, HandbookQuery query, int max = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(query);
        var hits = new List<HandbookHit>();
        foreach (HandbookEntry entry in entries)
        {
            if (!entry.ExcludedFromSearch && query.Matches(entry))
            {
                hits.Add(new HandbookHit(entry, default));
            }
        }
        hits.Sort(HandbookRanking.CompareByOrder);
        return HandbookResults.From(hits, max, HandbookSearchPath.Browse);
    }
}
