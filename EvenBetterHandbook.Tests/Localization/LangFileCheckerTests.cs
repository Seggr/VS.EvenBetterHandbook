using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace EvenBetterHandbook.Tests.Localization;

/// <summary>Each check of <see cref="LangFileChecker"/> catches a bad file (and leaves a good one alone).</summary>
public sealed class LangFileCheckerTests
{
    private const string English = """
        {
          "plain": "Loading",
          "count": "{0} of {1}",
          "command": "Start one with .ebh debug comparepages run",
          "log": "EvenBetterHandbook: see client-main.log",
          "tag": "a & b"
        }
        """;

    private const string GermanPlain = "Laden";

    /// <summary>A right German file with <paramref name="key"/>'s text replaced (JSON escapes allowed).</summary>
    private static string German(string key = "", string text = "")
    {
        var texts = new Dictionary<string, string>
        {
            ["plain"] = GermanPlain,
            ["count"] = "{0} von {1}",
            ["command"] = "Starte einen mit .ebh debug comparepages run",
            ["log"] = "EvenBetterHandbook: siehe client-main.log",
            ["tag"] = "a und b",
        };
        if (key.Length > 0)
        {
            texts[key] = text;
        }
        return "{" + string.Join(", ", texts.Select(t => "\"" + t.Key + "\": \"" + t.Value + "\"")) + "}";
    }

    private static string OnlyProblem(string json, string language = "de") => Assert.Single(LangFileChecker.Check(language, json, English));

    [Fact]
    public void RightFile_HasNoProblem() => Assert.Empty(LangFileChecker.Check("de", German(), English));

    [Fact]
    public void FileNames_MissingAndUnknownLanguages()
    {
        List<string> names = LangFileChecker.Languages.Select(l => l + ".json").ToList();
        Assert.Empty(LangFileChecker.CheckFileNames(names));
        names.Remove("th.json");
        names.Add("sv.json"); // the game's code is sv-se
        names.Add("DE.json");
        Assert.Equal(new[] { "th.json: missing", "sv.json: no language of the game", "DE.json: no language of the game" }, LangFileChecker.CheckFileNames(names));
    }

    [Theory]
    [InlineData("{ \"plain\": ")]
    [InlineData("[ \"plain\" ]")]
    [InlineData("{ \"plain\": \"\\ud83d\" }")] // half a character
    public void NotAJsonObject(string json) => Assert.Contains(LangFileChecker.Check("de", json, English), p => p.StartsWith("not a JSON object", System.StringComparison.Ordinal));

    [Fact]
    public void MissingKey() => Assert.Equal("log: missing", OnlyProblem(German().Replace(", \"log\": \"EvenBetterHandbook: siehe client-main.log\"", "")));

    [Fact]
    public void UnknownKey() => Assert.Equal("Plain: is not in en.json", OnlyProblem(German("Plain", "x")));

    [Fact]
    public void DoubleKey() => Assert.Equal("plain: is there twice", OnlyProblem(German().TrimEnd('}') + ", \"plain\": \"Lade\"}"));

    [Fact]
    public void OtherOrder()
    {
        const string english = """{ "a": "One", "b": "Two", "c": "Three" }""";
        Assert.Equal("c: not in the order of en.json, b comes first",
            Assert.Single(LangFileChecker.Check("de", """{ "a": "Eins", "c": "Drei", "b": "Zwei" }""", english)));
        // A key that is missing is only missing.
        Assert.Equal("b: missing", Assert.Single(LangFileChecker.Check("de", """{ "a": "Eins", "c": "Drei" }""", english)));
    }

    [Theory]
    [InlineData("bookmark", "Bookmark", 16)]
    [InlineData("category-all", "All categories", 21)]
    [InlineData("result-count-one", "1 page", 30)]
    [InlineData("search-placeholder", "Search...", 30)]
    [InlineData("status-ready", "Full text ready", 60)]
    public void TooLong(string key, string text, int limit)
    {
        string english = "{\"" + key + "\": \"" + text + "\"}";
        Assert.Empty(LangFileChecker.Check("de", english.Replace(text, new string('x', limit)), english));
        Assert.Contains("room for " + limit, Assert.Single(LangFileChecker.Check("de", english.Replace(text, new string('x', limit + 1)), english)));
        // A Chinese character takes the room of two.
        Assert.Empty(LangFileChecker.Check("ja", english.Replace(text, new string('\u4E00', limit / 2)), english));
        Assert.Contains("room for " + limit, Assert.Single(LangFileChecker.Check("ja", english.Replace(text, new string('\u4E00', limit / 2 + 1)), english)));
    }

    [Fact]
    public void TooLong_WithWhatIsPutIn()
    {
        const string count = """{ "result-count": "{0} pages" }""";
        Assert.Empty(LangFileChecker.Check("de", count.Replace(" pages", new string('x', 25)), count)); // and five digits
        Assert.Contains("room for 30", Assert.Single(LangFileChecker.Check("de", count.Replace(" pages", new string('x', 26)), count)));
        const string scoped = """{ "scope-all": "Everything", "scope-body": "Body", "search-placeholder-scoped": "Search: {0}" }""";
        Assert.Empty(LangFileChecker.Check("en", scoped, scoped));
        string german = scoped.Replace("Everything", "Alles").Replace("Search", "Suche");
        Assert.Empty(LangFileChecker.Check("de", german.Replace("Body", new string('x', 23)), scoped));
        Assert.Contains("room for 30", Assert.Single(LangFileChecker.Check("de", german.Replace("Body", new string('x', 24)), scoped)));
    }

