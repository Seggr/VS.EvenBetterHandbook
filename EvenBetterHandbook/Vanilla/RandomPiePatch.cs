using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Gives the pies on handbook pages their ingredients while the recipe stage has not come to them. A page shows a pie by
/// <c>BlockPie.GenerateRandomPie</c>, when it is made and then once a second, with the recipe's ObjectCache entry
/// (<see cref="VanillaHandbook.ValstacksKeyPrefix"/>) or null when there is none yet. In vanilla every entry is there before a page can be
/// opened; here pages open while the build runs. For null the game makes its own list, but A Culinary Artillery's replacement (2.0.0-dev.33)
/// puts null into it for every stack that is not a liquid, does not find the page's item there and throws: the page did not open.
/// <para>
/// A prefix (<see cref="EvenBetterHandbookModSystem.HarmonyId"/>, before all others) fills in that argument with what the recipe stage would
/// make. It asks only the handbook stacks of the items a recipe names, not every stack, so it takes a fraction of the 100 ms and more
/// that a recipe costs the stage. The game's method and other mods' patches on it run as always, with an entry they know. An entry that is there is never
/// touched, and what is made here never goes into the ObjectCache: it is kept until the recipe stage ends.
/// </para>
/// When no pie can be made of a recipe, the pie stays empty (as the game's own answer for a recipe without ingredients) instead of the page
/// not opening, and the reason is logged once. Nothing else is caught.
/// </summary>
internal static class RandomPiePatch
{
    /// <summary>The slots of a pie.</summary>
    private const int Slots = 6;

    private const string ResolveSource = "handbook meal recipes";

    private static readonly MethodInfo? Method = AccessTools.DeclaredMethod(typeof(BlockPie), nameof(BlockPie.GenerateRandomPie));
    private static readonly MethodInfo? PrefixMethod = AccessTools.DeclaredMethod(typeof(RandomPiePatch), nameof(Prefix));

    private static readonly object Gate = new();
    private static readonly Dictionary<(CookingRecipe Recipe, CollectibleObject? Wanted), Dictionary<CookingRecipeIngredient, HashSet<ItemStack?>>> made = new();
    private static ItemStack[]? all;
    private static Dictionary<CollectibleObject, List<int>> byItem = new(ReferenceEqualityComparer.Instance);
    private static ILogger? logger;
    private static HandbookOnceLog? once;

    /// <summary>Whether the prefix is on the game's method now, read from Harmony (another mod may have removed it).</summary>
    public static bool IsPatched()
        => Method is { } method && Harmony.GetPatchInfo(method) is { } info
            && HandbookPatchOwners.HasOwn(info.Prefixes.Select(p => (p?.owner, p?.PatchMethod)), EvenBetterHandbookModSystem.HarmonyId, m => m == PrefixMethod);

    /// <summary>Puts the prefix on unless it is there. Never throws: without it pies on pages are made as without EvenBetterHandbook. Main thread.</summary>
    public static void Install(Harmony harmony, ILogger log, HandbookOnceLog onceLog)
    {
        logger = log;
        once = onceLog;
        try
        {
            if (Method is null || VanillaHandbook.ResolveIngredient is null)
            {
                if (onceLog.First("random-pie-missing"))
                {
                    log.Notification("[EvenBetterHandbook] BlockPie.GenerateRandomPie or CookingRecipeIngredient.Resolve was not found; pages that show pies may not open until the recipes are built.");
                }
                return;
            }
            if (!IsPatched())
            {
                harmony.Patch(Method, prefix: new HarmonyMethod(PrefixMethod) { priority = int.MaxValue });
            }
        }
        catch (Exception ex)
        {
            log.Warning("[EvenBetterHandbook] patching BlockPie.GenerateRandomPie failed; pages that show pies may not open until the recipes are built: {0}", ex);
        }
    }

    /// <summary>EvenBetterHandbook unpatched its Harmony id.</summary>
    public static void OnUnpatched()
    {
        Forget();
        logger = null;
        once = null;
    }

