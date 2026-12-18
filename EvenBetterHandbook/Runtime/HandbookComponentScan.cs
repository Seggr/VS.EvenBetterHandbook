using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using EvenBetterHandbook.Vanilla;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// Builds a build's recipe component index (<see cref="HandbookComponentIndex"/>) from the client's recipe registries, on a background
/// thread: it only reads the registries (synced by the server, unchanged after the world loaded) and the collectibles. It never calls a
/// getter that writes to a shared registry object (<c>CraftingRecipeIngredient.ResolvedItemStack</c> writes to the stack shared through
/// the ingredient de-duplication): ingredients resolve by code (<c>World.GetItem</c> / <c>GetBlock</c>, like their <c>Resolve</c>),
/// outputs are copied (<see cref="OutputStack"/>), and names (<c>GetName</c>, which can write to the stack it names, e.g. a container
/// resolving the stacks in its attributes) are only read from stacks the scan made itself. Cancellation is checked between recipes and
/// every <see cref="CancelCheckInterval"/> items in the longer loops. Recipe types: grid (<c>World.GridRecipes</c>),
/// smithing, clay forming, knapping, barrel and cooking recipes (with <c>CooksInto</c>), the meal and pie recipe pages, metal alloys and
/// smelting (<c>CombustibleProps.SmeltedStack</c>), and the recipes of other mods' component sources (public API contract 3,
/// <c>HandbookApi.RegisterComponentSource</c>; read on the main thread by the builder, <see cref="SourceRecipe"/>). A registry that cannot
/// be read is skipped and named in the summary. Wildcard
/// ingredients resolve to at most <see cref="MaxStacksPerIngredient"/> collectibles (logged once per session when capped); tools count
/// as ingredients. One instance per scan.
/// </summary>
internal sealed class HandbookComponentScan
{
    /// <summary>
    /// One recipe of a mod's component source (<c>HandbookApi.RegisterComponentSource</c>): <paramref name="Output"/> is made from
    /// <paramref name="Inputs"/> (ingredients and tools alike). The stacks are the scan's own copies (made on the main thread).
    /// </summary>
    /// <param name="Owner">The registering mod's id (for the summary).</param>
    /// <param name="Output">What the recipe makes.</param>
    /// <param name="Inputs">What it takes (at least one).</param>
    public sealed record SourceRecipe(string Owner, ItemStack Output, ItemStack[] Inputs);

    /// <summary>Most collectibles a wildcard ingredient resolves to (like other handbook mods).</summary>
    public const int MaxStacksPerIngredient = 200;

    /// <summary>Items between two cancellation checks in the scan's per-item loops.</summary>
    public const int CancelCheckInterval = 256;

    /// <summary>
    /// <c>CraftingRecipeIngredient.resolvedItemStack</c> (protected; VS 1.22.7): read directly, it is what the lazy
    /// <c>ResolvedItemStack</c> getter returns without writing anything. Null when the field is missing (then the stack is made from the
    /// ingredient's code and <c>ResolvedAttributes</c>).
    /// </summary>
    private static readonly AccessTools.FieldRef<CraftingRecipeIngredient, ItemStack?>? ResolvedField = ResolvedFieldRef();

    private readonly ICoreClientAPI capi;
    private readonly IWorldAccessor world;
    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly CancellationToken cancel;
    private readonly HandbookComponentIndex index = new();

    private readonly Dictionary<CollectibleObject, List<string>> pagesOf = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> pageCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<CollectibleObject, string?> names = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CollectibleObject, ItemStack> probes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IngredientKey, List<CollectibleObject>> wildcards = new();
    private readonly List<CollectibleObject> collectibles = new();
    private HandbookPrefixIndex<CollectibleObject> items = new(Array.Empty<(string, CollectibleObject)>());
    private HandbookPrefixIndex<CollectibleObject> blocks = new(Array.Empty<(string, CollectibleObject)>());
    private readonly List<string> used = new();
    private readonly List<string> skipped = new();
    private int capped;
    private int failures;

