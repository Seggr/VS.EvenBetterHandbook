extern alias mod;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EvenBetterHandbook.Tests.PageIndex;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.Common;
using Xunit;
using HandbookSession = mod::EvenBetterHandbook.Runtime.HandbookSession;
using HandbookText = mod::EvenBetterHandbook.HandbookText;

namespace EvenBetterHandbook.Tests.Localization;

/// <summary>
/// How texts are chosen at run time, on the game's own <see cref="Lang"/> and <see cref="TranslationService"/>: EvenBetterHandbook's shipped
/// files, and small made-up files of the game and of another mod. <see cref="Lang"/> is shared: one after the other with the tests that
/// need its state, which is put back afterwards.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class HandbookTextTests : IDisposable
{
    private const string Own = "evenbetterhandbook";

    private readonly Dictionary<string, ITranslationService> languagesBefore = new(Lang.AvailableLanguages);
    private readonly string? localeBefore = Lang.CurrentLocale;
    private readonly List<IAsset> assets = new();

    public void Dispose()
    {
        Lang.AvailableLanguages.Clear();
        foreach ((string code, ITranslationService service) in languagesBefore)
        {
            Lang.AvailableLanguages[code] = service;
        }
        Lang.ChangeLanguage(localeBefore);
    }

    /// <summary>A language file of <paramref name="domain"/>; a later one overrides keys of an earlier one, as with mods in the game.</summary>
    private void AddFile(string domain, string language, string json)
        => assets.Add(new Asset(Encoding.UTF8.GetBytes(json), new AssetLocation(domain, "lang/" + language + ".json"), null));

    /// <summary>Loads English and <paramref name="language"/> with our shipped files and the files added so far, and selects the language.</summary>
    private void Load(string language)
    {
        var all = new List<IAsset>();
        foreach (string code in new[] { "en", language }.Distinct())
        {
            all.Add(new Asset(File.ReadAllBytes(Path.Combine(LangFileChecker.LangFolder, code + ".json")), new AssetLocation(Own, "lang/" + code + ".json"), null));
        }
        all.AddRange(assets);
        IAssetOrigin origin = GameStub.Make<IAssetOrigin>(("GetAssets", _ => all));
        IAssetManager manager = GameStub.Make<IAssetManager>(("get_Origins", _ => new List<IAssetOrigin> { origin }));
        Lang.AvailableLanguages.Clear();
        foreach (string code in new[] { "en", language }.Distinct())
        {
            var service = new TranslationService(code, GameStub.Make<ILogger>(), manager);
            service.Load();
            Lang.AvailableLanguages[code] = service;
        }
        Lang.ChangeLanguage(language);
    }

    // ---------- the game's words ----------

    [Fact]
    public void Game_TakesTheGamesWord_WhereItHasOne()
    {
        AddFile("game", "en", """{ "Pause game": "Pause game" }""");
        AddFile("game", "de", """{ "Pause game": "Wort des Spiels" }""");
        Load("de");
        Assert.Equal("Wort des Spiels", HandbookText.Game("Pause game", "pause-game"));
    }

    [Fact]
    public void Game_TakesOurText_WhereTheLanguageHasNone()
    {
        AddFile("game", "en", """{ "Close Handbook": "Close Handbook", "handbook-category-stack": "Blocks and Items" }""");
        Load("sr");
        Assert.Equal("Close Handbook", Lang.Get("Close Handbook")); // what 0.3.1 showed
        string shown = HandbookText.Game("Close Handbook", "close-handbook");
        Assert.Equal(Lang.Get(Own + ":close-handbook"), shown);
        Assert.NotEqual("Close Handbook", shown);
        Assert.Equal(Lang.Get(Own + ":tab-stack"), HandbookText.Tab("handbook-category-stack"));
        Assert.NotEqual("Blocks and Items", HandbookText.Tab("handbook-category-stack"));
    }

    [Theory]
    [InlineData("""{ "Close Handbook": "Shut it" }""", "Shut it")]
    [InlineData("{ }", "Close Handbook")] // no such key: ours, the same words
    public void Game_InEnglish(string gameFile, string expected)
    {
        AddFile("game", "en", gameFile);
        Load("en");
        Assert.Equal(expected, HandbookText.Game("Close Handbook", "close-handbook"));
    }

    /// <summary>Another mod may change the game's word, or ours, with a language file of its own.</summary>
    [Fact]
    public void Game_TakesAWordThatAnotherModOverrides()
    {
        AddFile("game", "de", """{ "Pause game": "Wort des Spiels" }""");
        AddFile("game", "de", """{ "Pause game": "Wort eines Mods" }""");
        AddFile(Own, "de", """{ "close-handbook": "Unser Wort, von einem Mod" }""");
        Load("de");
        Assert.Equal("Wort eines Mods", HandbookText.Game("Pause game", "pause-game"));
        Assert.Equal("Unser Wort, von einem Mod", HandbookText.Game("Close Handbook", "close-handbook"));
    }

    /// <summary>A tab of a page category we have no text for: the game's word, else its key.</summary>
    [Fact]
    public void Tab_OfAnotherCategory()
    {
        AddFile("game", "en", """{ "handbook-category-known": "Known" }""");
        Load("de");
        Assert.Equal("Known", HandbookText.Tab("handbook-category-known"));
        Assert.Equal("handbook-category-other", HandbookText.Tab("handbook-category-other"));
    }

    // ---------- the number of pages ----------

    [Theory]
    [InlineData(0, "0 pages")]
    [InlineData(1, "1 page")]
    [InlineData(2, "2 pages")]
    public void ResultCount_English(int count, string expected)
    {
        Load("en");
        Assert.Equal(expected, HandbookText.ResultCount(count));
    }

    [Theory]
    [InlineData(0, "result-count")]
    [InlineData(1, "result-count-one")]
    [InlineData(2, "result-count")]
    public void ResultCount_OtherLanguage(int count, string key)
    {
        Load("ru");
        Assert.Equal(Lang.Get(Own + ":" + key, count), HandbookText.ResultCount(count));
    }

    // ---------- places to wrap ----------

    private const string LongText = "command-verify-components-scanned";

    [Theory]
    [InlineData("zh-cn")]
    [InlineData("zh-tw")]
    public void LongChineseTexts_GetPlacesToWrap(string language)
    {
        Load(language);
        string text = Lang.Get(Own + ":" + LongText);
        Assert.Contains(text.Split(' '), run => run.Length > HandbookText.LongestRun);
        string shown = HandbookText.L(LongText);
        Assert.All(shown.Split(' '), run => Assert.True(run.Length <= HandbookText.LongestRun, run));
        Assert.Equal(text.Replace(" ", ""), shown.Replace(" ", ""));
    }

    [Theory]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("th")]
    [InlineData("en")]
    public void TextsOfOtherLanguages_StayAsTheyAre(string language)
    {
        // A long run of Chinese characters, which would be split if only the text were looked at.
        string run = new('\u4E00', 3 * HandbookText.LongestRun);
        AddFile(Own, language, "{ \"command-reload-done\": \"" + run + "\" }");
        Load(language);
        Assert.Equal(run, HandbookText.L("command-reload-done"));
        Assert.Equal(Lang.Get(Own + ":" + LongText), HandbookText.L(LongText));
    }

    [Theory]
    [InlineData("zh-cn")]
    [InlineData("zh-tw")]
    public void CommandsAndPaths_StayWholeInChinese(string language)
    {
        const string path = @"C:\Users\somebody\AppData\Roaming\VintagestoryData\ModData\evenbetterhandbook\comparepages.txt";
        Load(language);
        Assert.Contains(path, HandbookText.L("command-ebh-comparepages-done", 1000, 2, path), StringComparison.Ordinal);
        Assert.Contains(".ebh debug comparepages run", HandbookText.L("command-ebh-comparepages-idle"), StringComparison.Ordinal);
        Assert.Contains(".ebh debug comparepages cancel", HandbookText.L("command-ebh-comparepages-busy"), StringComparison.Ordinal);
        Assert.Contains("client-main.log", HandbookText.L("command-ebh-comparepages-failed", 1000, 2, path), StringComparison.Ordinal);
        Assert.Contains("item-hammer-copper", HandbookText.L("command-ebh-comparepages-unknown", "x"), StringComparison.Ordinal);
    }

    // ---------- labels of the public API (contract 3, as released in 0.3.1) ----------

    /// <summary>Without a text in the player's language: the lang key, not the English text (docs/API.md, custom categories).</summary>
    [Fact]
    public void CustomLabel_WithoutATranslation_IsTheKey()
    {
        AddFile("mymod", "en", """{ "alloys": "Alloys", "ores": "Ores" }""");
        AddFile("mymod", "de", """{ "ores": "Erze" }""");
        Load("de");
        Assert.Equal("mymod:alloys", HandbookSession.CustomLabel("@mymod:alloys", "custom:mymod:alloys"));
        Assert.Equal("mymod:nowhere", HandbookSession.CustomLabel("@mymod:nowhere", "custom:mymod:nowhere"));
        Assert.Equal("Erze", HandbookSession.CustomLabel("@mymod:ores", "custom:mymod:ores"));
        Assert.Equal("As given", HandbookSession.CustomLabel("As given", "custom:mymod:given"));
        Assert.Equal("custom:mymod:blank", HandbookSession.CustomLabel(" ", "custom:mymod:blank"));
    }

    /// <summary>Without a text in the player's language: the creative tab's code, not the English text (docs/API.md, GetCategories).</summary>
    [Fact]
    public void TabName_WithoutATranslation_IsTheCode()
    {
        AddFile("game", "en", """{ "tabname-flora": "Flora", "tabname-tools": "Tools" }""");
        AddFile("game", "bg", """{ "tabname-tools": "Other tools" }""");
        Load("bg");
        Assert.Equal("flora", HandbookSession.TabName("flora"));
        Assert.Equal("nowhere", HandbookSession.TabName("nowhere"));
        Assert.Equal("Other tools", HandbookSession.TabName("tools"));
    }
}
