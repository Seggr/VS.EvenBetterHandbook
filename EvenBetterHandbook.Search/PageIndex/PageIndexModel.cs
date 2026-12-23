using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.PageIndex;

/// <summary>Why a page gets the full stack list, or "Created by" all recipes.</summary>
internal enum PageFullListReason
{
    /// <summary>It does not: the short list is enough.</summary>
    None = 0,

    /// <summary>The index is not there yet.</summary>
    NotReady,

    /// <summary>The index failed or is switched off.</summary>
    Unavailable,

    /// <summary>The caller's list is not the one the index was made for.</summary>
    OtherList,

    /// <summary>The page's stack is no handbook stack.</summary>
    NotListed,

    /// <summary>The page's item compares stacks with code of its own that nobody reviewed.</summary>
    UnreviewedEquality,

    /// <summary>What the page's item is could not be read.</summary>
    UnknownRole,

    /// <summary>The page's block tests every stack itself (troughs, animal traps, plant containers).</summary>
    AsksEveryStack,

    /// <summary>What the page's metal bit smelts into is not known, so neither is what its alloy is made from.</summary>
    UnknownSmelting,

    /// <summary>A recipe the page shows has an ingredient whose matches are not known.</summary>
    UnknownIngredient,

    /// <summary>Another mod rewrote how "Created by" picks recipes, in a way nobody reviewed.</summary>
    UnreviewedRecipePatch,

    /// <summary>The page's item adds to its page with code of its own that nobody reviewed.</summary>
    CustomContent,

    /// <summary>Another mod patched the page builder in a way nobody reviewed.</summary>
    UnreviewedPagePatch,

    /// <summary>Asked for: the page comparison's side with the full lists.</summary>
    SwitchedOff,

    /// <summary>Choosing the stacks failed.</summary>
    Failed,
}

/// <summary>The stacks one page needs (pure).</summary>
/// <param name="Reason">Why it needs all of them, or <see cref="PageFullListReason.None"/>: <paramref name="Positions"/> are enough.</param>
/// <param name="Positions">Their positions in the handbook's stack list, ascending; empty with a reason.</param>
internal sealed record PageSelection(PageFullListReason Reason, int[] Positions)
{
    public static PageSelection Full(PageFullListReason reason) => new(reason, Array.Empty<int>());
}

/// <summary>One item or block with handbook stacks.</summary>
/// <param name="Key">Its <see cref="PageKey"/>.</param>
/// <param name="Facts">What is known about it.</param>
/// <param name="Grouped">Whether its pages stand for a group of items (OverhaulLib; asked at every load, never saved).</param>
/// <param name="Always">Whether every page needs it for a reason that only holds in this session.</param>
internal readonly record struct PageItem(string Key, PageFacts Facts, bool Grouped = false, bool Always = false);

/// <summary>A knapping or clay forming recipe.</summary>
/// <param name="Output">The key of what it makes.</param>
/// <param name="Exact">The key of its ingredient when that is one item, else null.</param>
/// <param name="Ingredient">Else the ingredient's number, or <see cref="PageRecipes.UnknownIngredient"/>.</param>
internal readonly record struct PageFormingRecipe(string Output, string? Exact, int Ingredient);

/// <summary>An alloy.</summary>
/// <param name="Output">The key of what it makes.</param>
/// <param name="Ingredients">The keys of what goes in.</param>
internal sealed record PageAlloy(string Output, IReadOnlyList<string> Ingredients);

/// <summary>Everything a <see cref="PageIndexModel"/> is made from.</summary>
internal sealed class PageIndexInput
{
    /// <summary>For every handbook stack, in the handbook's order, the number of its item in <see cref="Items"/> (-1: none).</summary>
    public required IReadOnlyList<int> Stacks { get; init; }

    public required IReadOnlyList<PageItem> Items { get; init; }

    public PageRecipes Recipes { get; init; } = PageRecipes.Empty;

    /// <summary>For every ingredient number the numbers of the items that fit; null: not known.</summary>
    public IReadOnlyList<int[]?> IngredientMatches { get; init; } = Array.Empty<int[]?>();

