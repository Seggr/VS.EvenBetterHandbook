using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookLink.Parse"/> against vanilla VS 1.22.7 <c>onHandBookLinkClicked</c> (backslashes removed, <c>tab-</c> prefix) and
/// <c>onHandBookSearchLinkClicked</c> (text verbatim).
/// </summary>
public sealed class HandbookLinkTests
{
    [Theory]
    [InlineData("handbook://item-game-ingot-iron", "item-game-ingot-iron")]
    [InlineData("handbook://block-game-log-oak-ud", "block-game-log-oak-ud")]
    [InlineData("handbook://craftinginfo-knapping", "craftinginfo-knapping")]
    [InlineData("handbook://TAB-guide", "TAB-guide")] // the tab prefix is case-sensitive, like vanilla
    [InlineData("handbook://a b", "a b")]
    public void PageLinks(string href, string code)
        => Assert.Equal(new HandbookLink(HandbookLinkKind.Page, code), HandbookLink.Parse(href));

    [Theory]
    [InlineData("handbook://tab-guide", "guide")]
    [InlineData("handbook://tab-stack", "stack")]
    [InlineData("handbook://tab\\-mod-extra", "mod-extra")]
    public void TabLinks(string href, string category)
        => Assert.Equal(new HandbookLink(HandbookLinkKind.Tab, category), HandbookLink.Parse(href));

    [Theory]
    [InlineData("handbooksearch://iron ingot", "iron ingot")]
    [InlineData("handbooksearch://a\\b", "a\\b")] // verbatim: backslashes stay
    [InlineData("handbooksearch://tab-guide", "tab-guide")]
    [InlineData("handbooksearch://", "")]
    [InlineData("handbooksearch://  spaced  ", "  spaced  ")]
    public void SearchLinksKeepTheTextVerbatim(string href, string text)
        => Assert.Equal(new HandbookLink(HandbookLinkKind.Search, text), HandbookLink.Parse(href));

    [Theory]
    [InlineData("handbook://item\\-game\\-x", "item-game-x")]
    [InlineData("handbook://\\item-game-x\\", "item-game-x")]
    [InlineData("handbook://a\\\\b", "ab")]
    public void BackslashesAreRemovedFromPageCodes(string href, string code)
        => Assert.Equal(new HandbookLink(HandbookLinkKind.Page, code), HandbookLink.Parse(href));

