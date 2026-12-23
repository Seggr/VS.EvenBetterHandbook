using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// One way to build a handbook page, for the page comparison (DES-0005): it always compares <see cref="FullListPageBuild"/> with the
/// build under test, and the pages must show the same.
/// <para>
/// Every build hands the page the FULL stack list; how it saves work happens below that (<see cref="PageBuilderPatches"/>, which the full
/// build switches off for its call). Never pass a short list to <c>ComposePage</c>: other
/// mods' patches keep what they first see (A Culinary Artillery caches its simmering recipes from it for the whole session).
/// </para>
/// </summary>
internal interface IHandbookPageBuild
{
    /// <summary>What the build is, for the report.</summary>
    string Name { get; }

    /// <summary>
    /// Lets <paramref name="page"/> add its elements to <paramref name="composer"/>, once, and returns what vanilla's page
    /// builder walked. Throws what the page throws. Main thread.
    /// </summary>
    PageBuildUse Compose(GuiHandbookPage page, GuiComposer composer, ElementBounds bounds, ItemStack[] allStacks, ActionConsumable<string> openPage);
}

/// <summary>What the player gets: the builder uses the page index where it can.</summary>
internal sealed class IndexedPageBuild : IHandbookPageBuild
{
    public string Name => PageBuilderPatches.Installed ? "page index" : "page index (off)";

    public PageBuildUse Compose(GuiHandbookPage page, GuiComposer composer, ElementBounds bounds, ItemStack[] allStacks, ActionConsumable<string> openPage)
    {
        PageBuilderPatches.Forget();
        page.ComposePage(composer, bounds, allStacks, openPage);
        return PageBuilderPatches.Last ?? new PageBuildUse(allStacks.Length, PageFullListReason.Unavailable);
    }
}

/// <summary>Vanilla's own way: every section walks every handbook stack, "Created by" every grid recipe.</summary>
internal sealed class FullListPageBuild : IHandbookPageBuild
{
    public string Name => "full list";

    public PageBuildUse Compose(GuiHandbookPage page, GuiComposer composer, ElementBounds bounds, ItemStack[] allStacks, ActionConsumable<string> openPage)
    {
        PageBuilderPatches.Forget();
        PageBuilderPatches.WithFullLists(() => page.ComposePage(composer, bounds, allStacks, openPage));
        return PageBuilderPatches.Last ?? new PageBuildUse(allStacks.Length, PageFullListReason.SwitchedOff);
    }
}
