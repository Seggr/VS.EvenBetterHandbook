using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookEntryExtras"/> (ApplyTo / SameAs: the registration values of an entry), <see cref="HandbookRankingBoosts.Sum"/>
/// (summed, non-finite ignored, clamped) and <see cref="HandbookDomainOverrides.Normalize"/>.
/// </summary>
public sealed class HandbookEntryExtrasTests
{
    private static readonly HandbookScopeTexts Scopes = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:lore", "dragons") });

    private static HandbookEntry Entry() => new()
    {
        Key = "k",
        Title = "Iron",
        Body = "body",
        Keywords = "fe",
        ExcludedFromSearch = false,
        Domain = "game",
        CustomCategories = "custom:m:metals",
        ScopeTexts = Scopes,
        Boost = 1.5f,
    };

    private static HandbookEntryExtras Same() => new("fe", false, "game", "custom:m:metals",
        HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:lore", "dragons") }), 1.5f);

    // ---- SameAs / ApplyTo ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void ApplyToReturnsTheSameInstanceWhenNothingChanged()
    {
        HandbookEntry entry = Entry();
        Assert.True(Same().SameAs(entry));
        Assert.Same(entry, Same().ApplyTo(entry));
    }

    public static IEnumerable<object[]> FieldChanges()
    {
        HandbookEntryExtras s = Same();
        yield return new object[] { "keywords", s with { Keywords = "iron" } };
        yield return new object[] { "excluded", s with { Excluded = true } };
        yield return new object[] { "domain", s with { Domain = "mymod" } };
        yield return new object[] { "domain case", s with { Domain = "Game" } };
        yield return new object[] { "categories", s with { CustomCategories = "" } };
        yield return new object[] { "scopes", s with { ScopeTexts = HandbookScopeTexts.Empty } };
        yield return new object[] { "scopes text", s with { ScopeTexts = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:m:lore", "wyrms") }) } };
        yield return new object[] { "boost", s with { Boost = 1.25f } };
    }

    [Theory]
    [MemberData(nameof(FieldChanges))]
    public void SameAsDetectsEachField(string field, HandbookEntryExtras changed)
    {
        HandbookEntry entry = Entry();
        Assert.False(changed.SameAs(entry), field);
        HandbookEntry applied = changed.ApplyTo(entry);
        Assert.NotSame(entry, applied);
        Assert.True(changed.SameAs(applied), field);
    }

    [Fact]
    public void ApplyToSetsEveryFieldAndKeepsTheRest()
    {
        HandbookEntry entry = Entry() with { Order = 7, SearchWeight = 2f, Components = "parts" };
        var scopes = HandbookScopeTexts.From(new (string?, string?)[] { ("custom:x:y", "text") });
        var extras = new HandbookEntryExtras("kw", true, "mymod", "custom:a:b\ncustom:a:c", scopes, -3f);
        HandbookEntry applied = extras.ApplyTo(entry);
        Assert.Equal("kw", applied.Keywords);
        Assert.True(applied.ExcludedFromSearch);
        Assert.Equal("mymod", applied.Domain);
        Assert.Equal("custom:a:b\ncustom:a:c", applied.CustomCategories);
        Assert.Equal(scopes, applied.ScopeTexts);
        Assert.Equal(-3f, applied.Boost);
        Assert.Equal(-1f, applied.RankWeight);
        // Everything else is the entry's.
        Assert.Equal(entry with
        {
            Keywords = "kw", ExcludedFromSearch = true, Domain = "mymod", CustomCategories = "custom:a:b\ncustom:a:c", ScopeTexts = scopes, Boost = -3f,
        }, applied);
        Assert.Equal(7, applied.Order);
        Assert.Equal("parts", applied.Components);
    }

    [Fact]
    public void NullScopeTextsCountAsEmpty()
    {
        HandbookEntry plain = new() { Key = "k", Title = "t" };
        var extras = new HandbookEntryExtras("", false, "", "", null, 0f);
        Assert.True(extras.SameAs(plain));
        Assert.Same(plain, extras.ApplyTo(plain));

        HandbookEntry withScopes = Entry();
        HandbookEntry cleared = (Same() with { ScopeTexts = null }).ApplyTo(withScopes);
        Assert.Same(HandbookScopeTexts.Empty, cleared.ScopeTexts);
        Assert.True((Same() with { ScopeTexts = null }).SameAs(cleared));
    }

    [Fact]
    public void NullStringsCountAsEmpty()
    {
        HandbookEntry plain = new() { Key = "k", Title = "t" };
        var extras = new HandbookEntryExtras(null!, false, null!, null!, null, 0f);
        Assert.True(extras.SameAs(plain));
        HandbookEntry applied = (extras with { Boost = 1f }).ApplyTo(plain);
        Assert.Equal("", applied.Keywords);
        Assert.Equal("", applied.Domain);
        Assert.Equal("", applied.CustomCategories);
    }

    [Fact]
    public void NullEntryThrows()
    {
        Assert.Throws<ArgumentNullException>(() => Same().SameAs(null!));
        Assert.Throws<ArgumentNullException>(() => Same().ApplyTo(null!));
    }

    // ---- HandbookRankingBoosts.Sum -------------------------------------------------------------------------------------------------

    [Fact]
    public void SumOfNoneIsZero()
    {
        Assert.Equal(0f, HandbookRankingBoosts.Sum(null));
        Assert.Equal(0f, HandbookRankingBoosts.Sum(Array.Empty<float>()));
    }

    [Fact]
    public void SumAddsUp() => Assert.Equal(2.5f, HandbookRankingBoosts.Sum(new[] { 1f, 2f, -0.5f }));

    [Fact]
    public void SumIgnoresNaNAndInfinity()
        => Assert.Equal(3f, HandbookRankingBoosts.Sum(new[] { 1f, float.NaN, float.PositiveInfinity, 2f, float.NegativeInfinity }));

    [Theory]
    [InlineData(new[] { 8f, 8f }, 10f)]
    [InlineData(new[] { -8f, -8f }, -10f)]
    [InlineData(new[] { 10f }, 10f)]
    [InlineData(new[] { -10f }, -10f)]
    [InlineData(new[] { 20f, -15f }, 5f)] // clamped once, after summing
    [InlineData(new[] { float.MaxValue, float.MaxValue }, 10f)]
    public void SumIsClamped(float[] boosts, float expected) => Assert.Equal(expected, HandbookRankingBoosts.Sum(boosts));

    [Fact]
    public void Bounds()
    {
        Assert.Equal(-10f, HandbookRankingBoosts.Min);
        Assert.Equal(10f, HandbookRankingBoosts.Max);
    }

    // ---- HandbookDomainOverrides.Normalize -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("mymod", "mymod")]
    [InlineData("  MyMod  ", "mymod")]
    [InlineData("GAME", "game")]
    [InlineData("my-mod_2", "my-mod_2")]
    public void NormalizeTrimsAndLowerCases(string domain, string expected) => Assert.Equal(expected, HandbookDomainOverrides.Normalize(domain));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("my mod")]
    [InlineData("my\tmod")]
    [InlineData("game:item")]
    [InlineData(":")]
    public void NormalizeBlankWhitespaceOrColonIsNoOpinion(string? domain) => Assert.Null(HandbookDomainOverrides.Normalize(domain));
}
