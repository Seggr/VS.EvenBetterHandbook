using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What the index needs of one grid recipe (pure).</summary>
/// <param name="Output">The <see cref="PageKey"/> of its output; null: it has none, or it is not shown under "Created by".</param>
/// <param name="Returned">The keys of what its ingredients leave behind (null: nothing).</param>
/// <param name="Ingredients">The numbers of its wildcard and tag ingredients (<see cref="PageIngredients"/>;
/// <see cref="PageRecipes.UnknownIngredient"/>: one whose matches are not known; null: none).</param>
/// <param name="Grouped">Whether its output, or something it returns, has a page that stands for a group of items (OverhaulLib): the recipe
/// may then show on the page of any other grouped item.</param>
/// <param name="Anywhere">Whether it may show on any page: a kind of recipe nobody reviewed.</param>
internal readonly record struct PageRecipe(string? Output, IReadOnlyList<string>? Returned, int[]? Ingredients, bool Grouped = false,
    bool Anywhere = false);

/// <summary>
/// The grid recipes by what they make and by what they give back (pure, read-only once made). A recipe is its position in the game's list,
/// so this is only valid for exactly the list it was made from.
/// </summary>
internal sealed class PageRecipes
{
    /// <summary>The number of an ingredient whose matches are not known: a page that shows its recipe needs the full stack list.</summary>
    public const int UnknownIngredient = -1;

    private readonly Dictionary<string, int[]> byKey;
    private readonly int[]?[] ingredients;
    private readonly int[] grouped;
    private readonly int[] anywhere;

    private PageRecipes(Dictionary<string, int[]> byKey, int[]?[] ingredients, int[] grouped, int[] anywhere)
    {
        this.anywhere = anywhere;
        this.byKey = byKey;
        this.ingredients = ingredients;
        this.grouped = grouped;
    }

    /// <summary>No recipes.</summary>
    public static PageRecipes Empty { get; } = Build(Array.Empty<PageRecipe>());

    /// <summary>The number of recipes in the list it was made from.</summary>
    public int Count => ingredients.Length;

    /// <summary>The number of items and blocks some recipe makes or gives back.</summary>
    public int Keys => byKey.Count;

    /// <summary>Sorts <paramref name="recipes"/>, given in the order of the game's list.</summary>
    public static PageRecipes Build(IReadOnlyList<PageRecipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        var lists = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var ingredients = new int[]?[recipes.Count];
        var grouped = new List<int>();
        var anywhere = new List<int>();
        void Add(string key, int position)
        {
            if (!lists.TryGetValue(key, out List<int>? list))
            {
                lists[key] = list = new List<int>(2);
            }
            // One recipe can make an item and give it back too.
            if (list.Count == 0 || list[^1] != position)
            {
                list.Add(position);
            }
        }
        for (int i = 0; i < recipes.Count; i++)
        {
            PageRecipe recipe = recipes[i];
            if (recipe.Output is not null)
            {
                Add(recipe.Output, i);
            }
            if (recipe.Returned is { } returned)
            {
                foreach (string key in returned)
                {
                    Add(key, i);
                }
            }
            ingredients[i] = recipe.Ingredients is { Length: > 0 } used ? used : null;
            if (recipe.Grouped)
            {
                grouped.Add(i);
            }
            if (recipe.Anywhere)
            {
                anywhere.Add(i);
            }
        }
        var byKey = new Dictionary<string, int[]>(lists.Count, StringComparer.Ordinal);
        foreach ((string key, List<int> list) in lists)
        {
            byKey[key] = list.ToArray();
        }
        return new PageRecipes(byKey, ingredients, grouped.ToArray(), anywhere.ToArray());
    }

    /// <summary>
    /// The positions (ascending: the game's order) of every recipe that can show under "Created by" on the page of <paramref name="key"/>.
    /// With <paramref name="groupedPage"/> the page stands for a group of items, and every grouped recipe can show on it.
    /// </summary>
    public int[] For(string key, bool groupedPage = false)
    {
        int[] own = byKey.TryGetValue(key, out int[]? found) ? found : Array.Empty<int>();
        int[] more = groupedPage ? grouped : Array.Empty<int>();
        if (more.Length == 0 && anywhere.Length == 0)
        {
            return own;
        }
        var all = new SortedSet<int>(own);
        all.UnionWith(more);
        all.UnionWith(anywhere);
        var result = new int[all.Count];
        all.CopyTo(result);
        return result;
    }

    /// <summary>The wildcard and tag ingredients of the recipe at <paramref name="position"/>, or null.</summary>
    public int[]? IngredientsOf(int position) => ingredients[position];
}
