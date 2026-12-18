using System;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookCustomCodes"/>: the namespaced codes of registered categories / search scopes (<c>custom:&lt;owner&gt;:&lt;code&gt;</c>),
/// <see cref="HandbookCustomCodes.IsCustom"/> and the label rule (<c>@langkey</c>, <c>@@</c>, fallbacks).
/// </summary>
public sealed class HandbookCustomCodesTests
{
    [Fact]
    public void PrefixIsCustom() => Assert.Equal("custom:", HandbookCustomCodes.Prefix);

    // ---- Make ----------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("mymod", "metals", "custom:mymod:metals")]
    [InlineData(" mymod ", " metals ", "custom:mymod:metals")] // both trimmed
    [InlineData("MyMod", "Metals", "custom:MyMod:Metals")] // case kept
    [InlineData("mymod", "a:b", "custom:mymod:a:b")] // ':' is allowed in the code
    [InlineData("mymod", "custom:other:x", "custom:mymod:custom:other:x")] // another owner's full code is nested
    public void MakePrefixesTheCode(string owner, string code, string expected)
        => Assert.Equal(expected, HandbookCustomCodes.Make(owner, code));

    [Theory]
    [InlineData("custom:mymod:metals")]
    [InlineData("  custom:mymod:metals  ")]
    public void MakeKeepsAnAlreadyPrefixedCodeOfTheSameOwner(string code)
        => Assert.Equal("custom:mymod:metals", HandbookCustomCodes.Make("mymod", code));

    [Theory]
    [InlineData("custom:mymod:")]
    [InlineData("  custom:mymod:  ")]
    public void MakeOwnPrefixAloneThrows(string code)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => HandbookCustomCodes.Make("mymod", code));
        Assert.Equal("code", ex.ParamName);
    }

    [Fact]
    public void MakeNestsAnotherOwnersBarePrefix()
        => Assert.Equal("custom:mymod:custom:other:", HandbookCustomCodes.Make("mymod", "custom:other:"));

    [Fact]
    public void MakeIsIdempotent()
    {
        string once = HandbookCustomCodes.Make("mymod", "metals");
        Assert.Equal(once, HandbookCustomCodes.Make("mymod", once));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("my:mod")]
    [InlineData("my mod")]
    [InlineData("my\tmod")]
    public void MakeInvalidOwnerThrows(string? owner)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => HandbookCustomCodes.Make(owner, "metals"));
        Assert.Equal("ownerModId", ex.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two words")]
    [InlineData("line\nbreak")]
    public void MakeInvalidCodeThrows(string? code)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => HandbookCustomCodes.Make("mymod", code));
        Assert.Equal("code", ex.ParamName);
    }

    // ---- IsCustom ------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("custom:mymod:metals", true)]
    [InlineData("custom:x", true)]
    [InlineData("custom:", false)] // nothing after the prefix
    [InlineData("Custom:mymod:metals", false)] // ordinal
    [InlineData("mod:mymod", false)]
    [InlineData("tools", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCustom(string? code, bool expected) => Assert.Equal(expected, HandbookCustomCodes.IsCustom(code));

    [Fact]
    public void MadeCodesAreCustom() => Assert.True(HandbookCustomCodes.IsCustom(HandbookCustomCodes.Make("a", "b")));

    // ---- Label ---------------------------------------------------------------------------------------------------------------------

    private static string? Translate(string key) => key == "mymod:cat-metals" ? "Metals" : key == "mymod:blank" ? "  " : null;

    [Theory]
    [InlineData("Metals", "Metals")]
    [InlineData("  Metals  ", "Metals")]
    [InlineData("@mymod:cat-metals", "Metals")]
    [InlineData("@ mymod:cat-metals ", "Metals")]
    [InlineData("@mymod:missing", "mymod:missing")] // no translation: the key
    [InlineData("@mymod:blank", "mymod:blank")] // blank translation: the key
    [InlineData("@@home", "@home")]
    [InlineData("@@", "@")]
    [InlineData("@", "fallback")] // an empty key
    [InlineData("", "fallback")]
    [InlineData("   ", "fallback")]
    [InlineData(null, "fallback")]
    public void LabelRules(string? raw, string expected) => Assert.Equal(expected, HandbookCustomCodes.Label(raw, Translate, "fallback"));

    [Fact]
    public void LabelWithAThrowingTranslateShowsTheKey()
        => Assert.Equal("mymod:cat-metals", HandbookCustomCodes.Label("@mymod:cat-metals", _ => throw new InvalidOperationException(), "fb"));

    [Fact]
    public void LabelWithoutTranslateShowsTheKey()
    {
        Assert.Equal("mymod:cat-metals", HandbookCustomCodes.Label("@mymod:cat-metals", null, "fb"));
        Assert.Equal("Plain", HandbookCustomCodes.Label("Plain", null, "fb"));
    }

    [Fact]
    public void LabelTrimsTheTranslation()
        => Assert.Equal("Metals", HandbookCustomCodes.Label("@k", _ => "  Metals \n", "fb"));
}