    public IReadOnlyList<PageFormingRecipe> Forming { get; init; } = Array.Empty<PageFormingRecipe>();

    /// <summary>The keys of what smithing recipes make.</summary>
    public IReadOnlyCollection<string> Smithed { get; init; } = Array.Empty<string>();

    public IReadOnlyList<PageAlloy> Alloys { get; init; } = Array.Empty<PageAlloy>();

    /// <summary>The metal (variant <c>metal</c>) of every ingot of the game, by key.</summary>
    public IReadOnlyDictionary<string, string> IngotMetals { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The keys of everything in the game (handbook stack or not) that compares stacks with code nobody reviewed: what makes one of these
    /// may show on any page. Recipes that do are <see cref="PageRecipe.Anywhere"/>.
    /// </summary>
    public IReadOnlySet<string> UnreviewedEquality { get; init; } = new HashSet<string>();
}

/// <summary>
/// Knows which handbook stacks matter for the page of an item (pure, read-only once made, safe from any thread; DES-0005 section 3). The rule
/// behind every line: a stack too many costs time, a missing one loses content, so every doubt adds stacks or asks for the full list.
/// </summary>
internal sealed class PageIndexModel
{
    private readonly int[] stacks;
    private readonly PageItem[] items;
    private readonly IReadOnlyList<int[]?> matches;
    private readonly HashSet<string> smithed;
    private readonly Dictionary<string, int> numbers;
    private readonly int[]?[] producers;
    private readonly int[] always;
    private readonly Dictionary<string, int[]> smeltedInto;
    private readonly Dictionary<string, int[]> smeltedMetal;
    private readonly Dictionary<string, List<PageAlloy>> alloys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<PageFormingRecipe>> forming = new(StringComparer.Ordinal);
    private readonly List<PageFormingRecipe> formingAnywhere = new();
    private readonly bool smithedAnywhere;
    private readonly bool alloysUnknown;

    public PageIndexModel(PageIndexInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        stacks = input.Stacks.ToArray();
        items = input.Items.ToArray();
        Recipes = input.Recipes;
        matches = input.IngredientMatches;
        smithed = new HashSet<string>(input.Smithed, StringComparer.Ordinal);
        numbers = new Dictionary<string, int>(items.Length, StringComparer.Ordinal);
        for (int i = 0; i < items.Length; i++)
        {
            numbers.TryAdd(items[i].Key, i);
        }

        var made = new List<int>?[items.Length];
        var into = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var metals = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < items.Length; i++)
        {
            foreach (PageOutput output in items[i].Facts.Outputs)
            {
                if (numbers.TryGetValue(output.Target, out int target))
                {
                    AddOnce(made[target] ??= new List<int>(2), i);
                }
                if (output.Relation == PageRelation.Smelted)
                {
                    AddOnce(ListOf(into, output.Target), i);
                    if (input.IngotMetals.TryGetValue(output.Target, out string? metal))
                    {
                        AddOnce(ListOf(metals, metal), i);
                    }
                }
            }
        }
        producers = Array.ConvertAll(made, list => list?.ToArray());
        smeltedInto = Freeze(into);
        smeltedMetal = Freeze(metals);
        IReadOnlySet<string> unreviewed = input.UnreviewedEquality;
        foreach (PageAlloy alloy in input.Alloys)
        {
            ListOf(alloys, alloy.Output).Add(alloy);
            alloysUnknown |= unreviewed.Contains(alloy.Output) || alloy.Ingredients.Any(unreviewed.Contains);
        }
        foreach (PageFormingRecipe recipe in input.Forming)
        {
            (unreviewed.Contains(recipe.Output) ? formingAnywhere : ListOf(forming, recipe.Output)).Add(recipe);
        }
        smithedAnywhere = smithed.Overlaps(unreviewed);

