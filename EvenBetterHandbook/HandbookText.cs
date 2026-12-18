using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Vintagestory.API.Config;

namespace EvenBetterHandbook;

/// <summary>EvenBetterHandbook's UI strings (<c>assets/evenbetterhandbook/lang/*.json</c>) and the status line text.</summary>
internal static class HandbookText
{
    public const string Domain = "evenbetterhandbook";

    /// <summary>The localized string of <c>evenbetterhandbook:{key}</c>, formatted with <paramref name="args"/>.</summary>
    public static string L(string key, params object[] args) => Lang.Get(Domain + ":" + key, args);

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