    /// <summary>Drops what was made: every recipe has its ObjectCache entry now, or the world is left.</summary>
    public static void Forget()
    {
        lock (Gate)
        {
            made.Clear();
            byItem.Clear();
            all = null;
        }
    }

    private static bool Prefix(ref ItemStack?[] __result, ICoreAPI api, ref Dictionary<CookingRecipeIngredient, HashSet<ItemStack?>>? cachedValidStacksByIngredient,
        CookingRecipe recipe, ItemStack? ingredientStack)
    {
        if (cachedValidStacksByIngredient is not null || recipe?.Ingredients is null || api is not ICoreClientAPI capi
            || VanillaHandbook.AllStacks(capi) is not { Length: > 0 } stacks)
        {
            return true;
        }
        string? problem;
        try
        {
            Dictionary<CookingRecipeIngredient, HashSet<ItemStack?>> entry = EntryOf(capi, stacks, recipe, ingredientStack?.Collectible);
            problem = ProblemOf(recipe, entry, ingredientStack);
            if (problem is null)
            {
                cachedValidStacksByIngredient = entry;
                return true;
            }
        }
        catch (Exception ex)
        {
            // Only what is done here. The game's method then runs with what it was given.
            if (once?.First("random-pie-failed") == true)
            {
                logger?.Warning("[EvenBetterHandbook] finding the ingredients of the pie {0} before the recipes are built failed; the game looks for them itself: {1}", recipe.Code, ex);
            }
            return true;
        }
        Report(recipe, problem);
        __result = new ItemStack?[Slots];
        return false;
    }

