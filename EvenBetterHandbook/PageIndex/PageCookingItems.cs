using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// Which items may fit the ingredients of a meal or pie recipe (DES-0005 section 9). The game's test (<c>GetMatchingStack</c>, VS 1.22.7) takes
/// a stack whose code fits a wildcard, or one of the same item as an exact or cooked stack; so asking by item gives every stack that fits
/// and some that do not, and the page still asks each. The recipe is read at every page: nothing about it is kept. Main thread once made.
/// </summary>
internal sealed class PageCookingItems
{
    private readonly PageIndexModel model;
    private readonly CollectibleObject[] items;
    private readonly HandbookPrefixIndex<int> byPath;
    private readonly int[] always;
    private readonly Dictionary<string, int[]> wildcards = new(StringComparer.Ordinal);

    /// <param name="model">The model the item numbers are from.</param>
    /// <param name="items">Its items.</param>
    /// <param name="unreviewedEquality">The keys of what compares stacks with code nobody reviewed: it may fit anything.</param>
    public PageCookingItems(PageIndexModel model, CollectibleObject[] items, IReadOnlySet<string> unreviewedEquality)
    {
        this.model = model;
        this.items = items;
        byPath = new HandbookPrefixIndex<int>(items.Select((item, i) => (item.Code.Path, i)));
        always = Enumerable.Range(0, items.Length).Where(i => unreviewedEquality.Contains(PageIndexBuild.KeyOf(items[i]))).ToArray();
    }

    /// <summary>One entry per item of the model: whether it may fit. Null: the recipe is not one the game's page can show.</summary>
    public bool[]? ItemsOf(CookingRecipe? recipe)
    {
        if (recipe?.Ingredients is not { } ingredients)
        {
            return null;
        }
        var wanted = new bool[items.Length];
        foreach (int item in always)
        {
            wanted[item] = true;
        }
        foreach (CookingRecipeIngredient? ingredient in ingredients)
        {
            foreach (CookingRecipeStack? valid in ingredient?.ValidStacks ?? Array.Empty<CookingRecipeStack>())
            {
                if (valid?.Code is not { } code)
                {
                    return null;
                }
                if (code.Path.Contains('*'))
                {
                    foreach (int item in Fitting(code))
                    {
                        wanted[item] = true;
                    }
                }
                foreach (string key in PageIndexBuild.KeysOf(valid).Concat(PageIndexBuild.KeysOf(valid.CookedStack)))
                {
                    if (model.NumberOf(key) is >= 0 and int item)
                    {
                        wanted[item] = true;
                    }
                }
            }
        }
        return wanted;
    }

    /// <summary>
    /// The recipes of <paramref name="all"/> that may take <paramref name="stack"/>, in their order: every recipe with an ingredient that takes
    /// its item. The game compares the whole stack with each of the hundreds of fillings of a pie. The item must compare its stacks with code
    /// that was reviewed.
    /// </summary>
    public static CookingRecipe[] MayTake(CookingRecipe[] all, ItemStack stack)
    {
        bool Same(ItemStack? other) => other is not null && other.Id == stack.Id && other.Class == stack.Class;
        // What the game's test throws for is left to it.
        return Array.FindAll(all, r => r?.Ingredients is null || Array.Exists(r.Ingredients, i => i?.ValidStacks is null
            || Array.Exists(i.ValidStacks, v => v?.Code is null || Same(v.CookedStack?.ResolvedItemstack)
                || (v.Code.Path.Contains('*') ? stack.Collectible.WildCardMatch(v.Code) : Same(v.ResolvedItemstack)))));
    }

    /// <summary>The items a wildcard takes, by the game's own test; blocks and items alike, as there.</summary>
    private int[] Fitting(AssetLocation wildcard)
    {
        string code = wildcard.ToString();
        if (!wildcards.TryGetValue(code, out int[]? fitting))
        {
            wildcards[code] = fitting = byPath.WithPrefix(HandbookPrefixIndex<int>.LiteralPrefix(wildcard.Path))
                .Where(i => items[i].WildCardMatch(wildcard)).ToArray();
        }
        return fitting;
    }
}
