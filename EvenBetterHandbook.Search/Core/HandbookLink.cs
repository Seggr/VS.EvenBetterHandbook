using System;

namespace EvenBetterHandbook.Core;

/// <summary>What a handbook link asks for.</summary>
public enum HandbookLinkKind
{
    /// <summary>Not a handbook link (or empty).</summary>
    None = 0,

    /// <summary><c>handbook://{pageCode}</c>: open a page.</summary>
    Page,

    /// <summary><c>handbook://tab-{categoryCode}</c>: select a category tab.</summary>
    Tab,

    /// <summary><c>handbooksearch://{text}</c>: search.</summary>
    Search,
}

/// <summary>A parsed handbook link.</summary>
/// <param name="Kind">What it asks for.</param>
/// <param name="Value">The page code, category code or search text ("" for <see cref="HandbookLinkKind.None"/>).</param>
public readonly record struct HandbookLink(HandbookLinkKind Kind, string Value)
{
    /// <summary>
    /// A search link with state (<see cref="HasSearchState"/>): the tab code to show (null: keep the window's; "": Everything), else null.
    /// </summary>
    public string? Tab { get; init; }

    /// <summary>A search link with state: the category filter code (null: keep; "": no filter), else null.</summary>
    public string? Category { get; init; }

    /// <summary>A search link with state: the search scope code (null: keep; "": the default scope), else null.</summary>
    public string? Scope { get; init; }

    /// <summary>
    /// Whether this search link used the state syntax <c>handbooksearch://?q=text&amp;tab=code&amp;category=code&amp;scope=code</c>
    /// (<see cref="Value"/> is then the <c>q</c> text, "" without one).
    /// </summary>
    public bool HasSearchState { get; init; }

    /// <summary>The query-string keys of a search link with state.</summary>
    public const string QueryKey = "q", TabKey = "tab", CategoryKey = "category", ScopeKey = "scope";
    /// <summary>The page link protocol (vanilla <c>handbook</c>).</summary>
    public const string PageProtocol = "handbook";

    /// <summary>The search link protocol (vanilla <c>handbooksearch</c>).</summary>
    public const string SearchProtocol = "handbooksearch";

    private const string PagePrefix = PageProtocol + "://";
    private const string SearchPrefix = SearchProtocol + "://";
    private const string TabPrefix = "tab-";

    /// <summary>
    /// Parses an href the way vanilla's link handlers do (VS 1.22.7 <c>ModSystemSurvivalHandbook.onHandBookLinkClicked</c> /
    /// <c>onHandBookSearchLinkClicked</c>): <c>handbook://</c> + code with every backslash removed, <c>tab-</c> + code selects a tab;
    /// <c>handbooksearch://</c> + text searches (text kept verbatim, unless it uses the state syntax <c>?q=..&amp;tab=..</c>, see
    /// <see cref="HasSearchState"/>). The protocol is matched case-insensitively (the game routes by
    /// protocol name before the handler sees the href). Anything else is <see cref="HandbookLinkKind.None"/>. Never throws.
    /// </summary>
    public static HandbookLink Parse(string? href)
    {
        if (string.IsNullOrEmpty(href))
        {
            return new HandbookLink(HandbookLinkKind.None, "");
        }
        if (href.StartsWith(SearchPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string text = href.Substring(SearchPrefix.Length);
            return TryParseSearchState(text, out HandbookLink withState) ? withState : new HandbookLink(HandbookLinkKind.Search, text);
        }
        if (href.StartsWith(PagePrefix, StringComparison.OrdinalIgnoreCase))
        {
            string code = href.Substring(PagePrefix.Length).Replace("\\", "", StringComparison.Ordinal);
            if (code.StartsWith(TabPrefix, StringComparison.Ordinal))
            {
                return new HandbookLink(HandbookLinkKind.Tab, code.Substring(TabPrefix.Length));
            }
            return code.Length == 0 ? new HandbookLink(HandbookLinkKind.None, "") : new HandbookLink(HandbookLinkKind.Page, code);
        }
        return new HandbookLink(HandbookLinkKind.None, "");
    }

    /// <summary>
    /// The state syntax of a search link (EvenBetterHandbook extension, API contract 3): <c>?</c> then <c>key=value</c> pairs separated by
    /// <c>&amp;</c> or <c>;</c> (write <c>&amp;amp;</c> or use <c>;</c> inside VTML), keys <see cref="QueryKey"/>, <see cref="TabKey"/>,
    /// <see cref="CategoryKey"/> (alias <c>cat</c>), <see cref="ScopeKey"/> (case-insensitive), values percent-decoded (<c>+</c> is a
    /// space); unknown keys are ignored, a key given twice keeps the last value, a key without <c>=</c> has the value "". Only text that
    /// starts with <c>?</c> and has at least one known key written with <c>=</c> uses it (so <c>?cat</c> alone is a search text); anything else is a plain search text (vanilla's syntax, verbatim).
    /// </summary>
    private static bool TryParseSearchState(string text, out HandbookLink link)
    {
        link = default;
        if (text.Length < 2 || text[0] != '?')
        {
            return false;
        }
        string? query = null, tab = null, category = null, scope = null;
        bool known = false;
        foreach (string pair in text.Substring(1).Split(new[] { '&', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = (eq < 0 ? pair : pair.Substring(0, eq)).Trim().ToLowerInvariant();
            string value = eq < 0 ? "" : Decode(pair.Substring(eq + 1));
            bool isKnown = true;
            switch (key)
            {
                case QueryKey:
                    query = value;
                    break;
                case TabKey:
                    tab = value;
                    break;
                case CategoryKey:
                case "cat":
                    category = value;
                    break;
                case ScopeKey:
                    scope = value;
                    break;
                default:
                    isKnown = false;
                    break;
            }
            // Only a known key WITH '=' makes this a state link: a bare "?cat" or "?tab" stays a plain search text.
            known |= isKnown && eq >= 0;
        }
        if (!known)
        {
            return false;
        }
        link = new HandbookLink(HandbookLinkKind.Search, query ?? "") { Tab = tab, Category = category, Scope = scope, HasSearchState = true };
        return true;
    }

    private static string Decode(string value)
    {
        string spaced = value.Replace('+', ' ');
        try
        {
            return Uri.UnescapeDataString(spaced);
        }
        catch (Exception)
        {
            return spaced;
        }
    }
}

/// <summary>Who follows a handbook link (see <see cref="HandbookLinkRouting.Route"/>).</summary>
public enum HandbookLinkRoute
{
    /// <summary>EvenBetterHandbook (its presenter or plain window).</summary>
    Ours = 0,

    /// <summary>The handler another mod had registered for the protocol before EvenBetterHandbook took it over.</summary>
    Foreign,
}

/// <summary>
/// Precedence between EvenBetterHandbook and another mod's handler for the <c>handbook://</c> / <c>handbooksearch://</c> protocols
/// (pure). EvenBetterHandbook keeps every link it can follow: tab and search links always (the vanilla dialog methods a foreign handler
/// would end up in, <c>selectTab</c> / <c>Search</c>, cannot work on EvenBetterHandbook's stand-in dialog), page links whose page it
/// knows. The foreign handler gets what EvenBetterHandbook cannot follow: links it does not parse, and page links for a page code it
/// does not know (a mod's own link scheme).
/// </summary>
public static class HandbookLinkRouting
{
    /// <summary>
    /// Who follows <paramref name="link"/>: <paramref name="pageKnown"/> says whether EvenBetterHandbook has a page for a page link's
    /// code, <paramref name="hasForeign"/> whether another mod's handler exists. Without one, everything is ours.
    /// </summary>
    public static HandbookLinkRoute Route(HandbookLink link, bool pageKnown, bool hasForeign)
    {
        if (!hasForeign)
        {
            return HandbookLinkRoute.Ours;
        }
        return link.Kind switch
        {
            HandbookLinkKind.Tab or HandbookLinkKind.Search => HandbookLinkRoute.Ours,
            HandbookLinkKind.Page => pageKnown ? HandbookLinkRoute.Ours : HandbookLinkRoute.Foreign,
            _ => HandbookLinkRoute.Foreign,
        };
    }
}