    [Fact]
    public void NoText() => Assert.Contains("plain: is not a text", LangFileChecker.Check("de", German().Replace("\"" + GermanPlain + "\"", "null"), English));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Blank(string text) => Assert.Equal("plain: blank", OnlyProblem(German("plain", text)));

    [Fact]
    public void StillEnglish()
    {
        Assert.Contains("still English", OnlyProblem(German("plain", "Loading")));
        // On the list of texts that may equal the English: "Mod: {0}" in German, not in French.
        const string mod = "{\"category-mod\": \"Mod: {0}\"}";
        Assert.Empty(LangFileChecker.Check("de", mod, mod));
        Assert.Contains("still English", Assert.Single(LangFileChecker.Check("fr", mod, mod)));
        const string name = "{\"modname\": \"EvenBetterHandbook\"}";
        Assert.Empty(LangFileChecker.Check("fr", name, name));
        Assert.Empty(LangFileChecker.Check("en", English, English));
    }

    [Theory]
    [InlineData("{0} von")] // one is missing
    [InlineData("{0} von {2}")] // another one
    [InlineData("{0} von {1} {1}")] // one too many
    [InlineData("0 von {1}")]
    public void OtherPlaceholders(string text) => Assert.Contains("placeholders", OnlyProblem(German("count", text)));

    [Theory]
    [InlineData("{0} von {1} {")]
    [InlineData("{0} von {1} {x}")]
    public void StrayBrace(string text) => Assert.Contains("brace", OnlyProblem(German("count", text)));

    [Fact]
    public void PlaceholdersMayChangePlaces() => Assert.Empty(LangFileChecker.Check("de", German("count", "{1}, davon {0}"), English));

    [Theory]
    [InlineData("command", "Starte einen mit .ebh debug vergleiche los", ".ebh debug comparepages run")]
    [InlineData("log", "EvenBetterHandbook: siehe client-haupt.log", "client-main.log")]
    [InlineData("log", "Besseres Handbuch: siehe client-main.log", "EvenBetterHandbook")]
    public void TranslatedToken(string key, string text, string token) => Assert.Equal(key + ": must keep \"" + token + "\" as it is", OnlyProblem(German(key, text)));

    [Theory]
    [InlineData("plain", "Laden <")]
    [InlineData("plain", "Laden >")]
    [InlineData("plain", "Laden & mehr")]
    [InlineData("tag", "a & b & c")] // the English has one
    public void AddedMarkupSign(string key, string text) => Assert.Contains("the English does not have", OnlyProblem(German(key, text)));

    [Theory]
    [InlineData("000A")] // line break
    [InlineData("00A0")] // no-break space
    [InlineData("00AD")] // soft hyphen
    [InlineData("034F")] // combining grapheme joiner
    [InlineData("200B")] // zero width space
    [InlineData("200F")] // right-to-left mark
    [InlineData("202B")] // right-to-left embedding
    [InlineData("2067")] // right-to-left isolate
    [InlineData("3000")] // ideographic space
    [InlineData("3164")] // Hangul filler
    [InlineData("E000")] // private use
    [InlineData("FB50")] // Arabic presentation forms, first and last of each block
    [InlineData("FDFF")]
    [InlineData("FE70")]
    [InlineData("FEFC")]
    [InlineData("FEFF")] // byte order mark
    public void UnusableCharacter(string code) => Assert.Contains("U+" + code, OnlyProblem(German("plain", "La\\u" + code + "den")));

    [Fact]
    public void CharacterAboveUFFFF()
        => Assert.All(LangFileChecker.Check("de", German("plain", "Laden \\ud83d\\ude00"), English), p => Assert.Contains("above U+FFFF", p));

    [Fact]
    public void CharacterAboveUFFFF_IsAProblem() => Assert.NotEmpty(LangFileChecker.Check("de", German("plain", "Laden \\ud83d\\ude00"), English));

    [Fact]
    public void PlainArabicLettersAndMarks_AreFine()
        => Assert.Empty(LangFileChecker.Check("ar", German("plain", "\\u0645\\u064E\\u0631\\u0640\\u062D\\u0628\\u0627\\u060C \\u0663\\u061F"), English));

    [Theory]
    [InlineData(" Laden")]
    [InlineData("Laden ")]
    public void OtherWhiteSpaceAtTheEnds(string text) => Assert.Contains("white space", OnlyProblem(German("plain", text)));

    [Fact]
    public void LongThaiRun()
    {
        string thai = string.Concat(Enumerable.Repeat("\\u0E01", LangFileChecker.LongestThaiRun));
        Assert.Empty(LangFileChecker.Check("th", German("plain", thai + " " + thai), English));
        Assert.Contains("Thai", OnlyProblem(German("plain", thai + "\\u0E01"), "th"));
        // Long paths and codes are not Thai.
        Assert.Empty(LangFileChecker.Check("th", German("plain", "\\u0E01 " + new string('x', 80)), English));
    }
}
