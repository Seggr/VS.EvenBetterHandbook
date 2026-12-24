using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EvenBetterHandbook.Tests.Localization;

/// <summary>
/// What a language file (<c>assets/evenbetterhandbook/lang/&lt;code&gt;.json</c>) must be: docs/localization.md. Every method returns the
/// problems as text, empty when all is well.
/// </summary>
internal static class LangFileChecker
{
    /// <summary>
    /// English and every language of the game's selector (<c>assets/game/lang/languages.json</c>), of all supported game versions together.
    /// Written out on purpose, so that no language can be dropped unnoticed.
    /// </summary>
    internal static readonly string[] Languages =
    {
        "en",
        "ar",     // Arabic
        "be",     // Belarusian
        "bg",     // Bulgarian; 1.22 only, 1.23 dropped it
        "cs",     // Czech
        "da",     // Danish
        "de",     // German
        "eo",     // Esperanto
        "es-419", // Spanish (Latin America)
        "es-es",  // Spanish (Spain)
        "fi",     // Finnish
        "fr",     // French
        "hu",     // Hungarian
        "is",     // Icelandic
        "it",     // Italian
        "ja",     // Japanese
        "ko",     // Korean
        "lt",     // Lithuanian
        "nl",     // Dutch
        "no",     // Norwegian
        "pl",     // Polish
        "pt-br",  // Portuguese (Brazil)
        "pt-pt",  // Portuguese (Portugal)
        "ru",     // Russian
        "sk",     // Slovak
        "sr",     // Serbian
        "sv-se",  // Swedish
        "th",     // Thai
        "tr",     // Turkish
        "uk",     // Ukrainian
        "vi",     // Vietnamese
        "zh-cn",  // Chinese (Simplified)
        "zh-tw",  // Chinese (Traditional)
    };

    /// <summary>What a player types, a file or a name: it stays as it is, wherever the English text has it.</summary>
    internal static readonly string[] KeptTokens =
    {
        "EvenBetterHandbook", ".ebh debug comparepages run", ".ebh debug comparepages cancel", "'full'", "'verifyrecipes'", "client-main.log",
        "count:", "code:", "item-hammer-copper",
    };