        // The builder uses fuels only for the highest temperature, so one of the hottest is enough: the first in the handbook's order.
        int hottest = -1;
        foreach (int item in stacks)
        {
            if (item >= 0 && items[item].Facts.BurnTemperature > (hottest < 0 ? 0 : items[hottest].Facts.BurnTemperature))
            {
                hottest = item;
            }
        }
        var everywhere = new List<int>();
        for (int i = 0; i < items.Length; i++)
        {
            PageFacts facts = items[i].Facts;
            if (i == hottest || items[i].Always || (facts.Traits & PageTraits.Always) != 0 || (facts.Unknown & PageUnknown.OnEveryPage) != 0
                || (unreviewed.Count > 0 && facts.Outputs.Any(o => unreviewed.Contains(o.Target))))
            {
                everywhere.Add(i);
            }
        }
        always = everywhere.ToArray();
        AlwaysStacks = CountStacks(i => Array.BinarySearch(always, i) >= 0);
        UnknownStacks = CountStacks(i => (items[i].Facts.Unknown & PageUnknown.OnEveryPage) != 0);
    }

    /// <summary>The number of handbook stacks.</summary>
    public int StackCount => stacks.Length;

    /// <summary>The number of different items and blocks among them.</summary>
    public int ItemCount => items.Length;

    /// <summary>How many stacks every page gets.</summary>
    public int AlwaysStacks { get; }

    /// <summary>How many of <see cref="AlwaysStacks"/> are there because something about them is not known.</summary>
    public int UnknownStacks { get; }

    /// <summary>The recipes it was made with.</summary>
    public PageRecipes Recipes { get; }

    /// <summary>The number of the item <paramref name="key"/>, or -1 when it has no handbook stack.</summary>
    public int NumberOf(string? key) => key is not null && numbers.TryGetValue(key, out int number) ? number : -1;

    /// <summary>How many stacks belong to the items <paramref name="wanted"/> accepts.</summary>
    public int CountStacks(Func<int, bool> wanted) => stacks.Count(item => item >= 0 && wanted(item));

    /// <summary>The positions of the recipes the page of item <paramref name="number"/> can show under "Created by", ascending.</summary>
    public int[] RecipesOf(int number) => Recipes.For(items[number].Key, items[number].Grouped);

    /// <summary>
    /// The stacks the page of item <paramref name="number"/> needs, in the handbook's order (order is content: slideshows show stacks in it,
    /// and the first of equal stacks stays).
    /// </summary>
    public PageSelection Select(int number)
    {
        if ((uint)number >= (uint)items.Length)
        {
            return PageSelection.Full(PageFullListReason.NotListed);
        }
        PageItem page = items[number];
        PageFacts facts = page.Facts;
        bool metalBit = (facts.Traits & PageTraits.MetalBit) != 0;
        PageFullListReason reason = (facts.Unknown & PageUnknown.Equality) != 0 ? PageFullListReason.UnreviewedEquality
            : (facts.Unknown & PageUnknown.Role) != 0 ? PageFullListReason.UnknownRole
            : (facts.Traits & PageTraits.AsksEveryStack) != 0 ? PageFullListReason.AsksEveryStack
            : metalBit && (facts.Unknown & PageUnknown.Smelted) != 0 ? PageFullListReason.UnknownSmelting
            : metalBit && alloysUnknown ? PageFullListReason.UnreviewedEquality
            : PageFullListReason.None;
        if (reason != PageFullListReason.None)
        {
            return PageSelection.Full(reason);
        }

        var wanted = new bool[items.Length];
        void Add(int[]? list)
        {
            foreach (int item in list ?? Array.Empty<int>())
            {
                wanted[item] = true;
            }
        }
        bool AddFitting(int ingredient)
        {
            if (ingredient < 0 || matches[ingredient] is not { } fitting)
            {
                return false;
            }
            Add(fitting);
            return true;
        }
        wanted[number] = true;
        Add(always);
        Add(producers[number]);
        // The builder takes the page's last code part for the metal of a mold without checking that it is one.
        Add(smeltedMetal.GetValueOrDefault(PageKey.LastCodePart(page.Key)));
        if (metalBit)
        {
            foreach (PageOutput output in facts.Outputs)
            {
                if (output.Relation == PageRelation.Smelted && alloys.TryGetValue(output.Target, out List<PageAlloy>? found))
                {
                    foreach (string ingredient in found.SelectMany(a => a.Ingredients))
                    {
                        Add(smeltedInto.GetValueOrDefault(ingredient));
                    }
                }
            }
        }
        foreach (PageFormingRecipe recipe in formingAnywhere.Concat(forming.GetValueOrDefault(page.Key) ?? Enumerable.Empty<PageFormingRecipe>()))
        {
            if (recipe.Exact is not null)
            {
                if (numbers.TryGetValue(recipe.Exact, out int exact))
                {
                    wanted[exact] = true;
                }
            }
            else if (!AddFitting(recipe.Ingredient))
            {
                return PageSelection.Full(PageFullListReason.UnknownIngredient);
            }
        }
        foreach (int recipe in RecipesOf(number))
        {
            foreach (int ingredient in Recipes.IngredientsOf(recipe) ?? Array.Empty<int>())
            {
                if (!AddFitting(ingredient))
                {
                    return PageSelection.Full(PageFullListReason.UnknownIngredient);
                }
            }
        }
        AddGroups(facts, smithedAnywhere || smithed.Contains(page.Key), wanted);
        return new PageSelection(PageFullListReason.None, PositionsOf(wanted));
    }

