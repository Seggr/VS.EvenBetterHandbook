using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Vanilla;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// The recipe stage's worker (DES-0003 step 2; runtime glue): vanilla's <c>onCreatePagesAsync</c> recipe part, run like vanilla OFF the
/// main thread (vanilla ran it in <c>LoadPages_Async</c> on a pool thread), in vanilla's sequence: the pie recipes (vanilla
/// <c>BlockPie.GetHandbookRecipes</c>, ObjectCache <c>handbookpierecipes</c>), then per meal recipe (cooking recipes without
/// <c>CooksInto</c>) and per pie recipe the page (<c>GuiHandbookMealRecipePage</c>) and the matched ingredient stacks (ObjectCache
/// <c>valstacksbying-&lt;code&gt;</c>, vanilla's <c>CreateCachedMealRecipeStacks</c>). Everything that touches the ObjectCache or the index
/// is handed to the main thread through a queue (<see cref="Message"/>): the main thread writes the cache entries (so no game code
/// reading the ObjectCache on the main thread races a write) before it lists each page.
/// <para>
/// The ingredient matching is vanilla's <c>CreateCachedMealRecipeStacks</c> body done here (same calls, same order: per ingredient
/// <c>Resolve</c>, <c>GetMatchingStack</c> on every handbook stack, <c>ItemStack.Clone</c>, <c>BlockLiquidContainerBase.GetContainableProps</c>,
/// the null entry for an optional ingredient, the key <c>ingredient.Clone()</c>), so it can be incremental: with the handbook cache's stack
/// fingerprints and the stored matches (<see cref="HandbookValstacksPlanner"/>), an ingredient whose definition is unchanged takes its
/// stored matches for every stack whose fingerprint is known and matches only the other stacks; the result (the same dictionary, same
/// order, copies of the live stacks) is what the full matching gives. Only vanilla's method itself is skipped: when another mod patches
/// it (or the internal <c>Resolve</c> is not found), vanilla's method is called instead (no cache; under <c>lock (capi.ObjectCache)</c>, as
/// A Culinary Artillery does) and its foreign owners are logged once. Keys already in the ObjectCache (a rebuild) are left as they are,
/// like vanilla's <c>GetOrCreate</c>.
/// </para>
/// </summary>
internal sealed class HandbookRecipeStage
{
    /// <summary>The source text vanilla passes to <c>Resolve</c>.</summary>
    private const string ResolveSource = "handbook meal recipes";

    /// <summary>What the worker needs, read on the main thread when the stage starts.</summary>
    public sealed record Input(long BuildId, ItemStack[] AllStacks, List<CookingRecipe> Meals, CookingRecipe[]? ExistingPies,
        HashSet<string> ExistingKeys, HandbookStackFingerprints? Prints, HandbookValstacksCache? Cache, ulong? MatchingKey, bool VanillaMatching,
        AcaInput? Aca = null);

    /// <summary>
    /// The A Culinary Artillery pre-fill (TODO-0025; <see cref="AcaHandbookCompat"/>): ACA's resolve, the recipes its page list postfix
    /// makes ObjectCache entries for (its order), and the pre-fill's own matching cache with its key (null: matched in full, not stored).
    /// </summary>
    public sealed record AcaInput(Action<CookingRecipeIngredient, IWorldAccessor, string> Resolve, List<CookingRecipe> Recipes,
        HandbookValstacksCache? Cache, ulong? MatchingKey);

    /// <summary>What the worker hands to the main thread, in order.</summary>
    public abstract record Message(long BuildId);

    /// <summary>
    /// An ObjectCache entry ACA's page list postfix would make (TODO-0025), matched as it does: put in place with <c>GetOrCreate</c> (an
    /// existing entry is kept) before the foreign pass, so ACA's <c>GetOrCreate</c> finds it.
    /// </summary>
    public sealed record Prefill(long BuildId, string Key, Dictionary<CookingRecipeIngredient, HashSet<ItemStack>> Valstacks) : Message(BuildId);