    /// <summary>Texts that are right although they equal the English one: key, then the languages (<c>*</c>: all).</summary>
    internal static readonly IReadOnlyDictionary<string, string> EqualToEnglish = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["modname"] = "*",
        ["category-mod"] = "da de es-419 es-es hu it nl no pl pt-br pt-pt sk vi",
        ["group-tutorials"] = "de nl",
        ["tab-tutorials"] = "de nl",
        ["group-pages"] = "fr",
        ["result-count-one"] = "fr",
        ["tab-guide"] = "fr",
    };

    /// <summary>The game breaks Thai only at spaces and loses characters of a longer run (framework lesson GUI-32).</summary>
    internal const int LongestThaiRun = 40;

    private static readonly Regex Placeholder = new(@"\{\d+\}", RegexOptions.CultureInvariant);

    /// <summary>The languages without a file, and the files that belong to no language (the game would ignore them).</summary>
    internal static List<string> CheckFileNames(IEnumerable<string> fileNames)
    {
        string[] expected = Languages.Select(l => l + ".json").ToArray();
        string[] found = fileNames.ToArray();
        return expected.Except(found, StringComparer.Ordinal).Select(f => f + ": missing")
            .Concat(found.Except(expected, StringComparer.Ordinal).Select(f => f + ": no language of the game")).ToList();
    }

    /// <summary>The texts of a file. Not a flat JSON object of texts, or a key twice: a problem.</summary>
    internal static Dictionary<string, string> Parse(string json, List<string> problems)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    problems.Add(property.Name + ": is not a text");
                }
                else if (!texts.TryAdd(property.Name, property.Value.GetString()!))
                {
                    problems.Add(property.Name + ": is there twice");
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            problems.Add("not a JSON object: " + ex.Message);
        }
        return texts;
    }

    /// <summary>Everything wrong with the file of <paramref name="language"/>, compared with the English one.</summary>
    internal static List<string> Check(string language, string json, string englishJson)
    {
        var problems = new List<string>();
        Dictionary<string, string> english = Parse(englishJson, problems);
        Dictionary<string, string> texts = Parse(json, problems);
        problems.AddRange(english.Keys.Where(k => !texts.ContainsKey(k)).Select(k => k + ": missing"));
        foreach ((string key, string text) in texts)
        {
            if (!english.TryGetValue(key, out string? source))
            {
                problems.Add(key + ": is not in en.json");
                continue;
            }
            problems.AddRange(CheckText(language, key, text, source).Select(p => key + ": " + p));
        }
        return problems;
    }

    private static IEnumerable<string> CheckText(string language, string key, string text, string english)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield return "blank";
            yield break;
        }
        if (language != "en" && text == english && !MayEqualEnglish(language, key))
        {
            yield return "still English (if that is right, add it to " + nameof(EqualToEnglish) + ")";
        }
        if (!Placeholders(text).SequenceEqual(Placeholders(english)))
        {
            yield return $"has the placeholders [{string.Join(" ", Placeholders(text))}], the English has [{string.Join(" ", Placeholders(english))}]";
        }
        if (Placeholder.Replace(text, "").IndexOfAny(new[] { '{', '}' }) >= 0)
        {
            yield return "has a brace that is no placeholder {0}";
        }
        foreach (string token in KeptTokens.Where(t => Count(text, t) < Count(english, t)))
        {
            yield return "must keep \"" + token + "\" as it is";
        }
        foreach (string sign in new[] { "<", ">", "&" }.Where(s => Count(text, s) > Count(english, s)))
        {
            yield return "has a \"" + sign + "\" the English does not have";
        }
        foreach (char c in text.Where(IsUnusable).Distinct())
        {
            yield return "has the character U+" + ((int)c).ToString("X4", CultureInfo.InvariantCulture) + " (invisible, above U+FFFF, or an Arabic presentation form)";
        }
        if (Edges(text) != Edges(english))
        {
            yield return "starts or ends with other white space than the English";
        }
        int run = text.Split(' ').Where(part => part.Any(IsThai)).Select(part => part.Length).DefaultIfEmpty(0).Max();
        if (run > LongestThaiRun)
        {
            yield return $"has {run} Thai characters without a space, at most {LongestThaiRun} are allowed";
        }
    }

    private static bool MayEqualEnglish(string language, string key)
        => EqualToEnglish.TryGetValue(key, out string? languages) && (languages == "*" || languages.Split(' ').Contains(language));

    private static IEnumerable<string> Placeholders(string text) => Placeholder.Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal);

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

    private static (string, string) Edges(string text) => (text[..^text.TrimStart().Length], text[text.TrimEnd().Length..]);

    private static bool IsThai(char c) => c is >= '\u0E00' and <= '\u0E7F';

    /// <summary>
    /// Surrogates, control and formatting characters (zero-width ones, text direction, soft hyphen), every space but the normal one,
    /// unassigned and private characters, blank letters and marks, and the Arabic presentation forms.
    /// </summary>
    private static bool IsUnusable(char c)
        => c != ' ' && CharUnicodeInfo.GetUnicodeCategory(c)
               is UnicodeCategory.Surrogate or UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.SpaceSeparator
               or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse
           || c is '\u034F' or '\u115F' or '\u1160' or '\u2800' or '\u3164' or '\uFFA0'
           || c is (>= '\uFE00' and <= '\uFE0F') or (>= '\uFB50' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFF');

    /// <summary>The repository's root folder.</summary>
    internal static string RepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EvenBetterHandbook.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("EvenBetterHandbook.sln not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The folder of the shipped language files.</summary>
    internal static string LangFolder => Path.Combine(RepoRoot(), "EvenBetterHandbook", "assets", "evenbetterhandbook", "lang");
}
