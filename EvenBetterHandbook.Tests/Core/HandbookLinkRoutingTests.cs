using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookLinkRouting.Route"/>: EvenBetterHandbook keeps tab links, search links and links to pages it knows; another mod's
/// earlier handler gets the links EvenBetterHandbook cannot follow (unparsed links, unknown page codes); without one everything is ours.
/// </summary>
public sealed class HandbookLinkRoutingTests
{
    [Theory]
    // No foreign handler: always ours.
    [InlineData(HandbookLinkKind.None, false, false, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.None, true, false, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Page, false, false, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Page, true, false, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Tab, false, false, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Tab, true, false, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Search, false, false, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Search, true, false, HandbookLinkRoute.Ours)]
    // A foreign handler: it gets unparsed links and unknown page codes.
    [InlineData(HandbookLinkKind.None, false, true, HandbookLinkRoute.Foreign)]
    [InlineData(HandbookLinkKind.None, true, true, HandbookLinkRoute.Foreign)]
    [InlineData(HandbookLinkKind.Page, false, true, HandbookLinkRoute.Foreign)]
    [InlineData(HandbookLinkKind.Page, true, true, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Tab, false, true, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Tab, true, true, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Search, false, true, HandbookLinkRoute.Ours)]
    [InlineData(HandbookLinkKind.Search, true, true, HandbookLinkRoute.Ours)]
    public void Matrix(HandbookLinkKind kind, bool pageKnown, bool hasForeign, HandbookLinkRoute expected)
        => Assert.Equal(expected, HandbookLinkRouting.Route(new HandbookLink(kind, kind == HandbookLinkKind.None ? "" : "x"), pageKnown, hasForeign));

    [Theory]
    [InlineData("handbook://item-game-ingot-iron", true, HandbookLinkRoute.Ours)]
    [InlineData("handbook://mymod-own-scheme", false, HandbookLinkRoute.Foreign)]
    [InlineData("handbook://tab-guide", false, HandbookLinkRoute.Ours)]
    [InlineData("handbooksearch://iron", false, HandbookLinkRoute.Ours)]
    [InlineData("handbooksearch://?q=iron&tab=stack", false, HandbookLinkRoute.Ours)]
    [InlineData("handbook://", false, HandbookLinkRoute.Foreign)]
    public void ParsedLinksWithAForeignHandler(string href, bool pageKnown, HandbookLinkRoute expected)
        => Assert.Equal(expected, HandbookLinkRouting.Route(HandbookLink.Parse(href), pageKnown, hasForeign: true));

    [Fact]
    public void OursIsTheDefault() => Assert.Equal(HandbookLinkRoute.Ours, default(HandbookLinkRoute));
}
