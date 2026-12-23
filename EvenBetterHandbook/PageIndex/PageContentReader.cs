using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Vanilla;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// Builds a handbook page into a throwaway composer and describes its components as text (<see cref="PageContent"/>). The composer is
/// never composed: the components exist as soon as the page added them, so no layout or texture of the page is paid for. The composer,
/// and with it every component the page made, is disposed before <see cref="Read"/> returns. Main thread.
/// <para>
/// Left out, because the game changes or draws it at random without the page being another: which meal a meal component shows (it stands for
/// its recipe), attributes the game ignores when it compares stacks, and the sizes of stacks shown without a size.
/// </para>
/// </summary>
internal sealed class PageContentReader
{
    /// <summary>Longest attribute text kept readable; longer ones end in their hash.</summary>
    private const int MaxAttributeText = 160;

    // Private in 1.22.7. Null when a game update renamed them: the member is then described as "?" on both sides.
    private static readonly FieldInfo? StackSlot = AccessTools.Field(typeof(ItemstackTextComponent), "slot");
    private static readonly FieldInfo? MealRecipe = AccessTools.Field(typeof(MealstackTextComponent), "recipe");
    private static readonly FieldInfo? MealIsPie = AccessTools.Field(typeof(MealstackTextComponent), "isPie");
    private static readonly FieldInfo? MealSlots = AccessTools.Field(typeof(MealstackTextComponent), "slots");
    private static readonly FieldInfo? MealIngredient = AccessTools.Field(typeof(MealstackTextComponent), "ingredient");
    private static readonly FieldInfo? Hotkey = AccessTools.Field(typeof(HotkeyComponent), "hotkey");
    private static readonly FieldInfo? IconName = AccessTools.Field(typeof(IconComponent), "iconName");
    private static readonly FieldInfo? IconPath = AccessTools.Field(typeof(IconComponent), "iconPath");
    private static readonly FieldInfo? LinkHandler = AccessTools.Field(typeof(LinkTextComponent), "onLinkClicked");

    private readonly ICoreClientAPI capi;
    private readonly PageSectionProbe probe;
    private readonly ActionConsumable<string> openPage;
    private string? linkTarget;

    public PageContentReader(ICoreClientAPI capi, PageSectionProbe probe)
    {
        this.capi = capi;
        this.probe = probe;
        openPage = code =>
        {
            linkTarget = code;
            return true;
        };
    }

    /// <summary>
    /// The content of <paramref name="page"/> built by <paramref name="build"/> and what that took. The page must be a copy nobody shows.
    /// What the page throws is its content (<see cref="PageContent.Error"/>), not an exception of this method.
    /// </summary>
    public (PageContent Content, PageSideCost Cost) Read(IHandbookPageBuild build, GuiHandbookPage page, ItemStack[] allStacks)
    {
        GuiComposer composer = capi.Gui.CreateCompo(PageOpenTimings.IgnoredComposer, ElementBounds.Fixed(0, 0, 500, 500));
        try
        {
            var use = new PageBuildUse(allStacks.Length, PageFullListReason.Failed);
            string? error = null;
            ElementBounds bounds = ElementBounds.Fixed(0, 0, 500, 500);
            probe.Begin();
            long started = Stopwatch.GetTimestamp();
            try
            {
                use = build.Compose(page, composer, bounds, allStacks, openPage);
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message + At(ex);
            }
            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var cost = new PageSideCost(ms, use.Stacks, probe.End())
            {
                StackReason = use.StackReason, Recipes = use.Recipes, RecipeReason = use.RecipeReason, FullSections = use.FullSections,
            };
            if (error is not null)
            {
                return (PageContent.Failed(error), cost);
            }
            var element = composer.GetElement("richtext") as GuiElementRichtext ?? composer.LastAddedElement as GuiElementRichtext;
            List<PageComponent> components = (element?.Components ?? []).Where(c => c is not null).Select(Describe).ToList();
            return (new PageContent(components), cost);
        }
        finally
        {
            try
            {
                composer.Dispose();
            }
            finally
            {
                // The game recomposes every listed composer when the GUI scale changes.
                (capi.World as ClientMain)?.GuiComposers.Composers.Remove(PageOpenTimings.IgnoredComposer);
            }
        }
    }

    /// <summary>The method that threw, without files and lines.</summary>
    private static string At(Exception ex)
        => ex.TargetSite is { } method ? " (in " + method.DeclaringType?.Name + "." + method.Name + ")" : "";

