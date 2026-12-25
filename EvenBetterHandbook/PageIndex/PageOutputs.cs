using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using RecipesByIngredient = System.Collections.Generic.OrderedDictionary<Vintagestory.API.Common.IRecipeIngredientBase, System.Collections.Generic.List<Vintagestory.API.Common.IRecipeBase>>;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What the outputs of items used in many recipes were saved with.</summary>
/// <param name="Recipes">The hash of every grid recipe, by the recipe itself.</param>
/// <param name="Items">The hash of every handbook item: its fingerprint, and what crafting looks at.</param>
/// <param name="Code">The hash of the code that makes outputs (other mods' patches).</param>
/// <param name="Table">What was saved.</param>
internal sealed record PageOutputsSaved(IReadOnlyDictionary<GridRecipe, ulong> Recipes, IReadOnlyDictionary<CollectibleObject, ulong> Items, ulong Code,
    PageOutputsTable Table);

/// <summary>
/// Which stacks "Ingredient for" shows of the grid recipes an item is used in (DES-0005 section 9), for items in many of them. The builder asks
/// every recipe to make its output, for hammers thousands; what they make is remembered from the first time and saved. Only what
/// certainly comes out the same every time is remembered: exactly the output the recipe declares, made by code that was read. The other recipes
/// are asked at every page. Stacks themselves are never kept: a page gets new ones. Main thread; <see cref="Saved"/> is set by a worker.
/// </summary>
/// <param name="capi">The API.</param>
/// <param name="plainEquality">The items whose stacks equal stacks of the same item only.</param>
/// <param name="plainCrafting">The items whose code gives a recipe's output back as the recipe declares it, or depends on the recipe only.</param>
/// <param name="save">Writes the table.</param>
/// <param name="warn">Told once when a remembered page did not fit.</param>
internal sealed class PageOutputs(ICoreClientAPI capi, IReadOnlySet<CollectibleObject> plainEquality, IReadOnlySet<CollectibleObject> plainCrafting,
    Action<PageOutputsTable> save, Action<string> warn)
{
    /// <summary>Items in fewer recipes are not remembered: asking them takes no time.</summary>
    public const int FewRecipes = 100;

    private readonly Dictionary<CollectibleObject, Known> known = new(ReferenceEqualityComparer.Instance);
    private readonly List<(CollectibleObject Item, PageOutputStep[] Steps, List<Visit> Visits)> unsaved = new();
    // Items whose recipes were changed in place: no hash tells.
    private readonly HashSet<CollectibleObject> changing = new(ReferenceEqualityComparer.Instance);
    private volatile PageOutputsSaved? saved;
    private bool refreshed;

    /// <summary>What the last load saved and what it takes to use it; null until a worker has read it.</summary>
    public PageOutputsSaved? Saved
    {
        get => saved;
        set => saved = value;
    }

    /// <summary>How many pages were made from remembered outputs.</summary>
    public int Reused { get; private set; }

    /// <summary>A recipe the item is looked for in, and the entry of the game's search it was found by.</summary>
    private readonly record struct Visit(IRecipeIngredientBase By, GridRecipe Recipe);

    /// <summary>What is remembered of an item.</summary>
    /// <param name="Steps">What the page shows; null stands for the next stack a recipe has to be asked for.</param>
    /// <param name="Ask">The recipes to ask, as the game's search gives them.</param>
    /// <param name="Live">How many stacks those make.</param>
    /// <param name="Of">The game's search it was made from, and its size then.</param>
    internal sealed record Known((ItemStack Stack, bool Copy)?[] Steps, RecipesByIngredient Ask, int Live, (RecipesByIngredient Search, int Count) Of);

    /// <summary>One page's way through the grid recipes.</summary>
    internal sealed class Run
    {
        private readonly PageOutputs owner;
        private readonly CollectibleObject item;
        private readonly Known? known;
        private readonly RecipesByIngredient search;
        private readonly List<ItemStack> live = new();
        private readonly List<(GridRecipe Recipe, int Part, ItemStack Stack)> noted = new();
        private GridRecipe? recipe;
        private ItemStack? made;

        internal Run(PageOutputs owner, CollectibleObject item, Known? known, RecipesByIngredient search)
        {
            this.owner = owner;
            this.item = item;
            this.known = known;
            this.search = search;
        }

        /// <summary>Whether the builder does everything itself, to remember it.</summary>
        public bool Remembers => known is null;

        /// <summary>The recipes the builder has to ask.</summary>
        public RecipesByIngredient Recipes => known?.Ask ?? search;

        /// <summary>The builder asked <paramref name="asked"/>, and it made <paramref name="stack"/>.</summary>
        public void Made(IRecipeBase asked, ItemStack? stack)
        {
            recipe = asked as GridRecipe;
            made = stack;
        }

        /// <summary>The builder adds a stack. True: it is put in its place at the end.</summary>
        public bool Adds(ItemStack stack)
        {
            if (known is not null)
            {
                live.Add(stack);
                return true;
            }
            int part = PageOutputStep.Live;
            if (recipe is not null && ReferenceEquals(stack, made))
            {
                part = owner.IsAsDeclared(recipe, stack) ? PageOutputStep.Output : PageOutputStep.Live;
            }
            else if (recipe?.ResolvedIngredients is { } ingredients && stack?.Collectible is { } returned && owner.IsPlain(returned))
            {
                part = Array.FindIndex(ingredients, i => ReferenceEquals(i?.ReturnedStack?.ResolvedItemstack, stack)) is >= 0 and int n ? n + 1 : PageOutputStep.Live;
            }
            noted.Add((recipe!, part, stack!));
            return false;
        }

        /// <summary>The builder is through the grid recipes: adds what is remembered with <paramref name="add"/>, or remembers it.</summary>
        public void Done(ItemStack page, List<ItemStack> list, Action<ItemStack> add)
        {
            if (known is null)
            {
                if (noted.Count >= FewRecipes && noted.TrueForAll(n => n.Recipe is not null))
                {
                    owner.Remember(item, page, search, noted);
                }
                return;
            }
            // Then no two of them are equal.
            bool sure = known.Live == 0 && list.Count == 0;
            int next = 0;
            foreach ((ItemStack Stack, bool Copy)? step in known.Steps)
            {
                if (step is { } fix)
                {
                    ItemStack stack = fix.Copy ? fix.Stack.Clone() : fix.Stack;
                    if (sure)
                    {
                        list.Add(stack);
                    }
                    else
                    {
                        add(stack);
                    }
                }
                else if (next < live.Count)
                {
                    add(live[next++]);
                }
            }
            for (; next < live.Count; next++)
            {
                add(live[next]);
            }
            if (live.Count == known.Live)
            {
                owner.Reused++;
            }
            else
            {
                owner.Forget(item);
            }
        }
    }

    /// <summary>Starts the page of <paramref name="page"/>; null: the game does everything.</summary>
    public Run? Start(RecipesByIngredient? search, ItemStack? page)
    {
        // The outputs may take over the page's own attributes: only plain stacks, which tools are.
        if (search is null || page?.Collectible is not { } item || page.Attributes is not { Count: 0 } || page.StackSize != 1 || !IsPlain(item))
        {
            return null;
        }
        if (known.TryGetValue(item, out Known? entry) && (!ReferenceEquals(entry.Of.Search, search) || entry.Of.Count != search.Count))
        {
            known.Remove(item);
            entry = null;
        }
        SaveNew();
        entry ??= Restore(search, page);
        if (!refreshed && saved is { Table.Changed: true } now)
        {
            // An entry that was used again, or was wrong. Once at once, in case the game never gets to the end; the others are written together.
            refreshed = true;
            Save(now.Table);
        }
        return new Run(this, item, entry, search);
    }

    /// <summary>Hands over everything that is not written yet; for the end of the world. Between, a page writes only what is new.</summary>
    public void SaveRest()
    {
        SaveNew();
        if (saved is { } now)
        {
            Save(now.Table);
        }
    }

    /// <summary>Hands over what was made, also before the saved table was read.</summary>
    private void SaveNew()
    {
        if (saved is not { } now || unsaved.Count == 0)
        {
            return;
        }
        foreach ((CollectibleObject item, PageOutputStep[] steps, List<Visit> visits) in unsaved)
        {
            if (HashOf(now, item, visits) is { } hash)
            {
                now.Table.Add(PageIndexBuild.KeyOf(item), hash, visits.Count, steps);
            }
        }
        unsaved.Clear();
        Save(now.Table);
    }

    private void Save(PageOutputsTable table)
    {
        if (table.Changed)
        {
            save(table);
        }
    }

    private bool IsPlain(CollectibleObject item) => plainEquality.Contains(item);

    /// <summary>Whether <paramref name="recipe"/> makes the same whatever is put in, and made exactly what it declares.</summary>
    private bool IsAsDeclared(GridRecipe recipe, ItemStack? stack)
        => stack?.Collectible is { } item && DeclaresAll(recipe) is { } declared && ReferenceEquals(declared.Collectible, item) && declared.StackSize == stack.StackSize
            && stack.Attributes.Equals(capi.World, declared.Attributes);

    /// <summary>The output of a recipe that cannot make anything else, or null.</summary>
    private ItemStack? DeclaresAll(GridRecipe recipe)
        => recipe.GetType() == typeof(GridRecipe) && recipe.CopyAttributesFrom is null && recipe.MergeAttributesFrom is null or { Length: 0 }
            && recipe.Output?.RecipeAttributes?["applyquenchablebuffs"].AsBool() != true
            && recipe.Output?.ResolvedItemStack is { Collectible: not null } declared && plainCrafting.Contains(declared.Collectible) && IsPlain(declared.Collectible)
                ? declared : null;

    private void Remember(CollectibleObject item, ItemStack page, RecipesByIngredient search, List<(GridRecipe Recipe, int Part, ItemStack Stack)> noted)
    {
        List<Visit> visits = VisitsOf(search, page);
        var numbers = new Dictionary<GridRecipe, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < visits.Count; i++)
        {
            numbers.TryAdd(visits[i].Recipe, i);
        }
        // Asking a recipe again means taking everything it adds from there.
        var ask = new HashSet<GridRecipe>(noted.Where(n => n.Part == PageOutputStep.Live).Select(n => n.Recipe), ReferenceEqualityComparer.Instance);
        var steps = new List<PageOutputStep>();
        var list = new List<ItemStack>();
        var unique = Unique(list);
        foreach ((GridRecipe recipe, int part, ItemStack stack) in noted)
        {
            if (!numbers.TryGetValue(recipe, out int number))
            {
                return;
            }
            if (ask.Contains(recipe))
            {
                steps.Add(new PageOutputStep(number, PageOutputStep.Live));
            }
            else if (unique.Add(stack))
            {
                steps.Add(new PageOutputStep(number, part));
            }
        }
        PageOutputStep[] result = steps.ToArray();
        if (Make(search, visits, result) is { } entry)
        {
            known[item] = entry;
            if (!changing.Contains(item))
            {
                unsaved.Add((item, result, visits));
                SaveNew();
            }
        }
    }

    private PageUniqueList<ItemStack> Unique(List<ItemStack> list) => new(list, PageBuilderPatches.KindOf, _ => true,
        (s, other) => s.Equals(capi.World, other, GlobalConstants.IgnoredStackAttributes));

    private void Forget(CollectibleObject item)
    {
        known.Remove(item);
        changing.Add(item);
        unsaved.RemoveAll(u => ReferenceEquals(u.Item, item));
        if (saved is { } now)
        {
            now.Table.Remove(PageIndexBuild.KeyOf(item));
            Save(now.Table);
        }
        warn(PageIndexBuild.KeyOf(item));
    }

    private Known? Restore(RecipesByIngredient search, ItemStack page)
    {
        string key = PageIndexBuild.KeyOf(page.Collectible);
        if (saved is not { } now || changing.Contains(page.Collectible) || !now.Table.Knows(key))
        {
            return null;
        }
        List<Visit> visits = VisitsOf(search, page);
        if (HashOf(now, page.Collectible, visits) is not { } hash || now.Table.Find(key, hash) is not { } entry || entry.Recipes != visits.Count)
        {
            return null;
        }
        if (Make(search, visits, entry.Steps) is not { } made)
        {
            now.Table.Remove(key);
            return null;
        }
        return known[page.Collectible] = made;
    }

    /// <summary>The recipes the builder finds with <paramref name="page"/>, in its order.</summary>
    private static List<Visit> VisitsOf(RecipesByIngredient search, ItemStack page)
    {
        var visits = new List<Visit>();
        foreach ((IRecipeIngredientBase by, List<IRecipeBase> recipes) in search)
        {
            if (by.SatisfiesAsIngredient(page))
            {
                visits.AddRange(recipes.OfType<GridRecipe>().Select(r => new Visit(by, r)));
            }
        }
        return visits;
    }

    /// <summary>The hash of everything the page's outputs come from; null: something in it has none.</summary>
    private static ulong? HashOf(PageOutputsSaved now, CollectibleObject item, List<Visit> visits)
    {
        if (!now.Items.TryGetValue(item, out ulong fingerprint))
        {
            return null;
        }
        var fp = new HandbookFingerprint().Add("ebh-page-outputs").Add(PageFactHasher.OutputsVersion).Add(now.Code).Add(fingerprint).Add(visits.Count);
        IRecipeIngredientBase? by = null;
        foreach (Visit visit in visits)
        {
            if (!now.Recipes.TryGetValue(visit.Recipe, out ulong hash))
            {
                return null;
            }
            fp.Add(!ReferenceEquals(by, visit.By)).Add(hash);
            by = visit.By;
        }
        return fp.GetHash();
    }

    /// <summary>What to remember for these steps; null when a recipe is not what they say.</summary>
    private Known? Make(RecipesByIngredient search, List<Visit> visits, PageOutputStep[] steps)
    {
        var ask = new HashSet<GridRecipe>(ReferenceEqualityComparer.Instance);
        var result = new (ItemStack, bool)?[steps.Length];
        for (int i = 0; i < steps.Length; i++)
        {
            GridRecipe recipe = visits[steps[i].Recipe].Recipe;
            switch (steps[i].Part)
            {
                case PageOutputStep.Live:
                    ask.Add(recipe);
                    break;
                case PageOutputStep.Output:
                    if (DeclaresAll(recipe) is not { } declared)
                    {
                        return null;
                    }
                    result[i] = (declared, true);
                    break;
                default:
                    if (recipe.ResolvedIngredients?.ElementAtOrDefault(steps[i].Part - 1)?.ReturnedStack?.ResolvedItemstack is not { Collectible: not null } returned
                        || !IsPlain(returned.Collectible))
                    {
                        return null;
                    }
                    result[i] = (returned, false);
                    break;
            }
        }
        var few = new RecipesByIngredient(ReferenceEqualityComparer.Instance);
        foreach (Visit visit in visits.Where(v => ask.Contains(v.Recipe)))
        {
            if (!few.TryGetValue(visit.By, out List<IRecipeBase>? recipes))
            {
                few.Add(visit.By, recipes = new List<IRecipeBase>());
            }
            recipes.Add(visit.Recipe);
        }
        return new Known(result, few, steps.Count(s => s.Part == PageOutputStep.Live), (search, search.Count));
    }
}