    /// <summary>The pie recipes (first message). <paramref name="Created"/>: made now (the main thread puts them into the ObjectCache).</summary>
    public sealed record PieRecipes(long BuildId, CookingRecipe[] Recipes, bool Created, Exception? Error) : Message(BuildId);

    /// <summary>
    /// One recipe's page with its matched ingredient stacks for the ObjectCache (<paramref name="Valstacks"/>; null: nothing to store, e.g.
    /// the key existed already or vanilla's method stored it). <paramref name="Error"/>: the page or the matching failed (no page).
    /// </summary>
    public sealed record Recipe(long BuildId, CookingRecipe Source, bool Pie, GuiHandbookMealRecipePage? Page, string Key,
        Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>? Valstacks, Exception? Error) : Message(BuildId);

    /// <summary>
    /// The worker ended (last message): its counts and the matching caches to store (null: nothing to store): the meal / pie one and the
    /// ACA pre-fill's.
    /// </summary>
    public sealed record Finished(long BuildId, Stats Counts, HandbookValstacksCache? NewCache, Exception? Error,
        HandbookValstacksCache? NewAcaCache = null) : Message(BuildId);

    /// <summary>The worker's counts and times (ms).</summary>
    public sealed class Stats
    {
        public int Meals { get; set; }
        public int Pies { get; set; }
        public long PieMs { get; set; }
        public long PagesMs { get; set; }
        public long MatchingMs { get; set; }
        public long WorkerMs { get; set; }
        public int RecipesMatched { get; set; }
        public int IngredientsRestored { get; set; }
        public int IngredientsFull { get; set; }
        public int PendingStacks { get; set; }
        public int ExistingKeys { get; set; }
        public bool Vanilla { get; set; }
        public string Cache { get; set; } = "off";
        public bool CacheWritten { get; set; }

        // The ACA pre-fill (TODO-0025).
        public bool Aca { get; set; }
        public int AcaRecipes { get; set; }
        public int AcaPrefilled { get; set; }
        public int AcaSkipped { get; set; }
        public int AcaFailed { get; set; }
        public long AcaMs { get; set; }
        public int AcaRestored { get; set; }
        public int AcaFull { get; set; }
        public string AcaCache { get; set; } = "off";
        public bool AcaCacheWritten { get; set; }
        public string? AcaError { get; set; }
    }

    private readonly ICoreClientAPI capi;
    private readonly ModSystemSurvivalHandbook system;
    private readonly Input input;
    private readonly ConcurrentQueue<Message> queue;
    private readonly CancellationToken cancel;
    private readonly Stats stats = new();

    private HandbookRecipeStage(ICoreClientAPI capi, ModSystemSurvivalHandbook system, Input input, ConcurrentQueue<Message> queue, CancellationToken cancel)
    {
        this.capi = capi;
        this.system = system;
        this.input = input;
        this.queue = queue;
        this.cancel = cancel;
    }

    /// <summary>
    /// The foreign Harmony owners on vanilla's <c>CreateCachedMealRecipeStacks</c> (main thread): when there are any, the stage calls
    /// vanilla's method (no cache), so their patches run.
    /// </summary>
    public static IReadOnlyList<string> CacheMethodOwners()
    {
        if (VanillaHandbook.CacheMealStacksMethod is not { } method || HarmonyLib.Harmony.GetPatchInfo(method) is not { } info)
        {
            return Array.Empty<string>();
        }
        return HandbookPatchOwners.Foreign(info.Owners, EvenBetterHandbookModSystem.HarmonyId);
    }

    /// <summary>Runs the stage (worker thread). Every outcome ends with a <see cref="Finished"/> message (unless cancelled).</summary>
    public static void Run(ICoreClientAPI capi, ModSystemSurvivalHandbook system, Input input, ConcurrentQueue<Message> queue, CancellationToken cancel)
        => new HandbookRecipeStage(capi, system, input, queue, cancel).Run();