    /// <summary>The positions of the stacks of the <paramref name="wanted"/> items (one entry per item), in the handbook's order.</summary>
    public int[] PositionsOf(bool[] wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var positions = new int[CountStacks(item => wanted[item])];
        for (int i = 0, n = 0; i < stacks.Length; i++)
        {
            if (stacks[i] >= 0 && wanted[stacks[i]])
            {
                positions[n++] = i;
            }
        }
        return positions;
    }

    /// <summary>Adds what a page asks for by kind: what a press, quern or ingot mold takes, what an anvil shapes, what a container holds.</summary>
    private void AddGroups(PageFacts page, bool isSmithed, bool[] wanted)
    {
        PageTraits traits = ((page.Traits & PageTraits.IngotMoldPage) != 0 ? PageTraits.Ingot : 0)
            | ((page.Traits & PageTraits.FruitPressPage) != 0 ? PageTraits.Juiceable : 0)
            | (isSmithed ? PageTraits.AnvilWorkable : 0);
        bool grindable = (page.Traits & PageTraits.QuernPage) != 0;
        bool displays = page.Surfaces.Count > 0;
        bool dresses = page.HoldsDress.Count > 0;
        if (traits == PageTraits.None && !grindable && page.Stores == PageStorage.None && !displays && !dresses)
        {
            return;
        }
        PageUnknown doubts = ((page.Stores & PageStorage.ToolRack) != 0 ? PageUnknown.Tool : 0)
            | ((page.Stores & PageStorage.Shelf) != 0 ? PageUnknown.Shelf : 0)
            | ((page.Stores & PageStorage.Liquid) != 0 ? PageUnknown.Liquid : 0)
            | (displays ? PageUnknown.Display : 0)
            | (dresses ? PageUnknown.Dress : 0);
        for (int i = 0; i < items.Length; i++)
        {
            PageFacts facts = items[i].Facts;
            wanted[i] = wanted[i]
                || (facts.Traits & traits) != 0
                || (facts.Fits & page.Stores) != 0
                || (facts.Unknown & doubts) != 0
                || (grindable && facts.Outputs.Any(o => o.Relation == PageRelation.Ground))
                || (displays && facts.Displays.Any(d => d == PageFacts.AnyDisplay || page.Surfaces.Contains(d)))
                || (dresses && facts.DressTypes.Any(d => page.HoldsDress.Contains(d)));
        }
    }

    /// <summary>Adds <paramref name="item"/> unless it was the last one added (items come in ascending order).</summary>
    private static void AddOnce(List<int> list, int item)
    {
        if (list.Count == 0 || list[^1] != item)
        {
            list.Add(item);
        }
    }

    private static List<T> ListOf<T>(Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out List<T>? list))
        {
            map[key] = list = new List<T>();
        }
        return list;
    }

    private static Dictionary<string, int[]> Freeze(Dictionary<string, List<int>> map)
        => map.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);
}