    private PageComponent Describe(RichTextComponentBase component)
    {
        string kind;
        string text = "";
        IReadOnlyList<string> parts = [];
        // Link, hotkey and clear-float derive from the plain text component: most derived first.
        switch (component)
        {
            case LinkTextComponent c:
                kind = "link";
                text = c.DisplayText + " to " + Target(c) + Font(c.Font);
                break;
            case HotkeyComponent c:
                kind = "hotkey";
                text = c.DisplayText + " of " + ((Hotkey?.GetValue(c) as HotKey)?.Code ?? "?") + Font(c.Font);
                break;
            case ClearFloatTextComponent:
                kind = "clear";
                break;
            case RichTextComponent c:
                kind = "text";
                text = c.DisplayText + Font(c.Font);
                break;
            case IconComponent c:
                kind = "icon";
                text = (IconName?.GetValue(c) as string ?? "?") + " " + (IconPath?.GetValue(c) as string ?? "");
                break;
            case SlideshowItemstackTextComponent c:
                kind = "stacks";
                text = c.ExtraTooltipText ?? "";
                parts = (c.Itemstacks ?? []).Select(s => Stack(s, c.ShowStackSize)).ToList();
                break;
            case SlideshowGridRecipeTextComponent c:
                kind = "grid";
                parts = (c.GridRecipesAndUnnamedIngredients ?? []).Select(Grid).ToList();
                break;
            case ItemstackTextComponent c:
                kind = "stack";
                parts = [Stack((StackSlot?.GetValue(c) as ItemSlot)?.Itemstack, c.ShowStacksize)];
                break;
            case MealstackTextComponent c:
                kind = "meal";
                text = ((MealRecipe?.GetValue(c) as CookingRecipe)?.Code ?? "?") + (MealIsPie?.GetValue(c) is true ? " pie" : "")
                    + " slots " + (MealSlots?.GetValue(c)?.ToString() ?? "?") + " with " + Stack(MealIngredient?.GetValue(c) as ItemStack, false);
                break;
            default:
                kind = component.GetType().FullName ?? component.GetType().Name;
                break;
        }
        return new PageComponent(probe.SectionOf(component), kind, text + Layout(component), parts);
    }

    /// <summary>
    /// Where a link leads. One without an address only its click handler knows: it is called only when it is vanilla's sub-heading closure
    /// around our own <see cref="openPage"/>, which writes the page code down; any other handler could do anything.
    /// </summary>
    private string Target(LinkTextComponent component)
    {
        if (component.Href is not null)
        {
            return component.Href;
        }
        if (LinkHandler?.GetValue(component) is not Action<LinkTextComponent> handler)
        {
            return "?";
        }
        if (handler.GetInvocationList().Length != 1 || handler.Target is not { } target || handler.Method.DeclaringType is not { } closure
            || closure.DeclaringType != typeof(CollectibleBehaviorHandbookTextAndExtraInfo)
            || !handler.Method.Name.StartsWith("<AddSubHeading>", StringComparison.Ordinal)
            || !closure.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Any(f => f.FieldType == typeof(ActionConsumable<string>) && ReferenceEquals(f.GetValue(target), openPage)))
        {
            return "handler " + handler.Method.DeclaringType?.FullName + "." + handler.Method.Name;
        }
        linkTarget = null;
        handler(component);
        return "page " + (linkTarget ?? "?");
    }

    private static string Font(CairoFont? font) => font is null
        ? ""
        : string.Create(CultureInfo.InvariantCulture, $" [{font.Fontname} {font.UnscaledFontsize:0.#} {font.FontWeight}]");

    private static string Layout(RichTextComponentBase c)
        => (c.Float == EnumFloat.Inline ? "" : " " + c.Float)
            + (c.PaddingLeft == 0 && c.PaddingRight == 0 && c.UnscaledMarginTop == 0
                ? ""
                : string.Create(CultureInfo.InvariantCulture, $" pad {c.PaddingLeft:0.#}/{c.PaddingRight:0.#}/{c.UnscaledMarginTop:0.#}"));

    /// <summary>
    /// A recipe as the slideshow shows it. Ingredients are read one by one: <c>ResolvedItemStack</c> returns a stack recipes share and
    /// rewrites its attributes.
    /// </summary>
    private static string Grid(GridRecipeAndUnnamedIngredients? shown)
    {
        if (shown?.Recipe is not { } recipe)
        {
            return "none";
        }
        var cells = new List<string>();
        CraftingRecipeIngredient?[] ingredients = recipe.ResolvedIngredients ?? [];
        for (int i = 0; i < ingredients.Length; i++)
        {
            if (ingredients[i] is not { } ingredient)
            {
                continue;
            }
            // The slideshow writes the ingredient's amount into these stacks while it shows them, so their size says nothing.
            string cell = shown.UnnamedIngredients is { } unnamed && unnamed.TryGetValue(i, out ItemStack[]? stacks)
                ? "any of " + string.Join("|", stacks.Select(s => Stack(s, false)))
                : Stack(ingredient.ResolvedItemStack, false);
            cells.Add(Number(i) + ":" + Number(ingredient.Quantity) + "x" + cell);
        }
        return (recipe.Name?.ToString() ?? "?") + " " + Number(recipe.Width) + "x" + Number(recipe.Height) + (recipe.RequiresTrait is { } trait ? " trait " + trait : "")
            + " {" + string.Join(" ", cells) + "} gives " + Stack(recipe.Output?.ResolvedItemStack, true);
    }

    private static string Stack(ItemStack? stack, bool withSize)
    {
        if (stack?.Collectible is not { } collectible)
        {
            return "none";
        }
        return (stack.Class == EnumItemClass.Block ? "block " : "item ") + (collectible.Code?.ToString() ?? "?") + Attributes(stack.Attributes)
            + (withSize ? " x" + Number(stack.StackSize) : "");
    }

    private static string Attributes(ITreeAttribute? attributes)
    {
        if (attributes is null || attributes.Count == 0)
        {
            return "";
        }
        string[] ignored = GlobalConstants.IgnoredStackAttributes ?? [];
        string text = string.Join(",", attributes.Where(p => !ignored.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key + "=" + p.Value?.ToJsonToken()));
        if (text.Length == 0)
        {
            return "";
        }
        return "[" + (text.Length <= MaxAttributeText ? text : text[..MaxAttributeText] + ".. #" + HandbookFingerprint.ToHex(HandbookFingerprint.Of(text))) + "]";
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