    private void Run()
    {
        var watch = Stopwatch.StartNew();
        HandbookValstacksCache? newCache = null;
        HandbookValstacksCache? newAcaCache = null;
        Exception? failure = null;
        try
        {
            stats.Vanilla = input.VanillaMatching;
            // Vanilla: the meal recipes, then GetOrCreate("handbookpierecipes"), then the pie recipes. The pie recipes are made first here
            // (neither depends on the other) so the main thread can store them before any item page could be composed.
            CookingRecipe[] pies;
            if (input.ExistingPies is { } existing)
            {
                pies = existing;
                queue.Enqueue(new PieRecipes(input.BuildId, pies, false, null));
            }
            else
            {
                long started = Stopwatch.GetTimestamp();
                Exception? error = null;
                try
                {
                    pies = BlockPie.GetHandbookRecipes(capi, input.AllStacks)?.ToArray() ?? Array.Empty<CookingRecipe>();
                }
                catch (Exception ex)
                {
                    pies = Array.Empty<CookingRecipe>();
                    error = ex;
                }
                stats.PieMs = Ms(Stopwatch.GetTimestamp() - started);
                queue.Enqueue(new PieRecipes(input.BuildId, pies, error is null, error));
            }
            stats.Meals = input.Meals.Count;
            stats.Pies = pies.Length;

            HandbookValstacksPlanner? planner = null;
            if (!input.VanillaMatching && input.Prints is { } prints && input.MatchingKey is { } key
                && prints.Fingerprints.Length == input.AllStacks.Length)
            {
                planner = new HandbookValstacksPlanner(input.Cache, key, prints.Fingerprints);
                stats.Cache = input.Cache is null ? "none" : planner.CacheUsable ? "used" : "stale";
                stats.PendingStacks = planner.CacheUsable ? planner.PendingStacks.Count : input.AllStacks.Length;
            }
            // The cache is stored only when every recipe was matched here (nothing left to vanilla or to an existing ObjectCache entry).
            bool complete = planner is not null;
            var results = new List<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)>();
            var done = new HashSet<string>(StringComparer.Ordinal);

            foreach (CookingRecipe recipe in input.Meals)
            {
                if (cancel.IsCancellationRequested || capi.IsShuttingDown)
                {
                    return;
                }
                complete &= Process(recipe, pie: false, planner, results, done);
            }
            foreach (CookingRecipe recipe in pies)
            {
                if (cancel.IsCancellationRequested || capi.IsShuttingDown)
                {
                    return;
                }
                complete &= Process(recipe, pie: true, planner, results, done);
            }
            if (complete && planner is not null && input.MatchingKey is { } matchingKey)
            {
                HandbookValstacksCache built = planner.Build(matchingKey, results);
                newCache = HandbookValstacksCache.ContentEquals(built, input.Cache) ? null : built;
                stats.CacheWritten = newCache is not null;
            }
            if (input.Aca is { } aca)
            {
                // Every key the meal and pie part took (or the game's cache held) is ACA's GetOrCreate's to find, not to make.
                var taken = new HashSet<string>(input.ExistingKeys, StringComparer.Ordinal);
                foreach (CookingRecipe meal in input.Meals)
                {
                    taken.Add(VanillaHandbook.ValstacksKeyPrefix + meal?.Code);
                }
                foreach (CookingRecipe pie in pies)
                {
                    taken.Add(VanillaHandbook.ValstacksKeyPrefix + pie?.Code);
                }
                newAcaCache = RunAca(aca, taken);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        stats.WorkerMs = watch.ElapsedMilliseconds;
        if (!cancel.IsCancellationRequested)
        {
            queue.Enqueue(new Finished(input.BuildId, stats, newCache, failure, newAcaCache));
        }
    }

    /// <summary>
    /// The ACA pre-fill (TODO-0025): per recipe of ACA's sequence, in its order, the entry its <c>CreateCachedMealRecipeStacks</c> would make
    /// (none for a recipe without ingredients; a key already taken, by the meal / pie part, the game's cache or an earlier recipe of the
    /// sequence, is skipped like its <c>GetOrCreate</c> would find it), matched like it does: ACA's resolve, vanilla's matching body (with
    /// the pre-fill's own incremental cache). A recipe whose matching fails is left to ACA. Returns the pre-fill's cache to store, or null.
    /// </summary>
    private HandbookValstacksCache? RunAca(AcaInput aca, HashSet<string> taken)
    {
        long started = Stopwatch.GetTimestamp();
        stats.Aca = true;
        stats.AcaRecipes = aca.Recipes.Count;
        HandbookValstacksPlanner? planner = null;
        if (input.Prints is { } prints && aca.MatchingKey is { } key && prints.Fingerprints.Length == input.AllStacks.Length)
        {
            planner = new HandbookValstacksPlanner(aca.Cache, key, prints.Fingerprints);
            stats.AcaCache = aca.Cache is null ? "none" : planner.CacheUsable ? "used" : "stale";
        }
        bool complete = planner is not null;
        var results = new List<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)>();
        try
        {
            foreach (CookingRecipe recipe in aca.Recipes)
            {
                if (cancel.IsCancellationRequested || capi.IsShuttingDown)
                {
                    return null;
                }
                if (recipe?.Ingredients is null)
                {
                    continue;
                }
                string entryKey = VanillaHandbook.ValstacksKeyPrefix + recipe.Code;
                if (!taken.Add(entryKey))
                {
                    if (input.ExistingKeys.Contains(entryKey))
                    {
                        // A rebuild: ACA's entry of the last build is still there; the cache would miss it.
                        complete = false;
                    }
                    stats.AcaSkipped++;
                    continue;
                }
                Dictionary<CookingRecipeIngredient, HashSet<ItemStack>> valstacks;
                try
                {
                    valstacks = Match(recipe, planner, results, aca.Resolve, acaCounts: true);
                }
                catch (Exception ex)
                {
                    complete = false;
                    stats.AcaFailed++;
                    stats.AcaError ??= recipe.Code + ": " + ex.GetType().Name + ": " + ex.Message;
                    continue;
                }
                stats.AcaPrefilled++;
                queue.Enqueue(new Prefill(input.BuildId, entryKey, valstacks));
            }
            if (complete && planner is not null && aca.MatchingKey is { } matchingKey)
            {
                HandbookValstacksCache built = planner.Build(matchingKey, results);
                HandbookValstacksCache? changed = HandbookValstacksCache.ContentEquals(built, aca.Cache) ? null : built;
                stats.AcaCacheWritten = changed is not null;
                return changed;
            }
            return null;
        }
        finally
        {
            stats.AcaMs = Ms(Stopwatch.GetTimestamp() - started);
        }
    }