    private readonly record struct IngredientKey(EnumItemClass Type, string? Code, string Allowed, string Skip, EnumRecipeMatchType Matching,
        ComplexTagCondition<TagSet> Tags);

    public HandbookComponentScan(ICoreClientAPI capi, ILogger logger, HandbookOnceLog once, CancellationToken cancel)
    {
        this.capi = capi;
        world = capi.World;
        this.logger = logger;
        this.once = once;
        this.cancel = cancel;
    }

    /// <summary>Recipes scanned so far (any thread).</summary>
    public int Done => Volatile.Read(ref done);

    /// <summary>Recipes to scan (0 until counted; any thread).</summary>
    public int Total => Volatile.Read(ref total);

    private int done;
    private int total;

    /// <summary>A one-line summary of the scan for the log (recipe types and counts, skipped registries, capped wildcards).</summary>
    public string Summary
    {
        get
        {
            string text = string.Join(", ", used);
            if (skipped.Count > 0)
            {
                text += "; not available: " + string.Join(", ", skipped);
            }
            if (capped > 0)
            {
                text += "; " + capped + " wildcard ingredients capped at " + MaxStacksPerIngredient;
            }
            if (failures > 0)
            {
                text += "; " + failures + " recipes could not be read";
            }
            return text;
        }
    }

