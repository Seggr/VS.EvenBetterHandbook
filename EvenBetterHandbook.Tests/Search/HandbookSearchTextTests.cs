using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using EvenBetterHandbook.Search;
using Vintagestory.API.Client;
using Vintagestory.API.Util;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookSearchText"/> is an exact port of vanilla's <c>StringUtil.ToSearchFriendly</c> and
/// <c>GuiDialog.RegexFromSearchText</c> (VS 1.22.7): checked against fixed expectations and against the real VintagestoryAPI methods.
/// </summary>
public sealed class HandbookSearchTextTests
{
    public static IEnumerable<object[]> Samples() => new[]
    {
        "", " ", "   ", "\t\n", "(", ")", "()", "a(b", "a (b) c", "«quote»", "\"word\"", "épée", "ÉPÉE", "naïve", "e\u0301", "Å",
        "\u212B", "한국어", "smørrebrød", "Straße", "saw-blade", "-", "*", "?", "x*y", "\\", "c:\\mods", "iron ingot", "  iron   ingot  ",
        "a\u00A0b", "a\u2003b", "a\u200Bb", "#tag", "50%", "[x]", "^$.|+{}", "ﬁ", "Ǆ", "\u0130", "ﬀoo bar\r\nbaz",
    }.Select(s => new object[] { s });

    [Theory]
    [InlineData("Épée", "Epee")]
    [InlineData("naïve", "naive")]
    [InlineData("ÉPÉE", "EPEE")]
    [InlineData("«a»", " a ")]
    [InlineData("\"x\"", " x ")]
    [InlineData("(b)", " b ")]
    [InlineData(" keep ", " keep ")]
    [InlineData("e\u0301", "e")]
    [InlineData("\u212B", "A")]
    [InlineData("smørrebrød", "smørrebrød")]
    [InlineData("Straße", "Straße")]
    [InlineData("saw-blade", "saw-blade")]
    [InlineData("", "")]
    public void ToSearchFriendlyStripsMarksReplacesQuotesAndBracketsAndDoesNotTrim(string input, string expected)
    {
        Assert.Equal(expected, HandbookSearchText.ToSearchFriendly(input));
    }

    [Fact]
    public void ToSearchFriendlyRecomposesToFormC()
    {
        // Hangul decomposes to jamo under FormD (letters, not marks) and must come back precomposed.
        string result = HandbookSearchText.ToSearchFriendly("한국어");
        Assert.Equal("한국어", result);
        Assert.True(result.IsNormalized(System.Text.NormalizationForm.FormC));
        Assert.Equal(3, result.Length);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void ToSearchFriendlyEqualsVanilla(string input)
    {
        Assert.Equal(input.ToSearchFriendly(), HandbookSearchText.ToSearchFriendly(input));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void PatternEqualsVanillaRegexFromSearchText(string input)
    {
        Regex vanilla = GuiDialog.RegexFromSearchText(input);
        Regex vanillaStrict = GuiDialog.RegexFromSearchText(input, strict: true);
        Assert.Equal(vanilla.ToString(), HandbookSearchText.Pattern(input, strict: false));
        Assert.Equal(vanillaStrict.ToString(), HandbookSearchText.Pattern(input, strict: true));
        Assert.Equal(vanilla.ToString(), HandbookSearchText.CreateRegex(input, strict: false).ToString());
        Assert.Equal(vanillaStrict.ToString(), HandbookSearchText.CreateRegex(input, strict: true).ToString());
        Assert.Equal(vanilla.Options, HandbookSearchText.CreateRegex(input, strict: false).Options);
        Assert.Equal(vanillaStrict.Options, HandbookSearchText.CreateRegex(input, strict: true).Options);
    }

    [Fact]
    public void CreateRegexUsesVanillaOptions()
    {
        const RegexOptions expected = RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.CultureInvariant;
        Assert.Equal(expected, HandbookSearchText.VanillaOptions);
        Assert.Equal(expected, HandbookSearchText.CreateRegex("iron", strict: false).Options);
        Assert.Equal(expected, HandbookSearchText.CreateRegex("iron", strict: true).Options);
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("   ", new string[0])]
    [InlineData("\t\n ", new string[0])]
    [InlineData("iron", new[] { "iron" })]
    [InlineData("  iron   ingot ", new[] { "iron", "ingot" })]
    [InlineData("(", new[] { "" })]
    [InlineData("( )", new[] { "", "" })]
    [InlineData("a(b", new[] { "a b" })]
    [InlineData("(iron)", new[] { "iron" })]
    [InlineData("épée EPEE", new[] { "epee", "EPEE" })]
    [InlineData("«x»", new[] { "x" })]
    [InlineData("a\u00A0b", new[] { "a", "b" })]
    [InlineData("saw-blade -", new[] { "saw-blade", "-" })]
    public void WordsSplitOnWhitespaceDropEmptyThenFriendlyTrim(string text, string[] expected)
    {
        Assert.Equal(expected, HandbookSearchText.Words(text));
    }

    [Theory]
    [InlineData("iron ore", false, "(iron|ore)")]
    [InlineData("iron ore", true, "(\\biron\\b|\\bore\\b)")]
    [InlineData("", false, "()")]
    [InlineData("", true, "()")]
    [InlineData("   ", false, "()")]
    [InlineData("   ", true, "()")]
    [InlineData("(", false, "()")]
    [InlineData("(", true, "(\\b\\b)")]
    [InlineData("a(b", false, "(a\\ b)")]
    [InlineData("a(b", true, "(\\ba\\ b\\b)")]
    [InlineData("x*y", false, "(x\\*y)")]
    [InlineData("?", false, "(\\?)")]
    [InlineData("\\", false, "(\\\\)")]
    [InlineData("saw-blade", false, "(saw-blade)")]
    [InlineData("saw-blade", true, "(\\bsaw-blade\\b)")]
    [InlineData("#tag", false, "(\\#tag)")]
    [InlineData("épée", false, "(epee)")]
    [InlineData("a.b [c]", false, "(a\\.b|\\[c])")]
    public void PatternIsVanillasExactString(string text, bool strict, string expected)
    {
        Assert.Equal(expected, HandbookSearchText.Pattern(text, strict));
    }

    [Fact]
    public void NullArgumentsThrow()
    {
        Assert.Throws<System.ArgumentNullException>(() => HandbookSearchText.ToSearchFriendly(null!));
        Assert.Throws<System.ArgumentNullException>(() => HandbookSearchText.Words(null!));
    }
}