    /// <summary>
    /// One recipe: its page, then its matched ingredient stacks (unless the key exists already). Returns false when the recipe keeps the
    /// matching cache from being stored complete (vanilla matched it, or its key existed).
    /// </summary>
    private bool Process(CookingRecipe? recipe, bool pie, HandbookValstacksPlanner? planner,
        List<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)> results, HashSet<string> done)
    {
        if (recipe is null)
        {
            return true;
        }
        string key = VanillaHandbook.ValstacksKeyPrefix + recipe.Code;
        long started = Stopwatch.GetTimestamp();
        GuiHandbookMealRecipePage page;
        try
        {
            // Vanilla onCreatePagesAsync: the page first, then the ingredient cache.
            page = pie
                ? new GuiHandbookMealRecipePage(capi, recipe, 6, isPie: true) { Visible = true }
                : new GuiHandbookMealRecipePage(capi, recipe) { Visible = true };
        }
        catch (Exception ex)
        {
            stats.PagesMs += Ms(Stopwatch.GetTimestamp() - started);
            queue.Enqueue(new Recipe(input.BuildId, recipe, pie, null, key, null, ex));
            return true;
        }
        long matching = Stopwatch.GetTimestamp();
        stats.PagesMs += Ms(matching - started);
        Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>? valstacks = null;
        bool complete = true;
        try
        {
            if (input.VanillaMatching)
            {
                // Another mod patches vanilla's method: vanilla's own (GetOrCreate inside; the main thread locks the ObjectCache too).
                lock (capi.ObjectCache)
                {
                    VanillaHandbook.CreateCachedMealRecipeStacks(system, recipe);
                }
                stats.RecipesMatched++;
                complete = false;
            }
            else if (input.ExistingKeys.Contains(key))
            {
                // Vanilla's GetOrCreate keeps an existing entry (a rebuild: the last build's entries are still there).
                stats.ExistingKeys++;
                complete = false;
            }
            else if (done.Add(key))
            {
                valstacks = Match(recipe, planner, results, VanillaHandbook.ResolveIngredient
                    ?? throw new MissingMethodException("CookingRecipeIngredient", "Resolve"), acaCounts: false);
                stats.RecipesMatched++;
            }
            // A second recipe of the same code: vanilla's GetOrCreate returns the first one's entry; nothing to do.
        }
        catch (Exception ex)
        {
            stats.MatchingMs += Ms(Stopwatch.GetTimestamp() - matching);
            DisposeQuietly(page);
            queue.Enqueue(new Recipe(input.BuildId, recipe, pie, null, key, null, ex));
            return complete;
        }
        stats.MatchingMs += Ms(Stopwatch.GetTimestamp() - matching);
        queue.Enqueue(new Recipe(input.BuildId, recipe, pie, page, key, valstacks, null));
        return complete;
    }

    /// <summary>
    /// Vanilla's <c>CreateCachedMealRecipeStacks</c> factory, incremental: per ingredient (in order) <c>Resolve</c>, then the matched
    /// copies of the handbook stacks in stack order (stored matches for stacks whose fingerprint is known, <c>GetMatchingStack</c> for the
    /// others or for all), the null entry of an optional ingredient, and the clone of the ingredient as key. The ingredients' matches go
    /// into <paramref name="results"/> for the cache (a recipe whose ingredient cannot be hashed is left out: matched in full next time).
    /// <paramref name="resolve"/>: vanilla's <c>Resolve</c> (its patches run), or ACA's reverse patch for the ACA pre-fill
    /// (<paramref name="acaCounts"/>: its counts).
    /// </summary>
    private Dictionary<CookingRecipeIngredient, HashSet<ItemStack>> Match(CookingRecipe recipe, HandbookValstacksPlanner? planner,
        List<(string Code, IReadOnlyList<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)> Ingredients)> results,
        Action<CookingRecipeIngredient, IWorldAccessor, string> resolve, bool acaCounts)
    {
        ItemStack[] all = input.AllStacks;
        var dictionary = new Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>();
        var stored = new List<(ulong Hash, IReadOnlyList<HandbookValstackMatch> Matches)>();
        string code = recipe.Code ?? "";
        bool storable = planner is not null && code.Length > 0;
        // Vanilla dereferences the ingredients as they are (a recipe without them fails, here as there).
        CookingRecipeIngredient[] ingredients = recipe.Ingredients!;
        for (int j = 0; j < ingredients.Length; j++)
        {
            CookingRecipeIngredient ingredient = ingredients[j];
            var set = new HashSet<ItemStack>();
            resolve(ingredient, capi.World, ResolveSource);
            ulong hash = 0;
            bool hashed = false;
            if (planner is not null)
            {
                try
                {
                    hash = IngredientHash(ingredient);
                    hashed = true;
                }
                catch (Exception)
                {
                    storable = false;
                }
            }
            var copies = new Dictionary<int, ItemStack>();
            List<HandbookValstackMatch> matches;
            if (hashed && planner!.TryRestore(code, j, hash, out List<HandbookValstackMatch> known))
            {
                if (acaCounts)
                {
                    stats.AcaRestored++;
                }
                else
                {
                    stats.IngredientsRestored++;
                }
                matches = HandbookValstacksPlanner.Merge(known, MatchStacks(ingredient, all, planner.PendingStacks, copies));
            }
            else
            {
                if (acaCounts)
                {
                    stats.AcaFull++;
                }
                else
                {
                    stats.IngredientsFull++;
                }
                matches = MatchStacks(ingredient, all, null, copies);
            }
            foreach (HandbookValstackMatch match in matches)
            {
                set.Add(copies.TryGetValue(match.Stack, out ItemStack? copy) ? copy : Copy(all[match.Stack], match.StackSize));
            }
            if (ingredient.MinQuantity <= 0)
            {
                set.Add(null!);
            }
            dictionary.Add(ingredient.Clone(), set);
            stored.Add((hash, matches));
        }
        if (storable)
        {
            results.Add((code, stored));
        }
        return dictionary;
    }

    /// <summary>
    /// Vanilla's per-stack matching over <paramref name="indices"/> (null: every stack, in order): <c>GetMatchingStack</c>; a match gives
    /// a clone with the matching recipe stack's size, times the liquid portion when the stack is a liquid (<c>GetContainableProps</c>).
    /// The copies are kept in <paramref name="copies"/> by stack index; returns the matches ascending.
    /// </summary>
    internal static List<HandbookValstackMatch> MatchStacks(CookingRecipeIngredient ingredient, ItemStack[] all, IReadOnlyList<int>? indices,
        Dictionary<int, ItemStack> copies)
    {
        var matches = new List<HandbookValstackMatch>();
        int count = indices?.Count ?? all.Length;
        for (int k = 0; k < count; k++)
        {
            int i = indices is null ? k : indices[k];
            ItemStack stack = all[i];
            CookingRecipeStack? matching = ingredient.GetMatchingStack(stack);
            if (matching is null)
            {
                continue;
            }
            ItemStack copy = stack.Clone();
            copy.StackSize = matching.StackSize;
            WaterTightContainableProps? props = BlockLiquidContainerBase.GetContainableProps(copy);
            if (props is not null)
            {
                copy.StackSize *= (int)(props.ItemsPerLitre * ingredient.PortionSizeLitres);
            }
            copies[i] = copy;
            matches.Add(new HandbookValstackMatch(i, copy.StackSize));
        }
        return matches;
    }

    /// <summary>A stored match made again: a clone of the live stack with the stored size (what the matching gave the same stack).</summary>
    private static ItemStack Copy(ItemStack stack, int size)
    {
        ItemStack copy = stack.Clone();
        copy.StackSize = size;
        return copy;
    }

    /// <summary>
    /// The definition hash of an ingredient as matched (after <c>Resolve</c>): its runtime type, code, quantities, portion size, type name,
    /// and per valid stack (as resolved) its type, code, size, attributes JSON and resolved stack (collectible code, class, size, attributes),
    /// the same for its cooked stack. Whatever the matching reads from the ingredient. Throws on a broken ingredient.
    /// </summary>
    internal static ulong IngredientHash(CookingRecipeIngredient ingredient)
    {
        var fp = new HandbookFingerprint()
            .Add("ebh-ingredient")
            .Add(ingredient.GetType().FullName)
            .Add(ingredient.Code)
            .Add(ingredient.MinQuantity)
            .Add(ingredient.MaxQuantity)
            .Add(ingredient.PortionSizeLitres)
            .Add(ingredient.TypeName);
        CookingRecipeStack[]? valid = ingredient.ValidStacks;
        fp.Add(valid?.Length ?? -1);
        if (valid is not null)
        {
            foreach (CookingRecipeStack? stack in valid)
            {
                AddJsonStack(fp, stack);
                fp.Add(stack?.CookedStack is not null);
                if (stack?.CookedStack is { } cooked)
                {
                    AddJsonStack(fp, cooked);
                }
            }
        }
        return fp.GetHash();
    }

    private static void AddJsonStack(HandbookFingerprint fp, JsonItemStack? stack)
    {
        fp.Add(stack is not null);
        if (stack is null)
        {
            return;
        }
        fp.Add(stack.GetType().FullName)
            .Add((int)stack.Type)
            .Add(stack.Code?.ToString())
            .Add(stack.StackSize)
            .Add(stack.Attributes?.ToString());
        ItemStack? resolved = stack.ResolvedItemstack;
        fp.Add(resolved is not null);
        if (resolved is not null)
        {
            fp.Add((int)resolved.Class)
                .Add(resolved.Collectible?.Code?.ToString())
                .Add(resolved.StackSize)
                .Add(resolved.Attributes?.ToJsonToken());
        }
    }

    // ---------- debug verification ----------

    /// <summary>
    /// The debug verification of the recipe ingredient cache (<c>.debug reloadhandbook verifyrecipes</c>; worker thread): for every recipe
    /// of <paramref name="recipes"/> whose ObjectCache entry is in <paramref name="live"/> (read on the main thread), the full (cold) matching
    /// is done again (vanilla's body, no cache) and compared with the live entry, ingredient by ingredient, matched copies by collectible
    /// code, class, size and attributes in order. Returns the counts and the first differing recipe codes.
    /// </summary>
    /// <paramref name="resolve"/>: the resolve the entries were made with (vanilla's; ACA's reverse patch for ACA's entries).
    public static (int Recipes, int Mismatches, List<string> Codes) Verify(ICoreClientAPI capi, IReadOnlyList<CookingRecipe> recipes, ItemStack[] all,
        IReadOnlyDictionary<string, Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>> live, CancellationToken cancel,
        Action<CookingRecipeIngredient, IWorldAccessor, string> resolve)
    {
        var expected = new Dictionary<string, IReadOnlyList<IReadOnlyList<string?>>>(StringComparer.Ordinal);
        var actual = new Dictionary<string, IReadOnlyList<IReadOnlyList<string?>>>(StringComparer.Ordinal);
        foreach (CookingRecipe recipe in recipes)
        {
            if (cancel.IsCancellationRequested)
            {
                break;
            }
            if (recipe?.Code is not { } code || expected.ContainsKey(code)
                || !live.TryGetValue(VanillaHandbook.ValstacksKeyPrefix + code, out Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>? entry))
            {
                continue;
            }
            var cold = new List<IReadOnlyList<string?>>();
            foreach (CookingRecipeIngredient ingredient in recipe.Ingredients!)
            {
                resolve(ingredient, capi.World, ResolveSource);
                var copies = new Dictionary<int, ItemStack>();
                var texts = new List<string?> { "ingredient:" + ingredient.Code };
                foreach (HandbookValstackMatch match in MatchStacks(ingredient, all, null, copies))
                {
                    texts.Add(Describe(copies[match.Stack]));
                }
                if (ingredient.MinQuantity <= 0)
                {
                    texts.Add(null);
                }
                cold.Add(texts);
            }
            expected[code] = cold;
            var cached = new List<IReadOnlyList<string?>>();
            foreach (KeyValuePair<CookingRecipeIngredient, HashSet<ItemStack>> pair in entry)
            {
                var texts = new List<string?> { "ingredient:" + pair.Key?.Code };
                foreach (ItemStack? stack in pair.Value)
                {
                    texts.Add(stack is null ? null : Describe(stack));
                }
                cached.Add(texts);
            }
            actual[code] = cached;
        }
        (int mismatches, List<string> codes) = HandbookValstacksVerify.Compare(expected, actual);
        return (expected.Count, mismatches, codes);
    }

    /// <summary>A matched copy as comparable text: collectible code, class, size, attributes JSON.</summary>
    private static string Describe(ItemStack stack)
    {
        var sb = new StringBuilder();
        sb.Append(stack.Collectible?.Code?.ToString()).Append('|').Append((int)stack.Class).Append('|').Append(stack.StackSize).Append('|')
            .Append(stack.Attributes?.ToJsonToken());
        return sb.ToString();
    }

    private static void DisposeQuietly(GuiHandbookPage page)
    {
        try
        {
            page.Dispose();
        }
        catch (Exception)
        {
        }
    }

    private static long Ms(long ticks) => ticks * 1000 / Stopwatch.Frequency;
}
