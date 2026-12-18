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
}
