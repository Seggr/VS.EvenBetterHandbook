extern alias mod;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Newtonsoft.Json.Linq;
using Xunit;
using HandbookText = mod::EvenBetterHandbook.HandbookText;

namespace EvenBetterHandbook.Tests.Localization;

/// <summary>
/// The shipped language files and the mod's source (docs/localization.md): every language of the game's selector, complete and well formed;
/// every text on the screen comes from a lang key. The checks themselves: <see cref="LangFileCheckerTests"/>,
/// <see cref="LangSourceScannerTests"/>.
/// </summary>
public sealed class LangFilesTests
{
    /// <summary>In en.json without being used in the source: the mod's name, for whoever looks it up.</summary>
    private static readonly string[] UnusedKeys = { "modname" };

    private static string Read(string language) => File.ReadAllText(Path.Combine(LangFileChecker.LangFolder, language + ".json"));

    private static string[] FileNames() => Directory.GetFiles(LangFileChecker.LangFolder).Select(f => Path.GetFileName(f)).ToArray();

    private static void AssertNone(IReadOnlyCollection<string> problems)
        => Assert.True(problems.Count == 0, problems.Count + " problem(s):" + Environment.NewLine + string.Join(Environment.NewLine, problems));

    /// <summary>The files that exist; the missing ones are reported once, by <see cref="EveryLanguageHasAFile_AndNoOtherFileIsThere"/>.</summary>
    public static TheoryData<string> ExistingLanguages()
    {
        var data = new TheoryData<string>();
        foreach (string file in FileNames().Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileNameWithoutExtension(file));
        }
        return data;
    }

    [Fact]
    public void EveryLanguageHasAFile_AndNoOtherFileIsThere()
    {
        Assert.Equal(33, LangFileChecker.Languages.Distinct(StringComparer.Ordinal).Count());
        AssertNone(LangFileChecker.CheckFileNames(FileNames()));
    }

    /// <summary>A game version with a new language: add it to <see cref="LangFileChecker.Languages"/> and translate it.</summary>
    [Fact]
    public void EveryLanguageOfTheInstalledGame_IsShipped()
    {
        string selector = Path.Combine(ModAssembly.GameDir, "assets", "game", "lang", "languages.json");
        string[] codes = JArray.Parse(File.ReadAllText(selector)).Select(l => (string)l["code"]!).ToArray();
        Assert.True(codes.Length > 30, $"Only {codes.Length} languages in {selector}.");
        Assert.Empty(codes.Except(LangFileChecker.Languages, StringComparer.Ordinal));
        Assert.Empty(codes.Except(FileNames().Select(f => Path.GetFileNameWithoutExtension(f)), StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ExistingLanguages))]
    public void LanguageFileIsCompleteAndRight(string language) => AssertNone(LangFileChecker.Check(language, Read(language), Read("en")));

    /// <summary>Chinese texts get their places to wrap when they are shown (<see cref="HandbookTextFit.BreakLongRuns"/>).</summary>
    [Fact]
    public void ChineseTexts_AreShownWithoutLongRuns()
    {
        foreach (string language in FileNames().Select(f => Path.GetFileNameWithoutExtension(f)).Where(l => l.StartsWith("zh-", StringComparison.Ordinal)))
        {
            foreach ((string key, string text) in LangFileChecker.Parse(Read(language), new List<string>()))
            {
                string shown = HandbookTextFit.BreakLongRuns(text, HandbookText.LongestRun);
                Assert.Equal(text.Replace(" ", ""), shown.Replace(" ", ""));
                Assert.All(shown.Split(' '), run => Assert.True(run.Length <= HandbookText.LongestRun, $"{language} {key}: {run}"));
            }
        }
    }

    /// <summary>The checker's lists name nothing that is gone.</summary>
    [Fact]
    public void KeptTokensAndExceptions_StillExist()
    {
        Dictionary<string, string> english = LangFileChecker.Parse(Read("en"), new List<string>());
        Assert.All(LangFileChecker.KeptTokens, t => Assert.Contains(english.Values, v => v.Contains(t, StringComparison.Ordinal)));
        Assert.Empty(LangFileChecker.EqualToEnglish.Keys.Except(english.Keys));
        Assert.Empty(LangFileChecker.EqualToEnglish.Values.Where(v => v != "*").SelectMany(v => v.Split(' ')).Except(LangFileChecker.Languages));
        Assert.Empty(UnusedKeys.Except(english.Keys));
        Assert.All(LangFileChecker.LongestTexts.Keys, l => Assert.Contains(english.Keys, k => k == l || (l.EndsWith('*') && k.StartsWith(l[..^1], StringComparison.Ordinal))));
    }

    [Fact]
    public void Source_EveryKeyExists_AndEveryKeyIsUsed()
    {
        LangSourceScanner source = LangSourceScanner.OfTheMod();
        HashSet<string> used = source.Keys;
        Assert.True(used.Count > 40, $"Only {used.Count} keys found.");
        // The keys completed at run time (LangSourceScanner.RunTimeKeyStarts).
        const string Domain = "evenbetterhandbook:";
        used.UnionWith(Enum.GetValues<HandbookSearchScope>().Select(s => HandbookSearchScopes.LangKey(s)[Domain.Length..]));
        used.UnionWith(Enum.GetValues<HandbookTier>().Select(t => HandbookTierCodes.LangKey(t)[Domain.Length..]));

        Dictionary<string, string> english = LangFileChecker.Parse(Read("en"), new List<string>());
        AssertNone(used.Where(k => !english.ContainsKey(k)).Select(k => k + ": used in the source, not in en.json")
            .Concat(english.Keys.Where(k => !used.Contains(k) && !UnusedKeys.Contains(k)).Select(k => k + ": in en.json, not used in the source")).ToList());
    }

    [Fact]
    public void Source_ShowsNoTextWithoutALangKey() => AssertNone(LangSourceScanner.OfTheMod().Problems);

    /// <summary>
    /// What the zip is made of (build.ps1 and .github/scripts/package.sh take the build output's <c>assets</c> folder): every file is there
    /// as a loose file, none was taken for a culture and moved into a satellite assembly (framework lesson GUI-30).
    /// </summary>
    [Fact]
    public void BuiltMod_HasEveryLanguageFile_AndNoSatelliteAssembly()
    {
        string output = Path.GetDirectoryName(ModAssembly.FindModAssembly())!;
        string folder = Path.Combine(output, "assets", "evenbetterhandbook", "lang");
        foreach (string name in FileNames())
        {
            string built = Path.Combine(folder, name);
            Assert.True(File.Exists(built), "Not in the build output: " + built);
            Assert.Equal(File.ReadAllBytes(Path.Combine(LangFileChecker.LangFolder, name)), File.ReadAllBytes(built));
        }
        Assert.Empty(Directory.GetFiles(output, "*.resources.dll", SearchOption.AllDirectories));
    }
}
