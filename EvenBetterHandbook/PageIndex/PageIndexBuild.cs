using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using EvenBetterHandbook.Search;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What <see cref="PageIndexBuild"/> made: the model and exactly the lists of the game it is valid for (read-only).</summary>
/// <param name="Model">The model.</param>
/// <param name="Stacks">The handbook's stack array.</param>
/// <param name="StacksOf">For every item of the model its handbook stacks.</param>
/// <param name="RecipeList">The game's list of grid recipes.</param>
/// <param name="Recipes">What was in it.</param>
/// <param name="CreatedByUnknown">Whether another mod rewrote "Created by" in a way nobody reviewed.</param>
/// <param name="Grouped">OverhaulLib's test for grouped pages.</param>
internal sealed record PageIndexResult(PageIndexModel Model, ItemStack[] Stacks, List<ItemStack>[] StacksOf, List<GridRecipe> RecipeList,
    GridRecipe[] Recipes, bool CreatedByUnknown, PageGroupedItems Grouped);

/// <summary>
/// One load of the page index, in four steps: capture (the constructor, main thread), <see cref="Restore"/> (worker: fingerprints, saved
/// facts, ingredient matches), <see cref="Ask"/> (main thread, a few items a frame: the facts that were not saved) and <see cref="Finish"/>
/// (worker: reverse maps, save). The steps never overlap. When nothing changed since the last load, <see cref="Ask"/> has nothing to do.
/// </summary>
internal sealed class PageIndexBuild
{
    /// <summary>How many of the items whose facts were not saved are named in the debug log.</summary>
    private const int NamedItems = 20;

    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly PageIndexStore store;
    private readonly CancellationToken cancel;
    private readonly bool dumpKeys;

    // Captured on the main thread.
    private readonly ItemStack[] stacks;
    private readonly List<GridRecipe> recipeList;
    private readonly GridRecipe[] gridRecipes;
    private readonly LayeredVoxelRecipe[] forming;
    private readonly LayeredVoxelRecipe[] smithing;
    private readonly AlloyRecipe[] alloys;
    private readonly HandbookCodeIdentity codes;
    private readonly PageFactReader reader;
    private readonly PageGroupedItems grouped;
    private readonly string patches;
    private readonly TagSet flux;

    // Made by Restore; one entry per item.
    private string[] keys = Array.Empty<string>();
    private List<ItemStack>[] stacksOf = Array.Empty<List<ItemStack>>();
    private PageUnknown[] unknown = Array.Empty<PageUnknown>();
    private ulong?[] fingerprints = Array.Empty<ulong?>();
    private PageFacts?[] facts = Array.Empty<PageFacts?>();
    private int[] itemOfStack = Array.Empty<int>();
    private PageFactsCache? cache;
    private readonly List<int> missing = new();
    private PageRecipe[] recipes = Array.Empty<PageRecipe>();
    private readonly List<PageFormingRecipe> formed = new();
    private readonly HashSet<string> smithed = new(StringComparer.Ordinal);
    private readonly List<PageAlloy> alloyed = new();
    private readonly Dictionary<string, string> ingotMetals = new(StringComparer.Ordinal);
    private readonly HashSet<string> unreviewedEquality = new(StringComparer.Ordinal);
    private PageIngredientResult? matches;
    private string tableName = "";
    private bool createdByUnknown;

    // Made by Ask.
    private readonly List<(ItemStack Stack, int Recipe)> groupQuestions = new();
    private bool[] groupedItems = Array.Empty<bool>();
    private PageFactReader.Collected? collected;
    private int nextMissing, nextStack, nextGroupItem, nextGroupQuestion;
    private int failures;

    public PageIndexBuild(ICoreClientAPI capi, ILogger logger, HandbookOnceLog once, PageIndexStore store, ItemStack[] stacks, bool dumpKeys,
        CancellationToken cancel)
    {
        this.capi = capi;
        this.logger = logger;
        this.once = once;
        this.store = store;
        this.stacks = stacks;
        this.dumpKeys = dumpKeys;
        this.cancel = cancel;
        recipeList = capi.World.GridRecipes;
        gridRecipes = recipeList.ToArray();
        forming = capi.GetKnappingRecipes().Cast<LayeredVoxelRecipe>().Concat(capi.GetClayformingRecipes()).ToArray();
        smithing = capi.GetSmithingRecipes().ToArray<LayeredVoxelRecipe>();
        alloys = capi.GetMetalAlloys().ToArray();
        codes = HandbookCodeIdentity.Capture(capi);
        reader = new PageFactReader(capi, Failed);
        grouped = PageGroupedItems.Bind();
        patches = PageCodeReview.PatchState();
        flux = PageFactReader.FluxNow;
    }