    /// <summary>
    /// The entry of <paramref name="recipe"/>: per ingredient the handbook stacks that fit it, as <see cref="HandbookRecipeStage"/> makes them
    /// (resolved, in stack order, with the size the ingredient asks for, and null when it is optional). The recipe itself is not changed: the
    /// recipe stage may be at it on its thread. <paramref name="wanted"/>: the item of the page. Its stacks are always asked, also when only
    /// another mod's patch makes them fit.
    /// </summary>
    internal static Dictionary<CookingRecipeIngredient, HashSet<ItemStack?>> EntryOf(ICoreClientAPI capi, ItemStack[] stacks, CookingRecipe recipe, CollectibleObject? wanted)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(all, stacks))
            {
                made.Clear();
                byItem = new Dictionary<CollectibleObject, List<int>>(ReferenceEqualityComparer.Instance);
                for (int i = 0; i < stacks.Length; i++)
                {
                    if (stacks[i]?.Collectible is { } item)
                    {
                        (byItem.TryGetValue(item, out List<int>? own) ? own : byItem[item] = new List<int>()).Add(i);
                    }
                }
                all = stacks;
            }
            if (!made.TryGetValue((recipe, wanted), out Dictionary<CookingRecipeIngredient, HashSet<ItemStack?>>? entry))
            {
                entry = new Dictionary<CookingRecipeIngredient, HashSet<ItemStack?>>();
                foreach (CookingRecipeIngredient ingredient in recipe.Ingredients!)
                {
                    CookingRecipeIngredient own = ingredient.Clone();
                    VanillaHandbook.ResolveIngredient!(own, capi.World, ResolveSource);
                    var fitting = new HashSet<ItemStack?>(Fitting(own, stacks, wanted));
                    if (own.MinQuantity <= 0)
                    {
                        fitting.Add(null);
                    }
                    entry.Add(own, fitting);
                }
                made[(recipe, wanted)] = entry;
            }
            return entry;
        }
    }

    /// <summary>
    /// The handbook stacks that fit <paramref name="ingredient"/> (a copy of our own), in their order. The game compares a stack with each
    /// of the ingredient's in turn, hundreds for a mixed pie; only those that name its item, or a wildcard its code fits, can match. So the stacks
    /// of an item are asked with only those left in the ingredient: the first that matches is the same.
    /// </summary>
    private static IEnumerable<ItemStack> Fitting(CookingRecipeIngredient ingredient, ItemStack[] stacks, CollectibleObject? wanted)
    {
        CookingRecipeStack[] valid = ingredient.ValidStacks;
        var candidates = new Dictionary<CollectibleObject, List<CookingRecipeStack>>(ReferenceEqualityComparer.Instance);
        void Add(CollectibleObject? item, CookingRecipeStack stack)
        {
            if (item is null || !byItem.ContainsKey(item))
            {
                return;
            }
            List<CookingRecipeStack> own = candidates.TryGetValue(item, out List<CookingRecipeStack>? known) ? known : candidates[item] = new List<CookingRecipeStack>();
            if (own.Count == 0 || !ReferenceEquals(own[^1], stack))
            {
                own.Add(stack);
            }
        }
        foreach (CookingRecipeStack stack in valid)
        {
            if (stack.Code.Path.Contains('*'))
            {
                foreach (CollectibleObject item in byItem.Keys.Where(i => i.WildCardMatch(stack.Code)))
                {
                    Add(item, stack);
                }
            }
            else
            {
                Add(stack.ResolvedItemstack?.Collectible, stack);
            }
            Add(stack.CookedStack?.ResolvedItemstack?.Collectible, stack);
        }
        if (wanted is not null && byItem.ContainsKey(wanted))
        {
            candidates.TryAdd(wanted, valid.ToList());
        }
        var copies = new Dictionary<int, ItemStack>();
        try
        {
            foreach ((CollectibleObject item, List<CookingRecipeStack> own) in candidates)
            {
                ingredient.ValidStacks = own.ToArray();
                HandbookRecipeStage.MatchStacks(ingredient, stacks, byItem[item], copies);
            }
        }
        finally
        {
            ingredient.ValidStacks = valid;
        }
        return copies.OrderBy(c => c.Key).Select(c => c.Value);
    }

    /// <summary>Why the game cannot make a pie of <paramref name="entry"/> with <paramref name="wanted"/> in it (it would throw), or null.</summary>
    private static string? ProblemOf(CookingRecipe recipe, Dictionary<CookingRecipeIngredient, HashSet<ItemStack?>> entry, ItemStack? wanted)
    {
        foreach ((CookingRecipeIngredient ingredient, HashSet<ItemStack?> fitting) in entry)
        {
            if (ingredient.MinQuantity > 0 && !fitting.Any(s => s is not null))
            {
                return "no handbook stack fits its " + ingredient.Code;
            }
        }
        if (wanted?.Collectible is not { } item)
        {
            return null;
        }
        // The game takes any one of these for the page's item, and looks for that item by its code.
        List<CookingRecipeIngredient> takes = recipe.Ingredients!.Where(i => i.Matches(wanted)).ToList();
        if (takes.Count == 0)
        {
            return "none of its ingredients takes " + item.Code;
        }
        return takes.Find(t => !entry.Any(e => e.Key.Code == t.Code && e.Value.Any(s => s?.Collectible.Code.Equals(item.Code) == true))) is { } without
            ? "no handbook stack of " + item.Code + " fits its " + without.Code
            : null;
    }

    private static void Report(CookingRecipe recipe, string problem)
    {
        if (once?.First("random-pie-empty") == true)
        {
            // The game's method did not run, nor what others patched on it and on what it calls.
            IReadOnlyList<string> skipped = HandbookPatchOwners.Foreign(new[] { Method, AccessTools.DeclaredMethod(typeof(CookingRecipe), nameof(CookingRecipe.Matches)) }
                .SelectMany(m => (m is null ? null : Harmony.GetPatchInfo(m))?.Owners ?? Enumerable.Empty<string>()), EvenBetterHandbookModSystem.HarmonyId);
            logger?.Notification("[EvenBetterHandbook] the pie {0} is shown empty on handbook pages while the recipes are built: {1}{2}. Further ones: VerboseDebug.", recipe.Code, problem,
                skipped.Count == 0 ? "" : " (the patches of " + string.Join(", ", skipped) + " on making pies are not run for it)");
        }
        else if (once?.First("random-pie-empty:" + recipe.Code) == true)
        {
            logger?.VerboseDebug("[EvenBetterHandbook] the pie {0} is shown empty: {1}.", recipe.Code, problem);
        }
    }
}
