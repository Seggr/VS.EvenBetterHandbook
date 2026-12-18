using System;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookCapabilities"/>: the stable capability names of the public API (docs/API.md "Versioning and capabilities"),
/// <see cref="HandbookCapabilities.Has"/> and the implemented / defined lists.
/// </summary>
public sealed class HandbookCapabilitiesTests
{
    /// <summary>Every name of docs/API.md, in its table order (names never change meaning).</summary>
    private static readonly string[] Documented =
    {
        "resetRowTextures", "modCategories", "guidesCategoryFilter", "capabilities", "searchKeywords", "searchExclusion", "arlSearchExclusion",
        "openSearch", "searchLinkState", "events", "refreshPages", "pageStack", "pageDomainOverride", "recipeComponentProviders",
        "customCategories", "customSearchScopes", "rankingBoosts",
    };

    [Fact]
    public void NamesAreStable()
    {
        Assert.Equal("resetRowTextures", HandbookCapabilities.ResetRowTextures);
        Assert.Equal("modCategories", HandbookCapabilities.ModCategories);
        Assert.Equal("guidesCategoryFilter", HandbookCapabilities.GuidesCategoryFilter);
        Assert.Equal("capabilities", HandbookCapabilities.Capabilities);
        Assert.Equal("searchKeywords", HandbookCapabilities.SearchKeywords);
        Assert.Equal("searchExclusion", HandbookCapabilities.SearchExclusion);
        Assert.Equal("arlSearchExclusion", HandbookCapabilities.ArlSearchExclusion);
        Assert.Equal("openSearch", HandbookCapabilities.OpenSearch);
        Assert.Equal("searchLinkState", HandbookCapabilities.SearchLinkState);
        Assert.Equal("events", HandbookCapabilities.Events);
        Assert.Equal("refreshPages", HandbookCapabilities.RefreshPages);
        Assert.Equal("pageStack", HandbookCapabilities.PageStack);
        Assert.Equal("pageDomainOverride", HandbookCapabilities.PageDomainOverride);
        Assert.Equal("recipeComponentProviders", HandbookCapabilities.RecipeComponentProviders);
        Assert.Equal("customCategories", HandbookCapabilities.CustomCategories);
        Assert.Equal("customSearchScopes", HandbookCapabilities.CustomSearchScopes);
        Assert.Equal("rankingBoosts", HandbookCapabilities.RankingBoosts);
    }

    [Fact]
    public void ImplementedIsEveryDocumentedNameInAStableOrder()
    {
        Assert.Equal(Documented, HandbookCapabilities.Implemented());
        Assert.Equal(HandbookCapabilities.Implemented(), HandbookCapabilities.Implemented());
    }

    [Fact]
    public void DefinedEqualsImplementedNowThatEveryNameShipped()
        => Assert.Equal(HandbookCapabilities.Defined(), HandbookCapabilities.Implemented());

    [Fact]
    public void ImplementedHasNoDuplicatesOrBlanks()
    {
        string[] names = HandbookCapabilities.Implemented();
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, n => Assert.False(string.IsNullOrWhiteSpace(n)));
    }

    [Fact]
    public void EveryPublicConstantIsImplemented()
    {
        string[] constants = typeof(HandbookCapabilities).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToArray();
        Assert.Equal(constants.OrderBy(n => n, StringComparer.Ordinal), HandbookCapabilities.Implemented().OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void ListsAreACopyPerCall()
    {
        string[] one = HandbookCapabilities.Implemented();
        one[0] = "tampered";
        Assert.Equal("resetRowTextures", HandbookCapabilities.Implemented()[0]);
        Assert.NotSame(HandbookCapabilities.Defined(), HandbookCapabilities.Defined());
        Assert.True(HandbookCapabilities.Has("resetRowTextures"));
    }

    [Fact]
    public void HasEveryDocumentedName()
        => Assert.All(Documented, n => Assert.True(HandbookCapabilities.Has(n), n));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ResetRowTextures")] // case-sensitive
    [InlineData("SEARCHKEYWORDS")]
    [InlineData("searchKeywords ")]
    [InlineData("unknownCapability")]
    public void HasIsOrdinalAndFalseForUnknown(string? name) => Assert.False(HandbookCapabilities.Has(name));
}
