using System;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Vintagestory.API.Config;

namespace EvenBetterHandbook;

/// <summary>EvenBetterHandbook's UI strings (<c>assets/evenbetterhandbook/lang/*.json</c>) and the status line text.</summary>
internal static class HandbookText
{
    public const string Domain = "evenbetterhandbook";

    /// <summary>The localized string of <c>evenbetterhandbook:{key}</c>, formatted with <paramref name="args"/>.</summary>
    public static string L(string key, params object[] args) => Wrappable(Lang.Get(Domain + ":" + key, args));

    /// <summary>
    /// The game's own word for <paramref name="gameKey"/>, or EvenBetterHandbook's (<paramref name="key"/>) where the game's file for the
    /// language has none (1.22.7: nearly all of these words in <c>sr</c>, some in <c>bg fi lt nl pt-pt</c>); <c>Lang.Get</c> alone would
    /// show English there.
    /// </summary>
    public static string Game(string gameKey, string key) => Lang.HasTranslation(gameKey, false, false) ? Lang.Get(gameKey) : L(key);

    /// <summary>The name of a category tab (<see cref="HandbookTab.LangKey"/>).</summary>
    public static string Tab(string langKey) => langKey switch
    {
        "handbook-category-tutorials" => Game(langKey, "tab-tutorials"),
        "handbook-category-everything" => Game(langKey, "tab-everything"),
        "handbook-category-guide" => Game(langKey, "tab-guide"),
        "handbook-category-stack" => Game(langKey, "tab-stack"),
        _ => Lang.Get(langKey),
    };

    /// <summary>The number of pages found. Only 1 has a wording of its own: the other text is written to fit every other number.</summary>
    public static string ResultCount(int count) => count == 1 ? L("result-count-one") : L("result-count", count);

    /// <summary>The longest run without a space (characters) that fits the chat (700 at size 17) and a handbook page (500 at size 16).</summary>
    internal const int LongestRun = 24;

    /// <summary>
    /// Chinese has no spaces, and the game (1.22.7 <c>TextDrawUtil.Lineize</c>) loses characters when it has to cut a run that is wider than
    /// the line: such runs get spaces. Not needed for Japanese and Korean (the game breaks them anywhere); Thai has them in its file.
    /// </summary>
    private static string Wrappable(string text)
        => Lang.CurrentLocale?.StartsWith("zh-", StringComparison.Ordinal) == true ? HandbookTextFit.BreakLongRuns(text, LongestRun) : text;

    /// <summary>The status line for <paramref name="kind"/>.</summary>
    public static string Status(HandbookBuildStatusKind kind, HandbookBuildPlan plan, HandbookSearchStatus status) => kind switch
    {
        HandbookBuildStatusKind.Loading => L("status-loading"),
        HandbookBuildStatusKind.IndexingNames => L("status-indexing-names", status.IndexedCount),
        HandbookBuildStatusKind.IndexingRecipes => L("status-indexing-recipes", plan.Done, plan.Total),
        HandbookBuildStatusKind.IndexingPages => plan.Stage == HandbookBuildStage.ItemPages
            ? L("status-indexing-pages", plan.Done, plan.Total)
            : L("status-finishing"),
        HandbookBuildStatusKind.AddingModPages => L("status-mod-pages"),
        HandbookBuildStatusKind.Ready => L("status-ready"),
        HandbookBuildStatusKind.Incomplete => L("status-incomplete"),
        HandbookBuildStatusKind.Components => plan.ComponentsTotal > 0
            ? L("status-indexing-components", plan.ComponentsDone, plan.ComponentsTotal)
            : L("status-components"),
        HandbookBuildStatusKind.Cached => plan.Stage == HandbookBuildStage.ItemPages && plan.Total > 0
            ? L("status-cached-pages", plan.Done, plan.Total)
            : L("status-cached"),
        _ => L("status-failed"),
    };
}
