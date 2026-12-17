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
    /// <c>handbooksearch://</c> + text searches (text kept verbatim). The protocol is matched case-insensitively (the game routes by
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
            return new HandbookLink(HandbookLinkKind.Search, href.Substring(SearchPrefix.Length));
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
}
