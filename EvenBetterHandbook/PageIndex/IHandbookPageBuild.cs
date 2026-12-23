using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// One way to build a handbook page, for the page comparison (DES-0005): it always compares <see cref="FullListPageBuild"/> with the
/// build under test, and the pages must show the same.
/// <para>
/// Every build hands the page the FULL stack list; how it saves work happens below that (from step 3 on: EvenBetterHandbook's prefix on
/// <c>GetHandbookInfo</c>, which the full build has to switch off for its call). Never pass a short list to <c>ComposePage</c>: other
/// mods' patches keep what they first see (A Culinary Artillery caches its simmering recipes from it for the whole session).
/// </para>
/// </summary>
internal interface IHandbookPageBuild
{
    /// <summary>What the build is, for the report.</summary>
    string Name { get; }

    /// <summary>
    /// Lets <paramref name="page"/> add its elements to <paramref name="composer"/>, once, and returns how many stacks vanilla's page
    /// builder walked. Throws what the page throws. Main thread.
    /// </summary>
    int Compose(GuiHandbookPage page, GuiComposer composer, ElementBounds bounds, ItemStack[] allStacks, ActionConsumable<string> openPage);
}

/// <summary>Vanilla's own way: every section walks every handbook stack.</summary>
internal sealed class FullListPageBuild : IHandbookPageBuild
{
    public string Name => "full list";

    public int Compose(GuiHandbookPage page, GuiComposer composer, ElementBounds bounds, ItemStack[] allStacks, ActionConsumable<string> openPage)
    {
        page.ComposePage(composer, bounds, allStacks, openPage);
        return allStacks.Length;
    }
}