    /// <summary>
    /// Scans every recipe registry for the handbook <paramref name="stacks"/> (their page codes key the index), the meal and pie recipes the
    /// build made pages for and the recipes of the mods' component sources (<paramref name="sourced"/>). Returns the frozen index, or null
    /// when cancelled.
    /// </summary>
    public HandbookComponentIndex? Run(ItemStack[] stacks, IReadOnlyList<CookingRecipe> meals, IReadOnlyList<CookingRecipe> pies,
        IReadOnlyList<SourceRecipe>? sourced = null)
    {
        try
        {
            return RunScan(stacks, meals, pies, sourced ?? Array.Empty<SourceRecipe>());
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private HandbookComponentIndex? RunScan(ItemStack[] stacks, IReadOnlyList<CookingRecipe> meals, IReadOnlyList<CookingRecipe> pies,
        IReadOnlyList<SourceRecipe> sourced)
    {
        if (ResolvedField is null && once.First("components-resolved-field"))
        {
            logger.Notification("[EvenBetterHandbook] CraftingRecipeIngredient.resolvedItemStack was not found; the component index makes grid recipe outputs from their codes.");
        }
        MapPages(stacks);
        IndexCollectibles();
        List<GridRecipe> grid = Registry("grid", () => world.GridRecipes);
        List<SmithingRecipe> smithing = Registry("smithing", () => capi.GetSmithingRecipes());
        List<ClayFormingRecipe> clayforming = Registry("clayforming", () => capi.GetClayformingRecipes());
        List<KnappingRecipe> knapping = Registry("knapping", () => capi.GetKnappingRecipes());
        List<BarrelRecipe> barrel = Registry("barrel", () => capi.GetBarrelRecipes());
        List<CookingRecipe> cooking = Registry("cooking", () => capi.GetCookingRecipes()).Where(r => r?.CooksInto is not null).ToList();
        List<AlloyRecipe> alloys = Registry("alloy", () => capi.GetMetalAlloys());
        Volatile.Write(ref total, grid.Count + smithing.Count + clayforming.Count + knapping.Count + barrel.Count + cooking.Count + meals.Count
            + pies.Count + alloys.Count + collectibles.Count + sourced.Count);

        if (!Scan("grid", grid, AddGrid)
            || !Scan("smithing", smithing, AddGeneric)
            || !Scan("clayforming", clayforming, AddGeneric)
            || !Scan("knapping", knapping, AddGeneric)
            || !Scan("barrel", barrel, AddGeneric)
            || !Scan("cooking", cooking, r => AddCooking(r, page: null, name: null))
            || !Scan("meal", meals, r => AddCooking(r, "handbook-mealrecipe-" + r.Code, Lang.Get("mealrecipe-name-" + r.Code)))
            || !Scan("pie", pies, r => AddCooking(r, "handbook-mealrecipe-" + r.Code + "-pie", Lang.Get("pie-" + r.Code + "-perfect")))
            || !Scan("alloy", alloys, AddAlloy)
            || !Scan("smelting", collectibles, AddSmelting)
            || !Scan("source", sourced, AddSourced))
        {
            return null;
        }
        return index.Freeze();
    }

    // ---------- pages and collectibles ----------

    private void MapPages(ItemStack[] stacks)
    {
        for (int i = 0; i < stacks.Length; i++)
        {
            CheckCancel(i);
            ItemStack stack = stacks[i];
            if (stack?.Collectible is not { } collectible)
            {
                continue;
            }
            try
            {
                string code = VanillaHandbook.PageCodeForStack(stack);
                if (!pagesOf.TryGetValue(collectible, out List<string>? list))
                {
                    list = new List<string>(1);
                    pagesOf[collectible] = list;
                }
                if (!list.Contains(code))
                {
                    list.Add(code);
                }
                pageCodes.Add(code);
            }
            catch (Exception ex)
            {
                Failed("the page code of " + collectible.Code, ex);
            }
        }
    }

    private void IndexCollectibles()
    {
        var itemList = new List<(string, CollectibleObject)>();
        var blockList = new List<(string, CollectibleObject)>();
        int n = 0;
        foreach (CollectibleObject collectible in world.Collectibles)
        {
            CheckCancel(n++);
            if (collectible?.Code is not { } code || collectible.IsMissing)
            {
                continue;
            }
            collectibles.Add(collectible);
            (collectible.ItemClass == EnumItemClass.Block ? blockList : itemList).Add((code.Path, collectible));
        }
        items = new HandbookPrefixIndex<CollectibleObject>(itemList);
        blocks = new HandbookPrefixIndex<CollectibleObject>(blockList);
    }

    private List<T> Registry<T>(string type, Func<List<T>?> read)
    {
        try
        {
            if (read() is { } list)
            {
                used.Add(type + " " + list.Count);
                return list.Where(r => r is not null).ToList();
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] the {0} recipes could not be read for the component index: {1}", type, ex.Message);
        }
        skipped.Add(type);
        return new List<T>();
    }

    private bool Scan<T>(string type, IReadOnlyList<T> list, Action<T> add)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (cancel.IsCancellationRequested || capi.IsShuttingDown)
            {
                return false;
            }
            try
            {
                add(list[i]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failed("a " + type + " recipe", ex);
            }
            Interlocked.Increment(ref done);
        }
        if (type == "smelting")
        {
            used.Add("smelting " + list.Count + " collectibles");
        }
        else if (type == "source" && list.Count > 0 && list is IReadOnlyList<SourceRecipe> sources)
        {
            used.Add("mod sources " + list.Count + " (" + string.Join(", ", sources.Select(r => r.Owner).Distinct(StringComparer.Ordinal)) + ")");
        }
        return true;
    }

    // ---------- recipe types ----------

    private void AddGrid(GridRecipe recipe)
    {
        if (recipe.ResolvedIngredients is not { } slots || OutputStack(recipe.Output) is not { } output)
        {
            return;
        }
        var distinct = new HashSet<CraftingRecipeIngredient>(ReferenceEqualityComparer.Instance);
        var ingredients = new List<(IEnumerable<string?>, string?)>();
        foreach (CraftingRecipeIngredient? ingredient in slots)
        {
            if (ingredient is not null && distinct.Add(ingredient))
            {
                AddIngredient(ingredients, ingredient);
            }
        }
        AddRecipe(output, ingredients);
    }

    /// <summary>Smithing, clay forming, knapping and barrel recipes: <see cref="IRecipeBase"/>'s ingredients and output.</summary>
    private void AddGeneric(IRecipeBase recipe)
    {
        if (OutputStack(recipe.RecipeOutput) is not { } output)
        {
            return;
        }
        var ingredients = new List<(IEnumerable<string?>, string?)>();
        foreach (IRecipeIngredient ingredient in recipe.RecipeIngredients)
        {
            if (ingredient is not null)
            {
                AddIngredient(ingredients, ingredient);
            }
        }
        AddRecipe(output, ingredients);
    }

    private void AddGeneric(SmithingRecipe recipe) => AddGeneric((IRecipeBase)recipe);

    private void AddGeneric(ClayFormingRecipe recipe) => AddGeneric((IRecipeBase)recipe);

    private void AddGeneric(KnappingRecipe recipe) => AddGeneric((IRecipeBase)recipe);

    private void AddGeneric(BarrelRecipe recipe) => AddGeneric((IRecipeBase)recipe);

    /// <summary>A cooking recipe: into its <c>CooksInto</c> stack, or (meal / pie) into the recipe page <paramref name="page"/>.</summary>
    private void AddCooking(CookingRecipe recipe, string? page, string? name)
    {
        var ingredients = new List<(IEnumerable<string?>, string?)>();
        foreach (CookingRecipeIngredient? ingredient in recipe.Ingredients ?? Array.Empty<CookingRecipeIngredient>())
        {
            foreach (CookingRecipeStack? valid in ingredient?.ValidStacks ?? Array.Empty<CookingRecipeStack>())
            {
                if (valid?.Code is not { } code)
                {
                    continue;
                }
                if (code.Path.Contains('*'))
                {
                    foreach (CollectibleObject collectible in Wildcard(valid.Type, code))
                    {
                        ingredients.Add((PagesOf(collectible), Name(collectible)));
                    }
                }
                else if (Lookup(valid.Type, code) is { } collectible)
                {
                    ingredients.Add((PagesOf(collectible), Name(collectible)));
                }
            }
        }
        if (page is not null)
        {
            index.AddRecipe(new[] { page }, name, ingredients);
        }
        else if (OutputStack(recipe.CooksInto) is { } output)
        {
            AddRecipe(output, ingredients);
        }
    }

    private void AddAlloy(AlloyRecipe recipe)
    {
        if (OutputStack(recipe.Output) is not { } output)
        {
            return;
        }
        var ingredients = new List<(IEnumerable<string?>, string?)>();
        foreach (MetalAlloyIngredient? ingredient in recipe.Ingredients ?? Array.Empty<MetalAlloyIngredient>())
        {
            if (ingredient is not null && Lookup(ingredient.Type, ingredient.Code) is { } collectible)
            {
                ingredients.Add((PagesOf(collectible), Name(collectible)));
            }
        }
        AddRecipe(output, ingredients);
    }

    private void AddSmelting(CollectibleObject collectible)
    {
        if (OutputStack(collectible.CombustibleProps?.SmeltedStack) is not { } output || ReferenceEquals(output.Collectible, collectible))
        {
            return;
        }
        AddRecipe(output, new List<(IEnumerable<string?>, string?)> { (PagesOf(collectible), Name(collectible)) });
    }

    /// <summary>A recipe of a mod's component source: its output (a scan-owned copy) made from its inputs (scan-owned copies).</summary>
    private void AddSourced(SourceRecipe recipe)
    {
        var ingredients = new List<(IEnumerable<string?>, string?)>(recipe.Inputs.Length);
        foreach (ItemStack input in recipe.Inputs)
        {
            if (input?.Collectible is not null)
            {
                ingredients.Add((OutputPages(input), OutputName(input)));
            }
        }
        AddRecipe(recipe.Output, ingredients);
    }

    // ---------- helpers ----------

    private void AddRecipe(ItemStack output, List<(IEnumerable<string?>, string?)> ingredients)
    {
        if (output.Collectible is null || ingredients.Count == 0)
        {
            return;
        }
        index.AddRecipe(OutputPages(output), OutputName(output), ingredients);
    }

    private void AddIngredient(List<(IEnumerable<string?>, string?)> ingredients, IRecipeIngredientBase ingredient)
    {
        foreach (CollectibleObject collectible in Resolve(ingredient))
        {
            ingredients.Add((PagesOf(collectible), Name(collectible)));
        }
    }

    /// <summary>
    /// The collectibles an ingredient takes: an exact ingredient its item or block (looked up by code: the de-duplicated ingredients'
    /// <c>ResolvedItemStack</c> getter writes to a shared stack, so it is not touched off the main thread); a wildcard / tag ingredient
    /// every collectible it accepts (<c>SatisfiesAsIngredient</c>, stack size ignored), at most <see cref="MaxStacksPerIngredient"/>.
    /// </summary>
    private IReadOnlyList<CollectibleObject> Resolve(IRecipeIngredientBase ingredient)
    {
        if (ingredient.MatchingType == EnumRecipeMatchType.Exact)
        {
            if (ingredient.Code is not { } code)
            {
                return Array.Empty<CollectibleObject>();
            }
            return Lookup(ingredient.Type, code) is { } exact ? new[] { exact } : Array.Empty<CollectibleObject>();
        }
        var key = new IngredientKey(ingredient.Type, ingredient.Code?.ToString(), Join(ingredient.AllowedVariants), Join(ingredient.SkipVariants),
            ingredient.MatchingType, ingredient.Tags);
        if (wildcards.TryGetValue(key, out List<CollectibleObject>? cached))
        {
            return cached;
        }
        string prefix = ingredient.MatchingType is EnumRecipeMatchType.Wildcard or EnumRecipeMatchType.NamedWildcard
            ? HandbookPrefixIndex<CollectibleObject>.LiteralPrefix(ingredient.Code?.Path)
            : "";
        var list = new List<CollectibleObject>();
        int n = 0;
        foreach (CollectibleObject collectible in (ingredient.Type == EnumItemClass.Block ? blocks : items).WithPrefix(prefix))
        {
            CheckCancel(n++);
            if (!ingredient.SatisfiesAsIngredient(Probe(collectible), checkStackSize: false))
            {
                continue;
            }
            if (list.Count >= MaxStacksPerIngredient)
            {
                Capped(ingredient.Code?.ToString() ?? "(tags)");
                break;
            }
            list.Add(collectible);
        }
        wildcards[key] = list;
        return list;
    }

    private IEnumerable<CollectibleObject> Wildcard(EnumItemClass type, AssetLocation code)
    {
        var list = new List<CollectibleObject>();
        int n = 0;
        foreach (CollectibleObject collectible in (type == EnumItemClass.Block ? blocks : items).WithPrefix(HandbookPrefixIndex<CollectibleObject>.LiteralPrefix(code.Path)))
        {
            CheckCancel(n++);
            if (!collectible.WildCardMatch(code))
            {
                continue;
            }
            if (list.Count >= MaxStacksPerIngredient)
            {
                Capped(code.ToString());
                break;
            }
            list.Add(collectible);
        }
        return list;
    }

    private void Capped(string code)
    {
        capped++;
        if (once.First("components-capped"))
        {
            logger.Notification("[EvenBetterHandbook] the component index takes at most {0} items per wildcard ingredient (first capped: {1}).",
                MaxStacksPerIngredient, code);
        }
    }

    /// <summary>The pages of an output stack: its own page code when the handbook has it, else every page of its collectible.</summary>
    private IEnumerable<string?> OutputPages(ItemStack output)
    {
        try
        {
            string code = VanillaHandbook.PageCodeForStack(output);
            if (pageCodes.Contains(code))
            {
                return new[] { code };
            }
        }
        catch (Exception)
        {
            // Fall back to the collectible's pages.
        }
        return PagesOf(output.Collectible);
    }

    private IEnumerable<string?> PagesOf(CollectibleObject collectible)
        => pagesOf.TryGetValue(collectible, out List<string>? list) ? list : Array.Empty<string?>();

    /// <summary>The name of an output stack (a copy owned by this scan: <see cref="OutputStack"/>).</summary>
    private string? OutputName(ItemStack output)
    {
        if (output.Attributes is null || output.Attributes.Count == 0)
        {
            return Name(output.Collectible);
        }
        try
        {
            return output.GetName();
        }
        catch (Exception)
        {
            return Name(output.Collectible);
        }
    }

    private string? Name(CollectibleObject collectible)
    {
        if (names.TryGetValue(collectible, out string? name))
        {
            return name;
        }
        try
        {
            // A stack of its own, not the probe SatisfiesAsIngredient reads: GetName may write to the stack it names.
            name = new ItemStack(collectible).GetName();
        }
        catch (Exception)
        {
            name = null;
        }
        names[collectible] = name;
        return name;
    }

    private ItemStack Probe(CollectibleObject collectible)
    {
        if (!probes.TryGetValue(collectible, out ItemStack? stack))
        {
            stack = new ItemStack(collectible);
            probes[collectible] = stack;
        }
        return stack;
    }

    /// <summary>The item or block <paramref name="code"/> names (like the ingredients' <c>Resolve</c>), or null when missing.</summary>
    private CollectibleObject? Lookup(EnumItemClass type, AssetLocation? code)
    {
        if (code is null)
        {
            return null;
        }
        CollectibleObject? collectible = type == EnumItemClass.Block ? world.GetBlock(code) : world.GetItem(code);
        return collectible is null || collectible.IsMissing ? null : collectible;
    }

    /// <summary>
    /// A copy of a recipe output's stack, owned by this scan (its page code and name are read from it off the main thread). A
    /// <see cref="JsonItemStack"/>'s <c>ResolvedItemstack</c> is a plain field; a <see cref="CraftingRecipeIngredient"/>'s stack is read
    /// from its field (<see cref="ResolvedField"/>), never through the lazy getter, and without one made from its code and
    /// <c>ResolvedAttributes</c> like its <c>Resolve</c> does. Null for an unresolved output or an unknown output type (its getter may
    /// be lazy too).
    /// </summary>
    private ItemStack? OutputStack(IRecipeOutput? output)
    {
        switch (output)
        {
            case JsonItemStack json:
                return json.ResolvedItemstack is { Collectible: not null } resolved ? resolved.Clone() : null;
            case CraftingRecipeIngredient ingredient:
                if (ResolvedField is { } field && field(ingredient) is { Collectible: not null } own)
                {
                    return own.Clone();
                }
                if (ingredient.MatchingType != EnumRecipeMatchType.Exact || Lookup(ingredient.Type, ingredient.Code) is not { } collectible)
                {
                    return null;
                }
                var stack = new ItemStack(collectible, Math.Max(1, ingredient.Quantity));
                if (ingredient.ResolvedAttributes is { Count: > 0 } attributes)
                {
                    stack.Attributes = attributes.Clone();
                }
                return stack;
            default:
                return null;
        }
    }

    private static AccessTools.FieldRef<CraftingRecipeIngredient, ItemStack?>? ResolvedFieldRef()
    {
        try
        {
            return AccessTools.FieldRefAccess<CraftingRecipeIngredient, ItemStack?>("resolvedItemStack");
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Every <see cref="CancelCheckInterval"/> items (<paramref name="i"/> counts them): throws when the scan was cancelled.</summary>
    private void CheckCancel(int i)
    {
        if (i % CancelCheckInterval == 0 && (cancel.IsCancellationRequested || capi.IsShuttingDown))
        {
            throw new OperationCanceledException(cancel);
        }
    }

    private static string Join(string[]? values) => values is null ? "" : string.Join("\u0001", values);

    private void Failed(string what, Exception ex)
    {
        if (failures++ == 0)
        {
            logger.VerboseDebug("[EvenBetterHandbook] the component index skips {0}: {1}", what, ex.Message);
        }
    }
}