    [Theory]
    [InlineData("HANDBOOK://item-game-x", HandbookLinkKind.Page, "item-game-x")]
    [InlineData("HandBook://tab-guide", HandbookLinkKind.Tab, "guide")]
    [InlineData("HANDBOOKSEARCH://Iron", HandbookLinkKind.Search, "Iron")]
    [InlineData("HandbookSearch://x", HandbookLinkKind.Search, "x")]
    public void ProtocolIsCaseInsensitive(string href, HandbookLinkKind kind, string value)
        => Assert.Equal(new HandbookLink(kind, value), HandbookLink.Parse(href));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("handbook://")]
    [InlineData("handbook://\\")]
    [InlineData("handbook://\\\\\\")]
    [InlineData("handbook:")]
    [InlineData("handbook:/item-game-x")]
    [InlineData("handbook:item-game-x")]
    [InlineData("xhandbook://item-game-x")]
    [InlineData(" handbook://item-game-x")]
    [InlineData("https://example.com/handbook://x")]
    [InlineData("command:///help")]
    [InlineData("item-game-x")]
    [InlineData("handbooksearch:/x")]
    public void AnythingElseIsNone(string? href)
        => Assert.Equal(new HandbookLink(HandbookLinkKind.None, ""), HandbookLink.Parse(href));

    [Fact]
    public void Protocols()
    {
        Assert.Equal("handbook", HandbookLink.PageProtocol);
        Assert.Equal("handbooksearch", HandbookLink.SearchProtocol);
    }
    // ---- search links with state (API contract 3) ----------------------------------------------------------------------------------

    private static HandbookLink State(string query, string? tab = null, string? category = null, string? scope = null)
        => new(HandbookLinkKind.Search, query) { Tab = tab, Category = category, Scope = scope, HasSearchState = true };

    [Fact]
    public void SearchStateFormWithEveryKey()
        => Assert.Equal(State("copper ingot", "stack", "mod:mymod", "title"),
            HandbookLink.Parse("handbooksearch://?q=copper%20ingot&tab=stack&category=mod:mymod&scope=title"));

    [Fact]
    public void SearchStateSemicolonSeparatesLikeAmpersand()
    {
        Assert.Equal(State("copper", "stack"), HandbookLink.Parse("handbooksearch://?q=copper;tab=stack"));
        Assert.Equal(State("copper", "stack", "tools"), HandbookLink.Parse("handbooksearch://?q=copper;tab=stack&category=tools"));
    }

    [Fact]
    public void SearchStateCatIsAnAliasOfCategory()
        => Assert.Equal(State("", category: "tools"), HandbookLink.Parse("handbooksearch://?cat=tools"));

    [Theory]
    [InlineData("handbooksearch://?q=copper+ingot", "copper ingot")]
    [InlineData("handbooksearch://?q=copper%20ingot", "copper ingot")]
    [InlineData("handbooksearch://?q=a%2Bb", "a+b")] // an escaped plus stays a plus
    [InlineData("handbooksearch://?q=%C3%A9p%C3%A9e", "épée")]
    [InlineData("handbooksearch://?q=a%26b", "a&b")] // an escaped separator is part of the value
    public void SearchStateValuesArePercentDecoded(string href, string query)
        => Assert.Equal(State(query), HandbookLink.Parse(href));

    [Theory]
    [InlineData("handbooksearch://?q=100%", "100%")]
    [InlineData("handbooksearch://?q=%zz", "%zz")]
    [InlineData("handbooksearch://?q=%", "%")]
    [InlineData("handbooksearch://?q=a+%2", "a %2")]
    public void SearchStateBadEscapesNeverThrow(string href, string query)
    {
        HandbookLink link = HandbookLink.Parse(href);
        Assert.Equal(HandbookLinkKind.Search, link.Kind);
        Assert.True(link.HasSearchState);
        Assert.Equal(query, link.Value);
    }

    [Fact]
    public void SearchStateEmptyValueResets()
    {
        Assert.Equal(State("iron", tab: "", category: "", scope: ""), HandbookLink.Parse("handbooksearch://?q=iron&tab=&category=&scope="));
        // A key without '=' has the value "" too.
        Assert.Equal(State("iron", tab: ""), HandbookLink.Parse("handbooksearch://?q=iron&tab"));
    }

    [Fact]
    public void SearchStateMissingQueryIsAnEmptySearch()
    {
        HandbookLink link = HandbookLink.Parse("handbooksearch://?tab=guide");
        Assert.Equal(State("", tab: "guide"), link);
        Assert.Null(link.Category);
        Assert.Null(link.Scope);
    }

    [Fact]
    public void SearchStateKeysAreCaseInsensitiveAndTheLastValueWins()
    {
        Assert.Equal(State("Iron", "guide", "Tools", "BODY"), HandbookLink.Parse("handbooksearch://?Q=Iron&TAB=guide&Category=Tools&SCOPE=BODY"));
        Assert.Equal(State("second"), HandbookLink.Parse("handbooksearch://?q=first&q=second"));
    }

    [Fact]
    public void SearchStateUnknownKeysAreIgnored()
    {
        Assert.Equal(State("a"), HandbookLink.Parse("handbooksearch://?q=a&x=y&&;"));
        // An undecoded "&amp;" leaves the unknown key "amp": the state still parses.
        Assert.Equal(State("copper", "stack"), HandbookLink.Parse("handbooksearch://?q=copper&amp;tab=stack"));
    }

    [Theory]
    [InlineData("handbooksearch://?", "?")]
    [InlineData("handbooksearch://?foo=bar", "?foo=bar")]
    [InlineData("handbooksearch://?query=iron", "?query=iron")]
    [InlineData("handbooksearch://?&;", "?&;")]
    [InlineData("handbooksearch:// ?q=iron", " ?q=iron")] // must start with '?'
    [InlineData("handbooksearch://q=iron", "q=iron")]
    public void SearchTextWithoutAKnownKeyStaysVerbatim(string href, string text)
    {
        HandbookLink link = HandbookLink.Parse(href);
        Assert.Equal(new HandbookLink(HandbookLinkKind.Search, text), link);
        Assert.False(link.HasSearchState);
        Assert.Null(link.Tab);
        Assert.Null(link.Category);
        Assert.Null(link.Scope);
    }

    [Theory]
    [InlineData("handbooksearch://?cat", "?cat")]
    [InlineData("handbooksearch://?tab", "?tab")]
    [InlineData("handbooksearch://?q", "?q")]
    [InlineData("handbooksearch://?scope", "?scope")]
    [InlineData("handbooksearch://?category", "?category")]
    [InlineData("handbooksearch://?cat&tab", "?cat&tab")]
    public void SearchTextOfBareKnownKeysWithoutEqualsStaysVerbatim(string href, string text)
    {
        HandbookLink link = HandbookLink.Parse(href);
        Assert.Equal(new HandbookLink(HandbookLinkKind.Search, text), link);
        Assert.False(link.HasSearchState);
        Assert.Null(link.Tab);
        Assert.Null(link.Category);
        Assert.Null(link.Scope);
    }

    [Fact]
    public void SearchStateNeedsOnlyOneKnownKeyWithEquals()
    {
        // One known key written with '=' makes it a state link; the bare key next to it then has the value "".
        HandbookLink withQuery = HandbookLink.Parse("handbooksearch://?q=iron&tab");
        Assert.True(withQuery.HasSearchState);
        Assert.Equal(State("iron", tab: ""), withQuery);

        HandbookLink emptyTab = HandbookLink.Parse("handbooksearch://?tab=&cat");
        Assert.True(emptyTab.HasSearchState);
        Assert.Equal(State("", tab: "", category: ""), emptyTab);
        Assert.Null(emptyTab.Scope);
    }

    [Fact]
    public void SearchStateProtocolIsCaseInsensitive()
        => Assert.Equal(State("x", "guide"), HandbookLink.Parse("HANDBOOKSEARCH://?q=x&tab=guide"));

    [Fact]
    public void PageAndTabLinksHaveNoSearchState()
    {
        HandbookLink page = HandbookLink.Parse("handbook://?q=iron");
        Assert.Equal(HandbookLinkKind.Page, page.Kind);
        Assert.False(page.HasSearchState);
        Assert.Null(page.Tab);
    }

    [Fact]
    public void QueryKeys()
    {
        Assert.Equal("q", HandbookLink.QueryKey);
        Assert.Equal("tab", HandbookLink.TabKey);
        Assert.Equal("category", HandbookLink.CategoryKey);
        Assert.Equal("scope", HandbookLink.ScopeKey);
    }
}
