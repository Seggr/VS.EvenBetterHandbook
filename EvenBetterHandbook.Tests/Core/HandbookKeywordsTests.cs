using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookKeywords"/>: <see cref="HandbookKeywords.Resolve"/> (plain keywords, <c>@</c> lang keys, <c>@@</c> escapes, translations
/// split on <c>;</c> / new lines, a throwing or missing translator) and <see cref="HandbookKeywords.Join"/> (search friendly, whitespace
/// collapsed, case-insensitive dedupe, one per line).
/// </summary>
public sealed class HandbookKeywordsTests
{
    private static readonly Dictionary<string, string> Lang = new(StringComparer.Ordinal)
    {
        ["mymod:kw-copper"] = "cu; copper metal \n\r\n red metal ;; ",
        ["mymod:single"] = "brass",
        ["mymod:blank"] = "   ",
    };

    private static string? Translate(string key) => Lang.TryGetValue(key, out string? value) ? value : null;

    private static string[] Resolve(string? raw, Func<string, string?>? translate = null) => HandbookKeywords.Resolve(raw, translate).ToArray();

    // ---- Resolve -------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("copper", "copper")]
    [InlineData("  cu  ", "cu")]
    [InlineData("two words", "two words")]
    [InlineData("a;b", "a;b")] // a plain keyword is not split
    [InlineData("mail@home", "mail@home")]
    public void PlainKeywordIsItself(string raw, string expected)
    {
        Assert.Equal(new[] { expected }, Resolve(raw, Translate));
        Assert.Equal(new[] { expected }, Resolve(raw));
    }

    [Fact]
    public void LangKeyIsTranslated()
    {
        Assert.Equal(new[] { "brass" }, Resolve("@mymod:single", Translate));
        Assert.Equal(new[] { "brass" }, Resolve("  @ mymod:single  ", Translate)); // the key is trimmed
    }

    [Fact]
    public void TranslationIsSplitOnSemicolonsAndNewLines()
        => Assert.Equal(new[] { "cu", "copper metal", "red metal" }, Resolve("@mymod:kw-copper", Translate));

    [Theory]
    [InlineData("@mymod:missing")]
    [InlineData("@mymod:blank")]
    [InlineData("@")]
    [InlineData("@   ")]
    public void UntranslatedOrEmptyLangKeyIsDropped(string raw) => Assert.Empty(Resolve(raw, Translate));

    [Theory]
    [InlineData("@@home", "@home")]
    [InlineData("@@", "@")]
    [InlineData("@@mymod:single", "@mymod:single")] // escaped: never translated
    public void DoubleAtEscapesALiteralAt(string raw, string expected)
    {
        Assert.Equal(new[] { expected }, Resolve(raw, Translate));
        Assert.Equal(new[] { expected }, Resolve(raw));
    }

    [Fact]
    public void ThrowingTranslateDropsTheKeyword()
        => Assert.Empty(Resolve("@mymod:single", _ => throw new InvalidOperationException("lang not loaded")));

    [Fact]
    public void NullTranslateDropsLangKeysOnly()
    {
        Assert.Empty(Resolve("@mymod:single"));
        Assert.Equal(new[] { "cu" }, Resolve("cu"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t")]
    public void NullOrWhitespaceGivesNothing(string? raw) => Assert.Empty(Resolve(raw, Translate));

    [Fact]
    public void TranslateIsNotCalledForPlainOrEscapedKeywords()
    {
        int calls = 0;
        string? Counting(string key)
        {
            calls++;
            return "x";
        }
        Resolve("plain", Counting);
        Resolve("@@escaped", Counting);
        Assert.Equal(0, calls);
        Resolve("@key", Counting);
        Assert.Equal(1, calls);
    }

    // ---- Join ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void JoinMakesKeywordsSearchFriendly()
        // Diacritics dropped, « » " ( ) become spaces (then collapsed), like vanilla's page text.
        => Assert.Equal("epee\ncuivre rouge\nquote", HandbookKeywords.Join(new[] { "épée", "cuivre (rouge)", "\"quote\"" }));

    [Fact]
    public void JoinCollapsesWhitespaceRunsAndTrims()
        => Assert.Equal("copper ingot\nred metal", HandbookKeywords.Join(new[] { "  copper \t  ingot ", "red\n\nmetal" }));

    [Fact]
    public void JoinDropsDuplicatesIgnoringCaseKeepingTheFirst()
        => Assert.Equal("Copper\ntin", HandbookKeywords.Join(new[] { "Copper", "copper", "tin", "COPPER", "Tin", " copper " }));

    [Fact]
    public void JoinDuplicatesAreComparedAfterCleaning()
        => Assert.Equal("cuivre", HandbookKeywords.Join(new[] { "cuivre", "cuïvre", "(cuivre)" }));

    [Fact]
    public void JoinDropsNullBlankAndNothingLeft()
    {
        Assert.Equal("a\nb", HandbookKeywords.Join(new[] { null, "", "  ", "a", "()", "« »", "b" }));
        Assert.Equal("", HandbookKeywords.Join(new string?[] { null, " ", "()" }));
        Assert.Equal("", HandbookKeywords.Join(Array.Empty<string>()));
        Assert.Equal("", HandbookKeywords.Join(null));
    }

    [Fact]
    public void JoinSeparatorIsANewLine()
    {
        string joined = HandbookKeywords.Join(new[] { "a", "b", "c" });
        Assert.Equal("a\nb\nc", joined);
        Assert.DoesNotContain('\r', joined);
    }

    [Fact]
    public void ResolveThenJoin()
    {
        string joined = HandbookKeywords.Join(new[] { "@mymod:kw-copper", "@@cu", "CU", "@mymod:missing" }
            .SelectMany(raw => HandbookKeywords.Resolve(raw, Translate)));
        Assert.Equal("cu\ncopper metal\nred metal\n@cu", joined);
    }

    [Fact]
    public void LangKeyPrefixIsAt() => Assert.Equal('@', HandbookKeywords.LangKeyPrefix);
}