    /// <summary>Whether another mod patched something the index relies on since it was started: make it again.</summary>
    public bool IsStale => patches != PageCodeReview.PatchState();

    /// <summary>Whether <see cref="Ask"/> has something to do.</summary>
    public bool HasQuestions => missing.Count > 0 || grouped.Active;

    /// <summary>Whether the facts of some items were not saved (reading them can wait until the pages are built).</summary>
    public bool HasMissingFacts => missing.Count > 0;

    /// <summary>Time <see cref="Restore"/> took.</summary>
    public long RestoreMs { get; private set; }

    /// <summary>Main thread time <see cref="Ask"/> took.</summary>
    public long AskMs { get; private set; }

    /// <summary>Time the reverse maps took: the recipes', then the facts'.</summary>
    public (long Recipes, long Model) MapsMs { get; private set; }

    /// <summary>Time <see cref="Save"/> took.</summary>
    public long SaveMs { get; private set; }

    /// <summary>What this load did; complete after <see cref="Finish"/>.</summary>
    public HandbookPageIndexCounts Counts { get; private set; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    // ---------- worker: what is saved ----------

    /// <summary>Fingerprints every item, takes the saved facts that still hold, and finds what fits the recipes' ingredients. Worker.</summary>
    public void Restore()
    {
        long started = Stopwatch.GetTimestamp();
        var review = new PageCodeReview(codes);
        var hasher = new PageFactHasher(capi.World, codes, HandbookTagTable.Create(capi.CollectibleTagRegistry));
        GroupStacks();
        Fingerprint(review, hasher);

        var owners = keys.Select(PageKey.Owner).ToHashSet(StringComparer.Ordinal);
        store.Clean(owners);
        cache = store.LoadFacts(owners);
        for (int i = 0; i < keys.Length; i++)
        {
            facts[i] = fingerprints[i] is { } fingerprint ? cache.Find(keys[i], fingerprint) : null;
            if (facts[i] is null)
            {
                missing.Add(i);
            }
        }
        if (missing.Count is > 0 and <= 1000)
        {
            logger.VerboseDebug("Page index: Facts not on disk: {0}{1}.", string.Join(", ", missing.Take(NamedItems).Select(i => keys[i])),
                missing.Count > NamedItems ? " and " + (missing.Count - NamedItems) + " more" : "");
        }
        ReadRecipes(review, hasher);
        createdByUnknown = review.CreatedByUnknown;
        Report(review);
        RestoreMs = Ms(started);
    }

    private void GroupStacks()
    {
        var numbers = new Dictionary<CollectibleObject, int>(ReferenceEqualityComparer.Instance);
        var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var lists = new List<List<ItemStack>>();
        var names = new List<string>();
        itemOfStack = new int[stacks.Length];
        for (int i = 0; i < stacks.Length; i++)
        {
            if (stacks[i]?.Collectible is not { Code: not null } collectible)
            {
                throw new InvalidOperationException("the handbook's stack list has an entry without an item");
            }
            if (!numbers.TryGetValue(collectible, out int number))
            {
                string key = KeyOf(collectible);
                if (!byKey.TryGetValue(key, out number))
                {
                    byKey[key] = number = names.Count;
                    names.Add(key);
                    lists.Add(new List<ItemStack>(1));
                }
                numbers[collectible] = number;
            }
            itemOfStack[i] = number;
            lists[number].Add(stacks[i]);
        }
        keys = names.ToArray();
        stacksOf = lists.ToArray();
        unknown = new PageUnknown[keys.Length];
        fingerprints = new ulong?[keys.Length];
        facts = new PageFacts?[keys.Length];
        groupedItems = new bool[keys.Length];
    }

    private void Fingerprint(PageCodeReview review, PageFactHasher hasher)
    {
        var traceRoot = new HandbookFingerprint();
        HandbookKeyTrace? trace = dumpKeys ? new HandbookKeyTrace(traceRoot) : null;
        trace?.BeginSection("items", "item");
        for (int i = 0; i < keys.Length; i++)
        {
            CheckCancel(i);
            CollectibleObject collectible = stacksOf[i][0].Collectible;
            try
            {
                string text = PageFactHasher.Text(collectible);
                PageReviewResult result = review.Review(collectible, stacksOf[i], text);
                unknown[i] = result.Unknown;
                var fp = new HandbookFingerprint();
                hasher.Add(fp, collectible, stacksOf[i], result, text);
                fingerprints[i] = fp.GetHash();
                if (trace is not null)
                {
                    trace.BeginEntry(keys[i]);
                    hasher.Add(traceRoot, collectible, stacksOf[i], result, text, trace.Part);
                    trace.EndEntry();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Its page needs the full list and it is on every page.
                unknown[i] = (PageUnknown)uint.MaxValue;
                fingerprints[i] = null;
                Failed(keys[i] + " (fingerprint)", ex);
            }
        }
        foreach (CollectibleObject collectible in capi.World.Collectibles)
        {
            if (collectible?.Code is null)
            {
                continue;
            }
            if (review.EqualityUnknown(collectible))
            {
                unreviewedEquality.Add(KeyOf(collectible));
            }
            if (collectible is ItemIngot && collectible.Variant?["metal"] is { } metal)
            {
                ingotMetals[KeyOf(collectible)] = metal;
            }
        }
        trace?.EndSection();
        store.WriteKeyDump(trace is null ? null : writer => trace.Write(writer, traceRoot.GetHash(),
            new[] { "page index: " + keys.Length + " items, logic " + PageFactHasher.LogicVersion }));
    }

    // ---------- worker: recipes ----------

    private readonly record struct IngredientKey(EnumItemClass Type, string? Code, string Allowed, string Skip, EnumRecipeMatchType Matching,
        ComplexTagCondition<TagSet> Tags);

    private void ReadRecipes(PageCodeReview review, PageFactHasher hasher)
    {
        var numbers = new Dictionary<IngredientKey, int>();
        var byHash = new Dictionary<ulong, int>();
        var ingredients = new List<PageIngredient>();
        var askable = new List<CraftingRecipeIngredient>();

        int NumberOf(CraftingRecipeIngredient ingredient)
        {
            // Matching of its own, or changed by a mod: nobody read it.
            if (review.MatchingUnknown || !PageCodeReview.IsGame(ingredient.GetType().Assembly))
            {
                return PageRecipes.UnknownIngredient;
            }
            var key = new IngredientKey(ingredient.Type, ingredient.Code?.ToString(), Join(ingredient.AllowedVariants), Join(ingredient.SkipVariants),
                ingredient.MatchingType, ingredient.Tags);
            if (!numbers.TryGetValue(key, out int number))
            {
                ulong hash = hasher.IngredientHash(ingredient);
                if (!byHash.TryGetValue(hash, out number))
                {
                    byHash[hash] = number = ingredients.Count;
                    ingredients.Add(new PageIngredient(hash, ingredient.Type == EnumItemClass.Block,
                        ingredient.MatchingType is EnumRecipeMatchType.Wildcard or EnumRecipeMatchType.NamedWildcard
                            ? HandbookPrefixIndex<CollectibleObject>.LiteralPrefix(ingredient.Code?.Path)
                            : ""));
                    askable.Add(ingredient);
                }
                numbers[key] = number;
            }
            return number;
        }

        recipes = new PageRecipe[gridRecipes.Length];
        for (int i = 0; i < gridRecipes.Length; i++)
        {
            CheckCancel(i);
            recipes[i] = ReadRecipe(gridRecipes[i], i, NumberOf);
        }
        foreach (LayeredVoxelRecipe recipe in forming)
        {
            CraftingRecipeIngredient? ingredient = recipe.Ingredient;
            if (ingredient is null)
            {
                continue;
            }
            string? exact = ingredient.MatchingType == EnumRecipeMatchType.Exact && ingredient.Code is { } code
                ? PageKey.Of(ingredient.Type == EnumItemClass.Block, code.ToString())
                : null;
            // An exact ingredient is compared by its item, whose code may accept others.
            int number = exact is null ? NumberOf(ingredient) : 0;
            if (exact is not null && unreviewedEquality.Contains(exact))
            {
                (exact, number) = (null, PageRecipes.UnknownIngredient);
            }
            foreach (string output in KeysOf(recipe.Output))
            {
                formed.Add(new PageFormingRecipe(output, exact, number));
            }
        }
        foreach (LayeredVoxelRecipe recipe in smithing)
        {
            smithed.UnionWith(KeysOf(recipe.Output));
        }
        foreach (AlloyRecipe alloy in alloys)
        {
            string[] into = (alloy.Ingredients ?? Array.Empty<MetalAlloyIngredient>()).SelectMany(KeysOf).Distinct(StringComparer.Ordinal).ToArray();
            foreach (string output in KeysOf(alloy.Output))
            {
                alloyed.Add(new PageAlloy(output, into));
            }
        }

        var items = new PageMatchItem[keys.Length];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = new PageMatchItem(keys[i], hasher.MatchHash(stacksOf[i][0].Collectible));
        }
        var matchingKey = new HandbookFingerprint();
        foreach (string code in review.MatchingCodes())
        {
            matchingKey.Add(code);
        }
        ulong matching = matchingKey.GetHash();
        tableName = PageIngredientTable.NameFor(matching, items);
        // Bare stacks do: what fits a wildcard or a tag depends on the code and the tags only (CraftingRecipeIngredient, VS 1.22.7).
        matches = PageIngredients.Match(matching, items, ingredients, store.LoadTable(tableName),
            (item, ingredient) => askable[ingredient].SatisfiesAsIngredient(new ItemStack(stacksOf[item][0].Collectible), checkStackSize: false), cancel);
        int unmatched = matches.Matches.Count(m => m is null);
        if (unmatched > 0 && once.First("page-index-ingredients"))
        {
            logger.Warning("Page index: Matching {0} recipe ingredients failed; pages with those recipes are built from the full list.", unmatched);
        }
    }

    private PageRecipe ReadRecipe(GridRecipe? recipe, int position, System.Func<CraftingRecipeIngredient, int> numberOf)
    {
        // A null entry breaks every page in vanilla too: showing it everywhere keeps that so.
        if (recipe is null)
        {
            return new PageRecipe(null, null, null, Anywhere: true);
        }
        bool anywhere = !PageCodeReview.IsGame(recipe.GetType().Assembly);
        if (!recipe.ShowInCreatedBy && !anywhere)
        {
            return default;
        }
        var made = new List<string>(1);
        List<int>? wildcards = null;
        void Makes(IRecipeOutput? output)
        {
            ItemStack? resolved = Resolved(output);
            foreach (string key in KeysOf(output))
            {
                if (!made.Contains(key))
                {
                    made.Add(key);
                }
                anywhere |= unreviewedEquality.Contains(key);
            }
            if (grouped.Active && resolved is not null)
            {
                groupQuestions.Add((resolved, position));
            }
        }
        Makes(recipe.Output);
        foreach (CraftingRecipeIngredient? ingredient in recipe.ResolvedIngredients ?? Array.Empty<CraftingRecipeIngredient?>())
        {
            if (ingredient is null)
            {
                continue;
            }
            if (ingredient.ReturnedStack is { } returned)
            {
                Makes(returned);
            }
            if (ingredient.MatchingType != EnumRecipeMatchType.Exact)
            {
                (wildcards ??= new List<int>()).Add(numberOf(ingredient));
            }
        }
        return new PageRecipe(made.Count > 0 ? made[0] : null, made.Count > 1 ? made.GetRange(1, made.Count - 1) : null,
            wildcards?.Distinct().ToArray(), Anywhere: anywhere);
    }

    /// <summary>The item <paramref name="output"/> names, and the one it stands for when a mod made that another.</summary>
    private static IEnumerable<string> KeysOf(IRecipeOutput? output)
    {
        (EnumItemClass type, AssetLocation? code) = output switch
        {
            JsonItemStack json => (json.Type, json.Code),
            CraftingRecipeIngredient ingredient => (ingredient.Type, ingredient.Code),
            _ => (EnumItemClass.Item, null),
        };
        string? named = code is null ? null : PageKey.Of(type == EnumItemClass.Block, code.ToString());
        if (named is not null)
        {
            yield return named;
        }
        if (Resolved(output)?.Collectible is { Code: not null } collectible && KeyOf(collectible) is { } actual && actual != named)
        {
            yield return actual;
        }
    }

    /// <summary>The stack of an output, read from its field: the getter of an ingredient resolves and writes, for the main thread only.</summary>
    private static ItemStack? Resolved(IRecipeOutput? output) => output switch
    {
        JsonItemStack json => json.ResolvedItemstack,
        CraftingRecipeIngredient ingredient => HandbookComponentScan.ResolvedField is { } field ? field(ingredient) : null,
        _ => null,
    };

    /// <summary>Tells, once per game session, which mods' code makes pages slower because nobody reviewed it. Not an error.</summary>
    private void Report(PageCodeReview review)
    {
        foreach (string patch in review.UnreviewedPatches)
        {
            if (once.First("page-index-patch:" + patch))
            {
                logger.Notification("Page index: Not reviewed, items it may change are looked at for every page (this is not an error): {0}.", patch);
            }
        }
        foreach ((string name, PageUnknown fact) in review.UnreviewedOverrides)
        {
            if (once.First("page-index-override:" + name))
            {
                logger.VerboseDebug("Page index: {0} is not reviewed, so {1} is unknown for its items.", name, fact);
            }
        }
    }

    // ---------- main thread: what is not saved ----------

    /// <summary>Asks the game for the missing facts, one handbook stack at a time, until <paramref name="deadline"/> (a
    /// <see cref="Stopwatch"/> timestamp). Main thread. True: everything is there.</summary>
    public bool Ask(long deadline)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            while (AskNext())
            {
                if (Stopwatch.GetTimestamp() >= deadline)
                {
                    return false;
                }
            }
            return true;
        }
        finally
        {
            askTicks += Stopwatch.GetTimestamp() - started;
            AskMs = askTicks * 1000 / Stopwatch.Frequency;
        }
    }

    private long askTicks;

    /// <summary>One question; false: there was none left.</summary>
    private bool AskNext()
    {
        if (nextMissing < missing.Count)
        {
            int item = missing[nextMissing];
            collected ??= new PageFactReader.Collected(unknown[item]);
            reader.Read(collected, stacksOf[item][nextStack++]);
            if (nextStack == stacksOf[item].Count)
            {
                facts[item] = collected.ToFacts();
                if (collected.Complete && fingerprints[item] is { } fingerprint)
                {
                    cache!.Add(keys[item], fingerprint, facts[item]!);
                }
                collected = null;
                nextStack = 0;
                nextMissing++;
            }
            return true;
        }
        if (!grouped.Active)
        {
            return false;
        }
        // OverhaulLib decides from its own settings: asked at every load, never saved.
        if (nextGroupItem < groupedItems.Length)
        {
            groupedItems[nextGroupItem] = stacksOf[nextGroupItem].Exists(s => grouped.IsGrouped(s));
            nextGroupItem++;
            return true;
        }
        if (nextGroupQuestion < groupQuestions.Count)
        {
            (ItemStack stack, int recipe) = groupQuestions[nextGroupQuestion++];
            if (!recipes[recipe].Grouped && grouped.IsGrouped(stack))
            {
                recipes[recipe] = recipes[recipe] with { Grouped = true };
            }
            return true;
        }
        return false;
    }

    private void Failed(string what, Exception ex)
    {
        if (failures++ == 0 && once.First("page-index-question"))
        {
            logger.Warning("Page index: Reading {0} failed; the item is looked at for every page: {1}", what, ex.Message);
        }
        else
        {
            logger.VerboseDebug("Page index: Reading {0} failed: {1}", what, ex.Message);
        }
    }

    // ---------- worker: the maps ----------

    /// <summary>Makes the reverse maps. Worker.</summary>
    public PageIndexResult Finish()
    {
        cancel.ThrowIfCancellationRequested();
        long started = Stopwatch.GetTimestamp();
        PageRecipes map = PageRecipes.Build(recipes);
        long recipesMs = Ms(started);
        started = Stopwatch.GetTimestamp();
        var items = new PageItem[keys.Length];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = new PageItem(keys[i], facts[i]!, groupedItems[i], Always: stacksOf[i][0].Collectible.Tags.Overlaps(flux));
        }
        var model = new PageIndexModel(new PageIndexInput
        {
            Stacks = itemOfStack,
            Items = items,
            Recipes = map,
            IngredientMatches = matches!.Matches,
            Forming = formed,
            Smithed = smithed,
            Alloys = alloyed,
            IngotMetals = ingotMetals,
            UnreviewedEquality = unreviewedEquality,
        });
        MapsMs = (recipesMs, Ms(started));
        Counts = new HandbookPageIndexCounts(model.ItemCount, model.StackCount, model.ItemCount - missing.Count, missing.Count, model.UnknownStacks,
            model.AlwaysStacks, matches.Matches.Length, matches.Matches.Length - matches.Restored, matches.Tests, map.Count);
        return new PageIndexResult(model, stacks, stacksOf, recipeList, gridRecipes, createdByUnknown, grouped);
    }

    /// <summary>Writes what changed. Worker; also after a cancelled <see cref="Ask"/>: what was asked is not asked again.</summary>
    public void Save()
    {
        long started = Stopwatch.GetTimestamp();
        if (cache is not null)
        {
            store.SaveFacts(cache);
        }
        if (matches is { Changed: true })
        {
            store.SaveTable(tableName, matches.Table);
        }
        SaveMs = Ms(started);
    }

    private void CheckCancel(int i)
    {
        if ((i & 0xFF) == 0)
        {
            cancel.ThrowIfCancellationRequested();
        }
    }

    public static string KeyOf(CollectibleObject collectible) => PageKey.Of(collectible.ItemClass == EnumItemClass.Block, collectible.Code.ToString());

    private static string Join(string[]? values) => values is null ? "" : string.Join('\u0001', values);

    private static long Ms(long since) => (Stopwatch.GetTimestamp() - since) * 1000 / Stopwatch.Frequency;
}
