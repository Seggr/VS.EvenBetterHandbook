using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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
    internal static readonly AccessTools.FieldRef<CraftingRecipeIngredient, ItemStack?>? ResolvedField = ResolvedFieldRef();

    private readonly ICoreClientAPI capi;
    private readonly IWorldAccessor world;
    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly CancellationToken cancel;
    // The recipe links found (DES-0003 step 4), over the collectible table: the world's collectibles (registry order, as indexed by
    // IndexCollectibles), then any other collectible a link needed (a component source's stack of a collectible not in the world's list;
    // such links name page codes of this load only, so the links are not cached then).
    private readonly List<HandbookComponentRecipe> recipes = new();
    private readonly List<CollectibleObject> table = new();
    private readonly Dictionary<CollectibleObject, int> tableIndex = new(ReferenceEqualityComparer.Instance);
    private bool extraCollectibles;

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
    /// The component cache of a scan (DES-0003 step 4): the fingerprinter of the build's handbook cache load (its collectible fingerprints,
    /// language hashes and patch identities make the key; used under a lock on it), the stored links of the context, if any, the
    /// context's cache folder (null: none) and whether the key's diagnostic dump is written there (<paramref name="KeyDump"/>, config
    /// <c>LogComponentKeyDump</c>, TODO-0036: <see cref="HandbookComponentCacheFormat.KeyDumpFileName"/>; off: the key is made without a
    /// trace and the folder's earlier dumps are deleted).
    /// </summary>
    public sealed record CacheInput(HandbookFingerprinter Fingerprinter, HandbookComponentRecipes? Cached, string? ContextDirectory = null,
        bool KeyDump = false);

    /// <summary>Serializes the key dumps' reads and writes (a rebuild's scan may start while the last dump is still being written).</summary>
    private static readonly object DumpGate = new();

    // The trace of the key being made (TODO-0035), read by the Key* helpers; null outside Key and when the dump is off.
    private HandbookKeyTrace? keyTrace;

    // The tag names of the key being made (TODO-0035), read by the Key* helpers; null outside Key.
    private HandbookTagTable? keyTags;

    /// <summary>
    /// What a scan produced: the frozen index, whether it was made from the component cache, and the links to store (null: nothing to store,
    /// e.g. no key, the cache was used, or a link is not cacheable).
    /// </summary>
    public sealed record Outcome(HandbookComponentIndex Index, bool FromCache, HandbookComponentRecipes? NewCache);

    /// <summary>
    /// Scans every recipe registry for the handbook <paramref name="stacks"/> (their page codes key the index), the meal and pie recipes the
    /// build made pages for and the recipes of the mods' component sources (<paramref name="sourced"/>), and makes the index from the links
    /// found (<see cref="HandbookComponentRecipes.Replay"/>). With <paramref name="cache"/>: the key of every input the links depend on is
    /// made first (<see cref="Key"/>); when the stored links have it, they are replayed over the current page codes instead of scanning
    /// (the same index), else the new links come back to be stored. Returns null when cancelled.
    /// </summary>
    public Outcome? Run(ItemStack[] stacks, IReadOnlyList<CookingRecipe> meals, IReadOnlyList<CookingRecipe> pies,
        IReadOnlyList<SourceRecipe>? sourced = null, CacheInput? cache = null)
    {
        try
        {
            return RunScan(stacks, meals, pies, sourced ?? Array.Empty<SourceRecipe>(), cache);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Time spent making the cache key (ms; 0 without a cache).</summary>
    public long KeyMs { get; private set; }

    private Outcome? RunScan(ItemStack[] stacks, IReadOnlyList<CookingRecipe> meals, IReadOnlyList<CookingRecipe> pies,
        IReadOnlyList<SourceRecipe> sourced, CacheInput? cache)
    {
        if (ResolvedField is null && once.First("components-resolved-field"))
        {
            logger.Notification("[EvenBetterHandbook] CraftingRecipeIngredient.resolvedItemStack was not found; the component index makes grid recipe outputs from their codes.");
        }
        MapPages(stacks);
        IndexCollectibles();
        ulong? key = null;
        if (cache is not null)
        {
            long keyStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            HandbookKeyTrace? trace = null;
            try
            {
                lock (cache.Fingerprinter)
                {
                    var fp = new HandbookFingerprint();
                    trace = cache.KeyDump ? new HandbookKeyTrace(fp) : null;
                    key = Key(fp, trace, cache.Fingerprinter, meals, pies, sourced);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (once.First("components-key-failed"))
                {
                    logger.Notification("[EvenBetterHandbook] the recipe component cache key could not be made; the recipes are scanned in full: {0}", ex.Message);
                }
            }
            finally
            {
                keyTrace = null;
                keyTags = null;
            }
            KeyMs = (System.Diagnostics.Stopwatch.GetTimestamp() - keyStarted) * 1000 / System.Diagnostics.Stopwatch.Frequency;
            List<(string Name, ulong Hash)>? sections = key is not null ? trace?.SectionHashes() : null;
            HandbookKeyTrace.Summary? previous = null;
            if (key is { } traced && trace is not null && cache.ContextDirectory is { } directory)
            {
                previous = DumpKey(directory, trace, traced);
            }
            else if (!cache.KeyDump && cache.ContextDirectory is { } stale)
            {
                DeleteDumps(stale);
            }
            if (key is { } known && cache.Cached is { } cached && cached.Key == known && cached.CollectibleCount == collectibles.Count)
            {
                used.Add("from the component cache: " + cached.Recipes.Count + " recipes");
                Volatile.Write(ref total, cached.Recipes.Count);
                Volatile.Write(ref done, cached.Recipes.Count);
                return new Outcome(Replay(cached), true, null);
            }
            if (key is { } computed && cache.Cached is { } stored)
            {
                LogMiss(stored, computed, cache.KeyDump, previous, sections);
            }
        }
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
        var found = new HandbookComponentRecipes(key ?? 0, collectibles.Count, recipes);
        return new Outcome(Replay(found), false, key is not null && !extraCollectibles ? found : null);
    }

    /// <summary>
    /// The component cache key (DES-0003 step 4): a hash of every input the scan's links depend on, read the way the scan reads them (never
    /// through a lazy getter that writes): the format and the scan's limits; the foreign patches on the methods the scan's results depend on
    /// and every language's hashes (<see cref="HandbookFingerprinter.AddComponentContext"/>); the collectible table (code, class, tags and
    /// the collectible's fingerprint: attributes, properties such as the smelted stack, behaviours, code identity, language of its domains,
    /// i.e. its name); and every recipe the scan reads (ingredients as matched: type, code, matching, variants, tags; outputs as copied),
    /// the meal and pie recipes and the component sources' recipes. Not the handbook stacks: their page codes are applied when the links
    /// are replayed. Throws when an input cannot be read (no cache then). Everything is added to <paramref name="fp"/>, whose hash is the
    /// key; <paramref name="trace"/> (diagnostics, TODO-0035; null: none) splits it into sections (header, patches, lang, collectibles,
    /// then one per recipe registry: grid, smithing, clayforming, knapping, barrel, cooking, meal, pie, alloy, source) and entries without
    /// changing it. Tags enter by name (<see cref="HandbookTagTable"/>): their handles differ between server starts.
    /// </summary>
    private ulong Key(HandbookFingerprint fp, HandbookKeyTrace? trace, HandbookFingerprinter fingerprinter, IReadOnlyList<CookingRecipe> meals,
        IReadOnlyList<CookingRecipe> pies, IReadOnlyList<SourceRecipe> sourced)
    {
        keyTrace = trace;
        HandbookTagTable tagTable = HandbookTagTable.Create(capi.CollectibleTagRegistry);
        keyTags = tagTable;
        trace?.BeginSection("header", "header");
        fp.Add("ebh-components-key").Add(HandbookComponentCacheFormat.FormatVersion).Add(MaxStacksPerIngredient).Add(ResolvedField is not null);
        fingerprinter.AddComponentContext(fp, trace);
        trace?.BeginSection("collectibles", "collectible");
        fp.Add(collectibles.Count);
        for (int i = 0; i < collectibles.Count; i++)
        {
            CheckCancel(i);
            CollectibleObject collectible = collectibles[i];
            string code = collectible.Code.ToString();
            trace?.BeginEntry(code);
            ulong fingerprint = fingerprinter.CollectibleFingerprint(collectible)
                ?? throw new InvalidOperationException("no fingerprint for " + collectible.Code);
            string tags = tagTable.Set(collectible.Tags);
            fp.Add(code).Add((int)collectible.ItemClass).Add(tags).Add(fingerprint);
            if (trace is not null)
            {
                // The memo (made when the load computed the fingerprints) and the fingerprint made now, with its parts' hashes.
                (ulong? fresh, string parts) = fingerprinter.CollectibleFingerprintParts(collectible);
                trace.Detail("fp=" + HandbookFingerprint.ToHex(fingerprint) + " fresh="
                    + (fresh is not { } now ? "none" : now == fingerprint ? "same" : HandbookFingerprint.ToHex(now)) + " " + parts);
                trace.Detail("tags=" + tags);
                trace.EndEntry();
            }
        }
        KeyRegistry(fp, "grid", () => world.GridRecipes, r => RecipeIdentity(r.Name, r.Output), (f, recipe) =>
        {
            keyTrace?.Part("in");
            CraftingRecipeIngredient?[]? slots = recipe.ResolvedIngredients;
            f.Add(slots?.Length ?? -1);
            if (slots is not null)
            {
                var first = new Dictionary<CraftingRecipeIngredient, int>(ReferenceEqualityComparer.Instance);
                for (int s = 0; s < slots.Length; s++)
                {
                    if (slots[s] is not { } ingredient)
                    {
                        f.Add(-2);
                    }
                    else if (first.TryGetValue(ingredient, out int seen))
                    {
                        f.Add(seen);
                    }
                    else
                    {
                        first[ingredient] = s;
                        f.Add(-1);
                        KeyIngredient(f, ingredient);
                    }
                }
            }
            KeyStack(f, OutputStack(recipe.Output), "out");
        });
        KeyRegistry(fp, "smithing", () => capi.GetSmithingRecipes(), r => RecipeIdentity(r.Name, r.RecipeOutput), (f, recipe) => KeyGeneric(f, recipe));
        KeyRegistry(fp, "clayforming", () => capi.GetClayformingRecipes(), r => RecipeIdentity(r.Name, r.RecipeOutput),
            (f, recipe) => KeyGeneric(f, recipe));
        KeyRegistry(fp, "knapping", () => capi.GetKnappingRecipes(), r => RecipeIdentity(r.Name, r.RecipeOutput), (f, recipe) => KeyGeneric(f, recipe));
        KeyRegistry(fp, "barrel", () => capi.GetBarrelRecipes(), r => RecipeIdentity(r.Name, r.RecipeOutput), (f, recipe) => KeyGeneric(f, recipe));
        KeyRegistry(fp, "cooking", () => capi.GetCookingRecipes(), r => r.Code + "->" + (OutputCode(r.CooksInto) ?? "-"), KeyCooking);
        KeyRegistry(fp, "meal", () => meals.ToList(), r => r.Code, KeyCooking);
        KeyRegistry(fp, "pie", () => pies.ToList(), r => r.Code, KeyCooking);
        KeyRegistry(fp, "alloy", () => capi.GetMetalAlloys(), r => OutputCode(r.Output), (f, recipe) =>
        {
            keyTrace?.Part("in");
            MetalAlloyIngredient?[]? ingredients = recipe.Ingredients;
            f.Add(ingredients?.Length ?? -1);
            foreach (MetalAlloyIngredient? ingredient in ingredients ?? Array.Empty<MetalAlloyIngredient>())
            {
                f.Add(ingredient is not null);
                if (ingredient is not null)
                {
                    f.Add((int)ingredient.Type).Add(ingredient.Code?.ToString());
                }
            }
            KeyStack(f, OutputStack(recipe.Output), "out");
        });
        KeyRegistry(fp, "source", () => sourced.ToList(), r => r.Owner + "/" + r.Output?.Collectible?.Code, (f, recipe) =>
        {
            keyTrace?.Part("owner");
            f.Add(recipe.Owner);
            KeyStack(f, recipe.Output, "out");
            keyTrace?.Part("in");
            f.Add(recipe.Inputs.Length);
            foreach (ItemStack input in recipe.Inputs)
            {
                KeyStack(f, input, "in", part: false);
            }
        });
        trace?.EndSection();
        if (tagTable.Unknown > 0 && once.First("components-key-unknown-tags"))
        {
            logger.Warning("Component cache: {0} tag handles had no name in the client's tag registry ({1} tags named); the key uses their numbers, so the cache may miss on the next load.",
                tagTable.Unknown, tagTable.Count);
        }
        return fp.GetHash();
    }

    private void KeyRegistry<T>(HandbookFingerprint fp, string type, Func<List<T>?> read, System.Func<T, string?> identity,
        Action<HandbookFingerprint, T> add)
    {
        List<T>? list;
        try
        {
            list = read();
        }
        catch (Exception)
        {
            // The scan skips a registry that cannot be read: so does the key.
            list = null;
        }
        keyTrace?.BeginSection(type, "recipe " + type);
        fp.Add(type).Add(list is not null);
        if (list is null)
        {
            return;
        }
        fp.Add(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            CheckCancel(i);
            T item = list[i];
            keyTrace?.BeginEntry(item is null ? "(null)" : Identity(identity, item));
            fp.Add(item is not null);
            if (item is not null)
            {
                add(fp, item);
            }
            keyTrace?.EndEntry();
        }
    }

    private void KeyGeneric(HandbookFingerprint fp, IRecipeBase recipe)
    {
        keyTrace?.Part("in");
        var ingredients = recipe.RecipeIngredients?.ToList() ?? new List<IRecipeIngredient>();
        fp.Add(ingredients.Count);
        foreach (IRecipeIngredient? ingredient in ingredients)
        {
            fp.Add(ingredient is not null);
            if (ingredient is not null)
            {
                KeyIngredient(fp, ingredient);
            }
        }
        KeyStack(fp, OutputStack(recipe.RecipeOutput), "out");
    }

    private void KeyCooking(HandbookFingerprint fp, CookingRecipe recipe)
    {
        keyTrace?.Part("in");
        fp.Add(recipe.Code);
        CookingRecipeIngredient?[]? ingredients = recipe.Ingredients;
        fp.Add(ingredients?.Length ?? -1);
        foreach (CookingRecipeIngredient? ingredient in ingredients ?? Array.Empty<CookingRecipeIngredient>())
        {
            CookingRecipeStack?[]? valid = ingredient?.ValidStacks;
            fp.Add(valid?.Length ?? -1);
            foreach (CookingRecipeStack? stack in valid ?? Array.Empty<CookingRecipeStack>())
            {
                fp.Add(stack is not null);
                if (stack is not null)
                {
                    fp.Add((int)stack.Type).Add(stack.Code?.ToString());
                }
            }
        }
        keyTrace?.Part("out");
        fp.Add(recipe.CooksInto is not null);
        if (recipe.CooksInto is not null)
        {
            KeyStack(fp, OutputStack(recipe.CooksInto), "out", part: false);
        }
    }

    /// <summary>
    /// What the scan reads of an ingredient (its runtime type: <c>SatisfiesAsIngredient</c> is virtual); its tag condition by name
    /// (<see cref="HandbookTagTable.Condition"/>, junction included).
    /// </summary>
    private void KeyIngredient(HandbookFingerprint fp, IRecipeIngredientBase ingredient)
    {
        HandbookTagTable tagTable = keyTags ?? throw new InvalidOperationException("no tag table outside the key");
        fp.Add(ingredient.GetType().FullName)
            .Add((int)ingredient.Type)
            .Add(ingredient.Code?.ToString())
            .Add((int)ingredient.MatchingType)
            .Add(ingredient.AllowedVariants is null ? null : Join(ingredient.AllowedVariants))
            .Add(ingredient.SkipVariants is null ? null : Join(ingredient.SkipVariants))
            .Add(tagTable.Condition(ingredient.Tags));
    }

    /// <summary>
    /// A scan-owned stack as the scan reads it: class, collectible code, size, attributes. The key trace gets the part
    /// <paramref name="label"/> (unless <paramref name="part"/> is false: the caller opened one) and, when the stack has attributes, a
    /// detail with its code and attributes.
    /// </summary>
    private void KeyStack(HandbookFingerprint fp, ItemStack? stack, string label, bool part = true)
    {
        if (part)
        {
            keyTrace?.Part(label);
        }
        fp.Add(stack?.Collectible is not null);
        if (stack?.Collectible is null)
        {
            return;
        }
        string? attributes = stack.Attributes?.ToJsonToken();
        fp.Add((int)stack.Class).Add(stack.Collectible.Code?.ToString()).Add(stack.StackSize).Add(attributes);
        if (stack.Attributes is { Count: > 0 })
        {
            keyTrace?.Detail(label + " " + stack.Collectible.Code + " " + attributes);
        }
    }

    /// <summary>A recipe's identity in the key dump: its name and output code (neither read through a lazy getter).</summary>
    private static string RecipeIdentity(AssetLocation? name, IRecipeOutput? output)
        => (name?.ToString() ?? "-") + "->" + (OutputCode(output) ?? "-");

    /// <summary>The code an output names (a plain field or property, never the resolved stack), or null.</summary>
    private static string? OutputCode(IRecipeOutput? output) => output switch
    {
        JsonItemStack json => json.Code?.ToString(),
        CraftingRecipeIngredient ingredient => ingredient.Code?.ToString(),
        _ => null,
    };

    private static string Identity<T>(System.Func<T, string?> identity, T item)
    {
        try
        {
            return identity(item) ?? "-";
        }
        catch (Exception)
        {
            return "(error)";
        }
    }

    /// <summary>
    /// The key dump (TODO-0035): reads the summary of the context's current dump (the last key made there), then writes the new dump on a
    /// pool thread, the current one renamed to <see cref="HandbookComponentCacheFormat.KeyDumpPreviousFileName"/> first. Returns the
    /// earlier summary (null: none or unreadable). A failure is logged once per session at Warning and changes nothing else.
    /// </summary>
    private HandbookKeyTrace.Summary? DumpKey(string directory, HandbookKeyTrace trace, ulong key)
    {
        HandbookKeyTrace.Summary? previous = null;
        try
        {
            lock (DumpGate)
            {
                string path = Path.Combine(directory, HandbookComponentCacheFormat.KeyDumpFileName);
                if (File.Exists(path))
                {
                    using var reader = new StreamReader(path, Encoding.UTF8);
                    previous = HandbookKeyTrace.ReadSummary(reader);
                }
            }
        }
        catch (Exception ex)
        {
            DumpFailed(ex);
        }
        string comment = "components: " + collectibles.Count + " collectibles, cache format " + HandbookComponentCacheFormat.FormatVersion;
        try
        {
            Task.Run(() => WriteDump(directory, trace, key, comment));
        }
        catch (Exception ex)
        {
            DumpFailed(ex);
        }
        return previous;
    }

    private void WriteDump(string directory, HandbookKeyTrace trace, ulong key, string comment)
    {
        string path = Path.Combine(directory, HandbookComponentCacheFormat.KeyDumpFileName);
        string temp = path + ".tmp";
        try
        {
            lock (DumpGate)
            {
                Directory.CreateDirectory(directory);
                using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false), 1 << 16))
                {
                    trace.Write(writer, key, new[] { comment });
                }
                if (File.Exists(path))
                {
                    File.Move(path, Path.Combine(directory, HandbookComponentCacheFormat.KeyDumpPreviousFileName), overwrite: true);
                }
                File.Move(temp, path, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception)
            {
                // Best effort: the shard store's cleanup removes stale temporary files too.
            }
            DumpFailed(ex);
        }
    }

    /// <summary>
    /// The key dump is off (TODO-0036): deletes the context's earlier dumps, if any, so a dump found later is always of a load that wrote
    /// one. Best effort: a failure is logged once per session at Warning and changes nothing else.
    /// </summary>
    private void DeleteDumps(string directory)
    {
        try
        {
            lock (DumpGate)
            {
                foreach (string name in new[] { HandbookComponentCacheFormat.KeyDumpFileName, HandbookComponentCacheFormat.KeyDumpPreviousFileName })
                {
                    string path = Path.Combine(directory, name);
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            DumpFailed(ex);
        }
    }

    private void DumpFailed(Exception ex)
    {
        if (once.First("components-key-dump-failed"))
        {
            logger.Warning("Component cache: Writing or deleting the key dump failed; the build goes on without it: {0}", ex.Message);
        }
    }

    /// <summary>
    /// A readable component cache that does not match (TODO-0035): the stored and computed keys and collectible counts, the sections that
    /// differ from the context's earlier key dump when that dump is of the stored key, and where the per-entry diff is. With the dump off
    /// (<paramref name="dump"/> false, TODO-0036) it says how to turn the dump on instead.
    /// </summary>
    private void LogMiss(HandbookComponentRecipes stored, ulong computed, bool dump, HandbookKeyTrace.Summary? previous,
        List<(string Name, ulong Hash)>? sections)
    {
        string differ;
        if (stored.Key == computed)
        {
            differ = "none, only the collectible count differs";
        }
        else if (!dump)
        {
            logger.Notification("Component cache: Not used, the stored key {0} over {1} collectibles differs from the computed key {2} over {3}; the recipes are scanned in full. Sections that differ: unknown, the key dump is off (set {4} to true in ModConfig/{5} to write {6} to the context's cache folder).",
                HandbookFingerprint.ToHex(stored.Key), stored.CollectibleCount, HandbookFingerprint.ToHex(computed), collectibles.Count,
                nameof(HandbookConfig.LogComponentKeyDump), HandbookConfig.FileName, HandbookComponentCacheFormat.KeyDumpFileName);
            return;
        }
        else if (previous is null || sections is null)
        {
            differ = "unknown, there is no earlier key dump";
        }
        else if (previous.Key != stored.Key)
        {
            differ = "unknown, the earlier key dump is of key " + HandbookFingerprint.ToHex(previous.Key) + ", not the stored one";
        }
        else
        {
            List<string> names = HandbookKeyTrace.DifferingSections(previous.Sections, sections);
            differ = names.Count == 0 ? "none" : string.Join(", ", names);
        }
        logger.Notification("Component cache: Not used, the stored key {0} over {1} collectibles differs from the computed key {2} over {3}; the recipes are scanned in full. Sections that differ: {4}. The per-entry diff is {5} vs {6} in the context's cache folder.",
            HandbookFingerprint.ToHex(stored.Key), stored.CollectibleCount, HandbookFingerprint.ToHex(computed), collectibles.Count, differ,
            HandbookComponentCacheFormat.KeyDumpFileName, HandbookComponentCacheFormat.KeyDumpPreviousFileName);
    }

    /// <summary>The index of <paramref name="links"/> over this load's page codes (<see cref="MapPages"/>) and collectible table.</summary>
    private HandbookComponentIndex Replay(HandbookComponentRecipes links)
        => links.Replay(i => (uint)i < (uint)table.Count ? PagesOf(table[i]) : Array.Empty<string?>(), pageCodes.Contains);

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
            tableIndex.TryAdd(collectible, table.Count);
            table.Add(collectible);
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
        var ingredients = new List<(HandbookComponentRef, string?)>();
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
        var ingredients = new List<(HandbookComponentRef, string?)>();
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
        var ingredients = new List<(HandbookComponentRef, string?)>();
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
                        ingredients.Add((CollectibleRef(collectible), Name(collectible)));
                    }
                }
                else if (Lookup(valid.Type, code) is { } collectible)
                {
                    ingredients.Add((CollectibleRef(collectible), Name(collectible)));
                }
            }
        }
        if (page is not null)
        {
            recipes.Add(new HandbookComponentRecipe(new HandbookComponentRef(HandbookComponentRefKind.Page, -1, page), name, ingredients));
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
        var ingredients = new List<(HandbookComponentRef, string?)>();
        foreach (MetalAlloyIngredient? ingredient in recipe.Ingredients ?? Array.Empty<MetalAlloyIngredient>())
        {
            if (ingredient is not null && Lookup(ingredient.Type, ingredient.Code) is { } collectible)
            {
                ingredients.Add((CollectibleRef(collectible), Name(collectible)));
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
        AddRecipe(output, new List<(HandbookComponentRef, string?)> { (CollectibleRef(collectible), Name(collectible)) });
    }

    /// <summary>A recipe of a mod's component source: its output (a scan-owned copy) made from its inputs (scan-owned copies).</summary>
    private void AddSourced(SourceRecipe recipe)
    {
        var ingredients = new List<(HandbookComponentRef, string?)>(recipe.Inputs.Length);
        foreach (ItemStack input in recipe.Inputs)
        {
            if (input?.Collectible is not null)
            {
                ingredients.Add((OutputRef(input), OutputName(input)));
            }
        }
        AddRecipe(recipe.Output, ingredients);
    }

    // ---------- helpers ----------

    private void AddRecipe(ItemStack output, List<(HandbookComponentRef, string?)> ingredients)
    {
        if (output.Collectible is null || ingredients.Count == 0)
        {
            return;
        }
        recipes.Add(new HandbookComponentRecipe(OutputRef(output), OutputName(output), ingredients));
    }

    private void AddIngredient(List<(HandbookComponentRef, string?)> ingredients, IRecipeIngredientBase ingredient)
    {
        foreach (CollectibleObject collectible in Resolve(ingredient))
        {
            ingredients.Add((CollectibleRef(collectible), Name(collectible)));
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

    /// <summary>
    /// The pages of an output stack: its own page code when the handbook has it, else every page of its collectible (resolved when the index
    /// is made, <see cref="HandbookComponentRecipes.Pages"/>).
    /// </summary>
    private HandbookComponentRef OutputRef(ItemStack output)
    {
        string? code;
        try
        {
            code = VanillaHandbook.PageCodeForStack(output);
        }
        catch (Exception)
        {
            // Then the collectible's pages.
            code = null;
        }
        return new HandbookComponentRef(HandbookComponentRefKind.Output, TableIndex(output.Collectible), code);
    }

    /// <summary>Every page of <paramref name="collectible"/> (resolved when the index is made).</summary>
    private HandbookComponentRef CollectibleRef(CollectibleObject collectible)
        => new(HandbookComponentRefKind.Collectible, TableIndex(collectible), null);

    /// <summary>The collectible's index in the table; one not in the world's list is added (and the links are then not cached).</summary>
    private int TableIndex(CollectibleObject collectible)
    {
        if (!tableIndex.TryGetValue(collectible, out int index))
        {
            index = table.Count;
            table.Add(collectible);
            tableIndex[collectible] = index;
            extraCollectibles = true;
        }
        return index;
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
