namespace EvenBetterHandbook.Search;

/// <summary>
/// What the game side knows about one handbook page, for <see cref="HandbookModCategories.ResolveDomain"/> (which turns it into the
/// page's domain). Every field is optional; the defaults describe a plain page of the game's own type with no stack, asset or page code.
/// </summary>
/// <param name="IsItemStackPage">The page is a <c>GuiHandbookItemStackPage</c> (vanilla's item page, its stand-in, or a subclass).</param>
/// <param name="StackDomain">The domain of the collectible code of the stack the page shows, or null when it shows none.</param>
/// <param name="AssemblyModId">The id of the mod whose assembly holds the page's type, or null for the game's and EvenBetterHandbook's
/// own types (and when the assembly map could not be made).</param>
/// <param name="AssetDomain">The domain of the <c>config/handbook</c> asset a text page was loaded from, or null.</param>
/// <param name="PageCode">The page's code (<c>GuiHandbookPage.PageCode</c>), or null.</param>
/// <param name="IsMealPage">The page is a meal / pie recipe page (<c>GuiHandbookMealRecipePage</c>).</param>
/// <param name="MealRecipeCode">A meal page's recipe code, or null.</param>
/// <param name="MealCooksIntoDomain">The domain of a meal page's recipe's <c>CooksInto</c> stack, or null.</param>
/// <param name="IsCommandPage">The page is a command page (<c>GuiHandbookCommandPage</c>).</param>
public readonly record struct HandbookPageDomainFacts(
    bool IsItemStackPage = false,
    string? StackDomain = null,
    string? AssemblyModId = null,
    string? AssetDomain = null,
    string? PageCode = null,
    bool IsMealPage = false,
    string? MealRecipeCode = null,
    string? MealCooksIntoDomain = null,
    bool IsCommandPage = false);
