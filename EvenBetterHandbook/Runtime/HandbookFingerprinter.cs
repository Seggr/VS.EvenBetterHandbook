using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Vanilla;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace EvenBetterHandbook.Runtime;

/// <summary>The fingerprints of one build's handbook stacks (<see cref="HandbookFingerprinter.Compute"/>), by stack index.</summary>
internal sealed class HandbookStackFingerprints
{
    public HandbookStackFingerprints(int count)
    {
        PageCodes = new string?[count];
        Owners = new string?[count];
        Fingerprints = new ulong?[count];
    }

    /// <summary>The page code of each stack (vanilla <c>PageCodeForStack</c>); null: no page (no collectible, or the code threw).</summary>
    public string?[] PageCodes { get; }

    /// <summary>The owner (shard) of each stack's page: its collectible's code domain.</summary>
    public string?[] Owners { get; }

    /// <summary>The fingerprint of each stack's page inputs; null: none (fingerprinting failed: the page is always rebuilt).</summary>
    public ulong?[] Fingerprints { get; }

    /// <summary>The stack index of each page code (the last stack of a code wins, like the page registry).</summary>
    public Dictionary<string, int> IndexByCode { get; } = new(StringComparer.Ordinal);

    /// <summary>Stacks with a fingerprint.</summary>
    public int Computed { get; set; }

    /// <summary>Stacks whose fingerprinting failed.</summary>
    public int Failed { get; set; }

    /// <summary>Time spent (background).</summary>
    public long ElapsedMs { get; set; }
}

/// <summary>
/// Gathers the inputs of the incremental handbook cache (DES-0002 sections 1 and 2) in game: the global context key
/// (<see cref="ContextKey"/>) and a fingerprint per handbook stack (<see cref="Compute"/>). Made on the main thread by
/// <see cref="Capture"/> (it snapshots what is not safe to read later: the language entries, which load lazily, the mod list, the
/// hotkeys); <see cref="Compute"/> then runs on ONE background thread (the collectibles are read-only after loading,
/// like for the page worker). The hashing itself is the pure <see cref="HandbookFingerprint"/> / <see cref="HandbookLangHashes"/>.
/// <para>
/// Per collectible (memoized): code, runtime type, attributes JSON, light, the hand-serialized properties (output stacks as code + size +
/// attributes, never their resolved stacks), block draw type / material / walk speed, every behavior's type and properties, the code
/// identity (assembly name + MVID, or a hash of the source of a source-code mod, of every type in the collectible's and its behaviors'
/// base chains, and of every foreign Harmony patch on their <c>GetHeldItemInfo</c> / <c>GetHeldItemName</c> / <c>GetHeldBlockInfo</c>),
/// the language hashes of its domain, "game" and the domains of its output stacks, and its mod's name. Per stack: that, plus the stack's
/// own attributes (sorted; minus temperature, toolMode, renderVariant, transitionstate). A stack whose fingerprinting throws gets none
/// (its page is always rebuilt), logged once per session.
/// </para>
/// </summary>
internal sealed class HandbookFingerprinter
{
    /// <summary>The per-collectible description methods whose foreign patches enter its code identity (DES-0002 comment c2).</summary>
    private static readonly HashSet<string> HeldInfoMethods = new(StringComparer.Ordinal)
    {
        "GetHeldItemInfo", "GetHeldItemName", "GetHeldBlockInfo",
    };

    /// <summary>The base description surface whose foreign patches enter the global context (DES-0002 section 1).</summary>
    private static readonly HashSet<string> SurfaceMethods = new(StringComparer.Ordinal)
    {
        "GetHeldItemInfo", "GetHeldItemName", "GetHeldBlockInfo", "GetNutritionProperties", "AppendPerishableInfoText", "GetMaxDurability",
        "GetMiningSpeed", "GetMiningSpeeds", "GetAttackPower", "GetAttackRange", "GetToolTier",
    };

    private static readonly HashSet<string> StackSurfaceMethods = new(StringComparer.Ordinal) { "GetName", "GetDescription" };

    /// <summary>Stack attributes left out of a stack's fingerprint (they change at run time without changing the page).</summary>
    private static readonly HashSet<string> IgnoredStackAttributes = new(StringComparer.Ordinal)
    {
        "temperature", "toolMode", "renderVariant", "transitionstate",
    };

    private static readonly FieldInfo? WildcardCacheField = AccessTools.Field(typeof(TranslationService), "wildcardCache");
    private static readonly FieldInfo? RegexCacheField = AccessTools.Field(typeof(TranslationService), "regexCache");

    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly List<KeyValuePair<string, string>> langCurrent;
    private readonly List<KeyValuePair<string, string>>? langDefault;
    private readonly Dictionary<string, string?> modNames = new(StringComparer.Ordinal);
    private readonly Dictionary<Assembly, string> modSources = new();
    private readonly IBlockAccessor? blockAccessor;

    // Memos (main thread during Capture/ContextKey, then the one background thread of Compute).
    private readonly Dictionary<Assembly, string> assemblyIdentity = new();
    private readonly Dictionary<MethodBase, List<string>> patchIdentity = new();
    private readonly Dictionary<Type, ulong> typeIdentity = new();
    private readonly Dictionary<Type, bool> materialOverridden = new();
    private readonly Dictionary<CollectibleObject, ulong?> collectibles = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyDictionary<string, ulong> langHashes = new Dictionary<string, ulong>();
    private IReadOnlyDictionary<string, ulong>? langDefaultHashes;

    private HandbookFingerprinter(ILogger logger, HandbookOnceLog once, List<KeyValuePair<string, string>> langCurrent,
        List<KeyValuePair<string, string>>? langDefault, IBlockAccessor? blockAccessor)
    {
        this.logger = logger;
        this.once = once;
        this.langCurrent = langCurrent;
        this.langDefault = langDefault;
        this.blockAccessor = blockAccessor;
    }

    /// <summary>The asset domains of the loaded mods (mod ids), plus "game": the owners present this session.</summary>
    public IReadOnlyCollection<string> ModDomains => modNames.Keys;

    // ---------- main thread ----------

    /// <summary>
    /// Snapshots what the fingerprints need from the game (main thread): the current language's entries (exact, wildcard and regex ones;
    /// the default language's too when it is another, as <c>Lang.Get</c> falls back to it), the mods (names by domain, source paths by
    /// assembly) and the block accessor. Throws what the game throws.
    /// </summary>
    public static HandbookFingerprinter Capture(ICoreClientAPI capi, ILogger logger, HandbookOnceLog once)
    {
        string current = Lang.CurrentLocale ?? Lang.DefaultLocale;
        List<KeyValuePair<string, string>> langCurrent = Lang.AvailableLanguages.TryGetValue(current, out ITranslationService? service)
            ? SnapshotLang(service)
            : new List<KeyValuePair<string, string>>();
        List<KeyValuePair<string, string>>? langDefault = null;
        if (!string.Equals(current, Lang.DefaultLocale, StringComparison.Ordinal)
            && Lang.AvailableLanguages.TryGetValue(Lang.DefaultLocale, out ITranslationService? fallback))
        {
            langDefault = SnapshotLang(fallback);
        }
        IBlockAccessor? accessor = null;
        try
        {
            accessor = capi.World?.BlockAccessor;
        }
        catch (Exception)
        {
            // Without it the block material is the plain field.
        }
        var result = new HandbookFingerprinter(logger, once, langCurrent, langDefault, accessor);
        result.modNames[HandbookLangHashes.DefaultDomain] = null;
        foreach (Mod mod in capi.ModLoader.Mods)
        {
            string? id = mod?.Info?.ModID;
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }
            if (!string.Equals(id, HandbookLangHashes.DefaultDomain, StringComparison.Ordinal))
            {
                result.modNames[id] = mod!.Info.Name;
            }
            if (mod!.Systems is null || string.IsNullOrEmpty(mod.SourcePath))
            {
                continue;
            }
            foreach (ModSystem system in mod.Systems)
            {
                Assembly? assembly = system?.GetType().Assembly;
                if (assembly is not null && !result.modSources.ContainsKey(assembly))
                {
                    result.modSources[assembly] = mod.SourcePath;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// The global context key of this session (main thread): EvenBetterHandbook's build, the game version, the language, the hotkeys, the
    /// extended debug info setting and the foreign patch owners on the base description surface. Nothing world-specific (every world
    /// shares one context). Logs its inputs and directory name (VerboseDebug) so context switches can be told apart in the log.
    /// </summary>
    public HandbookContextKey ContextKey(ICoreClientAPI capi)
    {
        bool debugInfo = false;
        try
        {
            debugInfo = capi.Settings.Bool["extendedDebugInfo"];
        }
        catch (Exception)
        {
        }
        var key = new HandbookContextKey
        {
            ModBuild = typeof(HandbookFingerprinter).Assembly.ManifestModule.ModuleVersionId.ToString("N"),
            GameVersion = GameVersion.LongGameVersion,
            Language = Lang.CurrentLocale,
            HotkeysHash = HandbookContextKey.HashHotkeys(Hotkeys(capi)),
            ExtendedDebugInfo = debugInfo,
            PatchOwners = SurfacePatchOwners(),
        };
        logger.VerboseDebug(
            "[EvenBetterHandbook] handbook cache context {0}: format {1}, mod build {2}, game {3}, language {4}, hotkeys {5}, extendedDebugInfo {6}, patch owners [{7}].",
            key.DirectoryName, key.FormatVersion, key.ModBuild, key.GameVersion, key.Language, HandbookFingerprint.ToHex(key.HotkeysHash),
            key.ExtendedDebugInfo, string.Join(", ", key.PatchOwners));
        return key;
    }

    /// <summary>The hotkey bindings (code, key combination text); what cannot be read is left out.</summary>
    private static List<(string? Code, string? Combination)> Hotkeys(ICoreClientAPI capi)
    {
        var bindings = new List<(string? Code, string? Combination)>();
        try
        {
            foreach (KeyValuePair<string, HotKey> pair in capi.Input.HotKeys)
            {
                KeyCombination? keys = pair.Value?.CurrentMapping;
                bindings.Add((pair.Key, keys is null
                    ? ""
                    : string.Join(",", keys.KeyCode, keys.SecondKeyCode?.ToString() ?? "", keys.Ctrl ? 1 : 0, keys.Alt ? 1 : 0, keys.Shift ? 1 : 0)));
            }
        }
        catch (Exception)
        {
            // Unreadable: the bindings read so far (an incomplete list only means a cache miss more often).
        }
        return bindings;
    }

    /// <summary>
    /// The code identities (<see cref="AssemblyIdentity"/>) of every foreign Harmony patch on the base description surface:
    /// <c>CollectibleObject</c> / <c>Block</c> / <c>Item</c> (<see cref="SurfaceMethods"/>) and <c>ItemStack.GetName</c> /
    /// <c>GetDescription</c>.
    /// </summary>
    private List<string> SurfacePatchOwners()
    {
        var owners = new List<string>();
        foreach (Type type in new[] { typeof(CollectibleObject), typeof(Block), typeof(Item) })
        {
            foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
            {
                if (SurfaceMethods.Contains(method.Name))
                {
                    owners.AddRange(PatchIdentities(method));
                }
            }
        }
        foreach (MethodInfo method in AccessTools.GetDeclaredMethods(typeof(ItemStack)))
        {
            if (StackSurfaceMethods.Contains(method.Name))
            {
                owners.AddRange(PatchIdentities(method));
            }
        }
        return owners;
    }

    /// <summary>A language's entries (key with domain, text): exact ones, wildcard ones (key + "*") and regex ones (their pattern key).</summary>
    private static List<KeyValuePair<string, string>> SnapshotLang(ITranslationService service)
    {
        var list = new List<KeyValuePair<string, string>>(service.GetAllEntries());
        if (service is TranslationService translations)
        {
            if (WildcardCacheField?.GetValue(translations) is Dictionary<string, string> wildcards)
            {
                foreach (KeyValuePair<string, string> pair in wildcards)
                {
                    list.Add(new KeyValuePair<string, string>(pair.Key + "*", pair.Value));
                }
            }
            if (RegexCacheField?.GetValue(translations) is Dictionary<string, KeyValuePair<Regex, string>> regexes)
            {
                foreach (KeyValuePair<string, KeyValuePair<Regex, string>> pair in regexes)
                {
                    list.Add(new KeyValuePair<string, string>(pair.Key, pair.Value.Value));
                }
            }
        }
        return list;
    }

    // ---------- background ----------

    /// <summary>
    /// The page code, owner and fingerprint of every stack of <paramref name="stacks"/>. ONE background thread (after
    /// <see cref="Capture"/>). Returns null when cancelled.
    /// </summary>
    public HandbookStackFingerprints? Compute(ItemStack[] stacks, CancellationToken cancel)
    {
        var watch = Stopwatch.StartNew();
        langHashes = HandbookLangHashes.HashByDomain(langCurrent);
        langDefaultHashes = langDefault is null ? null : HandbookLangHashes.HashByDomain(langDefault);
        var result = new HandbookStackFingerprints(stacks.Length);
        for (int i = 0; i < stacks.Length; i++)
        {
            if (cancel.IsCancellationRequested)
            {
                return null;
            }
            ItemStack stack = stacks[i];
            if (stack?.Collectible is null)
            {
                continue;
            }
            string code;
            try
            {
                code = VanillaHandbook.PageCodeForStack(stack);
            }
            catch (Exception)
            {
                // No page code: the build leaves that stack's page out too.
                continue;
            }
            if (string.IsNullOrEmpty(code))
            {
                continue;
            }
            result.PageCodes[i] = code;
            result.Owners[i] = stack.Collectible.Code?.Domain ?? HandbookLangHashes.DefaultDomain;
            result.IndexByCode[code] = i;
            ulong? fingerprint = Fingerprint(stack);
            result.Fingerprints[i] = fingerprint;
            if (fingerprint.HasValue)
            {
                result.Computed++;
            }
            else
            {
                result.Failed++;
            }
        }
        result.ElapsedMs = watch.ElapsedMilliseconds;
        return result;
    }

    /// <summary>
    /// The methods whose foreign Harmony patches (any declaring type: a name match is enough, being over-inclusive only costs a cache
    /// miss) enter the matching key of the meal recipe ingredient cache (DES-0003 step 2): what vanilla's
    /// <c>CreateCachedMealRecipeStacks</c> and its callees run (ingredient resolve / match / clone, stack clone / equality / wildcard match,
    /// liquid containable props), the pie recipe source and the cache method itself.
    /// </summary>
    private static readonly HashSet<string> MatchingMethods = new(StringComparer.Ordinal)
    {
        "GetMatchingStack", "Matches", "Resolve", "Clone", "Equals", "WildCardMatch", "GetContainableProps", "CreateCachedMealRecipeStacks",
        "GetHandbookRecipes",
    };

    /// <summary>
    /// The matching key of the meal recipe ingredient cache (<see cref="HandbookValstacksCache.MatchingKey"/>): the cache format version,
    /// the ignored stack attributes (a mod may change that static list) and the code identity of every foreign Harmony patch on a method
    /// named in <see cref="MatchingMethods"/> (declaring type, method, patch assembly identity; sorted). The game version and
    /// EvenBetterHandbook's build are in the cache context already. Same thread as <see cref="Compute"/> (shares its memos). Throws what
    /// Harmony or reflection throws (the caller then uses no cache).
    /// </summary>
    public ulong MatchingKey()
    {
        List<string> owners = PatchOwnersOf(MatchingMethods);
        var fp = new HandbookFingerprint().Add("ebh-valstacks-key").Add(HandbookValstacksFormat.FormatVersion);
        string[] ignored = GlobalConstants.IgnoredStackAttributes ?? Array.Empty<string>();
        fp.Add(ignored.Length);
        foreach (string attribute in ignored)
        {
            fp.Add(attribute);
        }
        fp.Add(owners.Count);
        foreach (string owner in owners)
        {
            fp.Add(owner);
        }
        return fp.GetHash();
    }

    /// <summary>
    /// The code identities (declaring type, method, parameter count, patch assembly identity; sorted) of every foreign Harmony patch on a
    /// method whose name is in <paramref name="names"/> (any declaring type: over-inclusive only costs a cache miss). Same thread rules as
    /// <see cref="Compute"/>.
    /// </summary>
    private List<string> PatchOwnersOf(IReadOnlySet<string> names)
    {
        var owners = new List<string>();
        foreach (MethodBase method in Harmony.GetAllPatchedMethods())
        {
            if (method is null || !names.Contains(method.Name))
            {
                continue;
            }
            foreach (string owner in PatchIdentities(method))
            {
                owners.Add((method.DeclaringType?.FullName ?? "?") + "." + method.Name + "(" + method.GetParameters().Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ")@" + owner);
            }
        }
        owners.Sort(StringComparer.Ordinal);
        return owners;
    }

    /// <summary>
    /// The matching key of the A Culinary Artillery pre-fill's cache (TODO-0025): the meal recipe matching key <paramref name="baseKey"/>
    /// (the foreign patches on the matching methods, ACA's <c>GetMatchingStack</c> prefix among them), ACA's code identity (its assembly's
    /// module version id, so another ACA build never uses the cache) and the code identities of every foreign patch on
    /// <c>onCreatePagesAsync</c> (ACA's postfix among them). Same thread rules as <see cref="Compute"/>.
    /// </summary>
    public ulong AcaMatchingKey(ulong baseKey, AcaHandbookCompat aca)
    {
        var fp = new HandbookFingerprint().Add("ebh-valstacks-aca-key").Add(HandbookValstacksFormat.FormatVersion).Add(baseKey)
            .Add(AcaHandbookCompat.HarmonyId).Add(AssemblyIdentity(aca.Assembly));
        List<string> owners = VanillaHandbook.CreatePagesMethod is { } createPages ? PatchIdentities(createPages) : new List<string>();
        fp.Add(owners.Count);
        foreach (string owner in owners)
        {
            fp.Add(owner);
        }
        return fp.GetHash();
    }

    /// <summary>
    /// The methods whose foreign patches enter the component cache key (DES-0003 step 4): what the component scan's results depend on besides
    /// the registries and collectibles (ingredient matching, wildcard / tag tests, names, the page code, language lookups, search text).
    /// </summary>
    private static readonly HashSet<string> ComponentMethods = new(StringComparer.Ordinal)
    {
        "SatisfiesAsIngredient", "WildCardMatch", "Match", "CheckTags", "GetTags", "GetName", "GetHeldItemName", "PageCodeForStack", "Get",
        "GetMatchingIfExists", "ToSearchFriendly", "Clone", "GetBlock", "GetItem",
    };

    /// <summary>
    /// Adds what the component cache key needs from this fingerprinter (DES-0003 step 4): the foreign patches on <see cref="ComponentMethods"/>
    /// and on the base description surface, and every language domain's hash (current, then default language). Thread rules as
    /// <see cref="Compute"/> (call under a lock on this instance when another thread may use it). <paramref name="trace"/> (diagnostics) gets
    /// the sections "patches" (one entry per owner) and "lang" (one per language and domain); the bytes added are the same either way.
    /// </summary>
    public void AddComponentContext(HandbookFingerprint fp, HandbookKeyTrace? trace = null)
    {
        List<string> owners = PatchOwnersOf(ComponentMethods);
        owners.AddRange(SurfacePatchOwners());
        trace?.BeginSection("patches", "patch");
        fp.Add(owners.Count);
        foreach (string owner in owners)
        {
            trace?.BeginEntry(owner);
            fp.Add(owner);
            trace?.EndEntry();
        }
        trace?.BeginSection("lang", "lang");
        AddAllLang(fp, langHashes, trace, "current/");
        fp.Add(langDefaultHashes is not null);
        if (langDefaultHashes is not null)
        {
            AddAllLang(fp, langDefaultHashes, trace, "default/");
        }
        trace?.EndSection();
    }

    private static void AddAllLang(HandbookFingerprint fp, IReadOnlyDictionary<string, ulong> hashes, HandbookKeyTrace? trace, string which)
    {
        var domains = hashes.Keys.ToList();
        domains.Sort(StringComparer.Ordinal);
        fp.Add(domains.Count);
        foreach (string domain in domains)
        {
            trace?.BeginEntry(which + domain);
            fp.Add(domain).Add(hashes[domain]);
            trace?.EndEntry();
        }
    }

    /// <summary>
    /// The memoized fingerprint of a collectible's inputs (code, type, attributes, properties, behaviours, code identity, language of its
    /// domains), or null when it cannot be made. Thread rules as <see cref="Compute"/>.
    /// </summary>
    public ulong? CollectibleFingerprint(CollectibleObject collectible) => Collectible(collectible);

    /// <summary>
    /// Diagnostics (TODO-0035): the collectible's fingerprint made afresh now (not the memo, which was made when the load computed the
    /// fingerprints) and the hashes of its parts (<see cref="HandbookFingerprintParts.Format"/>: base, attrs, props, behaviors with a
    /// block's draw type and material, code, lang, mod), or null and the error. Never throws, logs nothing, never replaces the memo. Thread rules
    /// as <see cref="Compute"/>.
    /// </summary>
    public (ulong? Fresh, string Parts) CollectibleFingerprintParts(CollectibleObject collectible)
    {
        var fp = new HandbookFingerprint();
        var parts = new HandbookFingerprintParts(fp);
        try
        {
            ulong fresh = CollectibleHash(collectible, fp, parts);
            return (fresh, parts.Format());
        }
        catch (Exception ex)
        {
            return (null, "error: " + ex.Message);
        }
    }

    /// <summary>The fingerprint of one stack's page inputs, or null when it cannot be made (logged once per session).</summary>
    private ulong? Fingerprint(ItemStack stack)
    {
        try
        {
            if (Collectible(stack.Collectible) is not { } collectible)
            {
                return null;
            }
            var fingerprint = new HandbookFingerprint()
                .Add("ebh-stack")
                .Add(collectible)
                .Add((int)stack.Class)
                .Add(stack.StackSize);
            AddStackAttributes(fingerprint, stack.Attributes);
            if (stack.Collectible is Block block && MaterialOverridden(block.GetType()))
            {
                // A block that resolves its material per stack (cheap: only those overriding GetBlockMaterial are asked).
                string material;
                try
                {
                    material = ((int)block.GetBlockMaterial(blockAccessor, null, stack)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                catch (Exception)
                {
                    material = "?";
                }
                fingerprint.Add(material);
            }
            return fingerprint.GetHash();
        }
        catch (Exception ex)
        {
            Failed(stack.Collectible?.Code?.ToString(), ex);
            return null;
        }
    }

    /// <summary>The memoized fingerprint of a collectible's inputs (null: it could not be made).</summary>
    private ulong? Collectible(CollectibleObject collectible)
    {
        if (collectibles.TryGetValue(collectible, out ulong? known))
        {
            return known;
        }
        ulong? hash;
        try
        {
            hash = CollectibleHash(collectible);
        }
        catch (Exception ex)
        {
            Failed(collectible.Code?.ToString(), ex);
            hash = null;
        }
        collectibles[collectible] = hash;
        return hash;
    }

    /// <summary>
    /// The fingerprint of a collectible's inputs, added to <paramref name="fp"/> (null: a new one); <paramref name="parts"/> (diagnostics,
    /// over <paramref name="fp"/>) gets the hashes of its parts.
    /// </summary>
    private ulong CollectibleHash(CollectibleObject collectible, HandbookFingerprint? fp = null, HandbookFingerprintParts? parts = null)
    {
        string domain = collectible.Code?.Domain ?? HandbookLangHashes.DefaultDomain;
        fp ??= new HandbookFingerprint();
        parts?.Part("base");
        fp.Add("ebh-collectible")
            .Add(collectible.Code?.ToString())
            .Add(collectible.GetType().FullName);
        parts?.Part("attrs");
        fp.Add(collectible.Attributes?.ToString());
        parts?.Part("props");
        ThreeBytes light = collectible.LightHsv;
        fp.Add((int)light[0]).Add((int)light[1]).Add((int)light[2]);
        fp.Add((int)collectible.MatterState)
            .Add(collectible.MaxStackSize)
            .Add(collectible.Durability)
            .Add(collectible.AttackPower)
            .Add(collectible.AttackRange);
        AddMiningSpeed(fp, collectible.MiningSpeed);
        fp.Add(collectible.ToolTier)
            .Add(collectible.Tool.HasValue)
            .Add(collectible.Tool.HasValue ? (int)collectible.Tool.Value : 0)
            .Add((int)collectible.StorageFlags);

        var outputDomains = new SortedSet<string>(StringComparer.Ordinal) { domain, HandbookLangHashes.DefaultDomain };
        AddCombustible(fp, collectible.CombustibleProps, outputDomains);
        AddNutrition(fp, collectible.NutritionProps, outputDomains);
        TransitionableProperties[]? transitions = collectible.TransitionableProps;
        fp.Add(transitions?.Length ?? -1);
        if (transitions is not null)
        {
            foreach (TransitionableProperties? transition in transitions)
            {
                AddTransition(fp, transition, outputDomains);
            }
        }
        fp.Add(collectible.GrindingProps is not null);
        AddStack(fp, collectible.GrindingProps?.GroundStack, outputDomains);
        fp.Add(collectible.CrushingProps is not null);
        if (collectible.CrushingProps is { } crushing)
        {
            AddStack(fp, crushing.CrushedStack, outputDomains);
            fp.Add(crushing.HardnessTier);
            AddNatFloat(fp, crushing.Quantity);
        }

        // Behaviors: the collectible's, then a block's own (the same instance counts once), in their order (they run in it).
        parts?.Part("behaviors");
        var behaviors = new List<CollectibleBehavior>();
        var seen = new HashSet<CollectibleBehavior>(ReferenceEqualityComparer.Instance);
        foreach (CollectibleBehavior? behavior in collectible.CollectibleBehaviors ?? Array.Empty<CollectibleBehavior>())
        {
            if (behavior is not null && seen.Add(behavior))
            {
                behaviors.Add(behavior);
            }
        }
        if (collectible is Block block)
        {
            fp.Add(true).Add((int)block.DrawType).Add((int)block.BlockMaterial).Add(block.WalkSpeedMultiplier);
            foreach (BlockBehavior? behavior in block.BlockBehaviors ?? Array.Empty<BlockBehavior>())
            {
                if (behavior is not null && seen.Add(behavior))
                {
                    behaviors.Add(behavior);
                }
            }
        }
        else
        {
            fp.Add(false);
        }
        fp.Add(behaviors.Count);
        foreach (CollectibleBehavior behavior in behaviors)
        {
            fp.Add(behavior.GetType().FullName).Add(behavior.propertiesAtString);
        }

        // Code identity: the collectible type's chain, then every behavior type's.
        parts?.Part("code");
        fp.Add(TypeIdentity(collectible.GetType()));
        foreach (CollectibleBehavior behavior in behaviors)
        {
            fp.Add(TypeIdentity(behavior.GetType()));
        }

        // Language: per domain the page can use (sorted), the current language's hash, then the default language's.
        parts?.Part("lang");
        fp.Add(outputDomains.Count);
        foreach (string used in outputDomains)
        {
            fp.Add(used);
            AddLang(fp, langHashes, used);
            if (langDefaultHashes is not null)
            {
                AddLang(fp, langDefaultHashes, used);
            }
        }
        // The mod name (shown on item pages of mods).
        parts?.Part("mod");
        if (!string.Equals(domain, HandbookLangHashes.DefaultDomain, StringComparison.Ordinal))
        {
            fp.Add(modNames.TryGetValue(domain, out string? name) ? name : null);
        }
        return fp.GetHash();
    }

    private static void AddLang(HandbookFingerprint fp, IReadOnlyDictionary<string, ulong> hashes, string domain)
    {
        bool has = hashes.TryGetValue(domain, out ulong hash);
        fp.Add(has).Add(has ? hash : 0UL);
    }

    private static void AddMiningSpeed(HandbookFingerprint fp, Dictionary<EnumBlockMaterial, float>? speeds)
    {
        if (speeds is null)
        {
            fp.Add(-1);
            return;
        }
        fp.Add(speeds.Count);
        foreach (KeyValuePair<EnumBlockMaterial, float> pair in speeds.OrderBy(p => (int)p.Key))
        {
            fp.Add((int)pair.Key).Add(pair.Value);
        }
    }

    private static void AddCombustible(HandbookFingerprint fp, CombustibleProperties? props, SortedSet<string> domains)
    {
        fp.Add(props is not null);
        if (props is null)
        {
            return;
        }
        fp.Add(props.BurnTemperature)
            .Add(props.BurnDuration)
            .Add(props.HeatResistance)
            .Add(props.MeltingPoint)
            .Add(props.MaxTemperature)
            .Add(props.MeltingDuration)
            .Add(props.SmokeLevel)
            .Add(props.SmeltedRatio)
            .Add((int)props.SmeltingType)
            .Add(props.RequiresContainer);
        AddStack(fp, props.SmeltedStack, domains);
    }

    private static void AddNutrition(HandbookFingerprint fp, FoodNutritionProperties? props, SortedSet<string> domains)
    {
        fp.Add(props is not null);
        if (props is null)
        {
            return;
        }
        fp.Add((int)props.FoodCategory)
            .Add(props.Satiety)
            .Add(props.SaturationLossDelay)
            .Add(props.Health)
            .Add(props.Intoxication)
            .Add(props.Psychedelic);
        AddStack(fp, props.EatenStack, domains);
    }

    private static void AddTransition(HandbookFingerprint fp, TransitionableProperties? props, SortedSet<string> domains)
    {
        fp.Add(props is not null);
        if (props is null)
        {
            return;
        }
        fp.Add((int)props.Type);
        AddNatFloat(fp, props.FreshHours);
        AddNatFloat(fp, props.TransitionHours);
        AddStack(fp, props.TransitionedStack, domains);
        fp.Add(props.TransitionRatio);
    }

    private static void AddNatFloat(HandbookFingerprint fp, NatFloat? value)
    {
        fp.Add(value is not null);
        if (value is not null)
        {
            fp.Add(value.offset).Add(value.avg).Add(value.var).Add((int)value.dist);
        }
    }

    /// <summary>An output stack as its type, code, size and attributes JSON (never its resolved stack, which can recurse); its domain is noted.</summary>
    private static void AddStack(HandbookFingerprint fp, JsonItemStack? stack, SortedSet<string> domains)
    {
        fp.Add(stack is not null);
        if (stack is null)
        {
            return;
        }
        fp.Add((int)stack.Type).Add(stack.Code?.ToString()).Add(stack.StackSize).Add(stack.Attributes?.ToString());
        if (stack.Code?.Domain is { Length: > 0 } domain)
        {
            domains.Add(domain);
        }
    }

    /// <summary>A stack's attributes (sorted; nested trees sorted too), without <see cref="IgnoredStackAttributes"/>.</summary>
    private static void AddStackAttributes(HandbookFingerprint fp, ITreeAttribute? attributes)
    {
        fp.Add(attributes is not null);
        if (attributes is null)
        {
            return;
        }
        var pairs = new List<KeyValuePair<string, string?>>();
        foreach (KeyValuePair<string, IAttribute> pair in attributes)
        {
            if (pair.Key is not null && !IgnoredStackAttributes.Contains(pair.Key))
            {
                pairs.Add(new KeyValuePair<string, string?>(pair.Key, Canonical(pair.Value)));
            }
        }
        fp.AddSortedPairs(pairs);
    }

    /// <summary>
    /// An attribute as text independent of its trees' key order: a tree as its entries sorted by key (ordinal, keys length-prefixed),
    /// any other value as its type name and JSON token.
    /// </summary>
    private static string? Canonical(IAttribute? value)
    {
        if (value is null)
        {
            return null;
        }
        if (value is ITreeAttribute tree)
        {
            var entries = new List<KeyValuePair<string, string?>>();
            foreach (KeyValuePair<string, IAttribute> pair in tree)
            {
                entries.Add(new KeyValuePair<string, string?>(pair.Key ?? "", Canonical(pair.Value)));
            }
            entries.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
            var sb = new StringBuilder("{");
            foreach (KeyValuePair<string, string?> entry in entries)
            {
                sb.Append(entry.Key.Length).Append(':').Append(entry.Key).Append('=').Append(entry.Value ?? "null").Append(';');
            }
            return sb.Append('}').ToString();
        }
        return value.GetType().Name + ":" + value.ToJsonToken();
    }

    /// <summary>Whether <paramref name="type"/> overrides <c>Block.GetBlockMaterial</c> (memoized).</summary>
    private bool MaterialOverridden(Type type)
    {
        if (!materialOverridden.TryGetValue(type, out bool overridden))
        {
            MethodInfo? method = type.GetMethod(nameof(Block.GetBlockMaterial), new[] { typeof(IBlockAccessor), typeof(BlockPos), typeof(ItemStack) });
            overridden = method is not null && method.DeclaringType != typeof(Block);
            materialOverridden[type] = overridden;
        }
        return overridden;
    }

    // ---------- code identity ----------

    /// <summary>
    /// The code identity of <paramref name="type"/> (memoized): for every type of its base chain (to <see cref="object"/>, exclusive), its
    /// name and assembly identity, and the identities of the foreign Harmony patches on the description methods it declares
    /// (<see cref="HeldInfoMethods"/>).
    /// </summary>
    private ulong TypeIdentity(Type type)
    {
        if (typeIdentity.TryGetValue(type, out ulong known))
        {
            return known;
        }
        var fp = new HandbookFingerprint().Add("ebh-type");
        for (Type? t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            fp.Add(t.FullName ?? t.Name).Add(AssemblyIdentity(t.Assembly));
            var patches = new List<string>();
            foreach (MethodInfo method in t.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (HeldInfoMethods.Contains(method.Name))
                {
                    foreach (string owner in PatchIdentities(method))
                    {
                        patches.Add(method.Name + "@" + owner);
                    }
                }
            }
            patches.Sort(StringComparer.Ordinal);
            fp.Add(patches.Count);
            foreach (string patch in patches)
            {
                fp.Add(patch);
            }
        }
        ulong hash = fp.GetHash();
        typeIdentity[type] = hash;
        return hash;
    }

    /// <summary>
    /// The code identities of every Harmony patch (prefix, postfix, transpiler, finalizer) on <paramref name="method"/> except
    /// EvenBetterHandbook's own: the assembly of each patch method's declaring type (memoized, sorted, distinct).
    /// </summary>
    private List<string> PatchIdentities(MethodBase method)
    {
        if (patchIdentity.TryGetValue(method, out List<string>? known))
        {
            return known;
        }
        var owners = new SortedSet<string>(StringComparer.Ordinal);
        if (Harmony.GetPatchInfo(method) is { } info)
        {
            foreach (IEnumerable<Patch> patches in new IEnumerable<Patch>[] { info.Prefixes, info.Postfixes, info.Transpilers, info.Finalizers })
            {
                foreach (Patch patch in patches ?? Array.Empty<Patch>())
                {
                    if (patch is null || string.Equals(patch.owner, EvenBetterHandbookModSystem.HarmonyId, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    MethodInfo? patchMethod = patch.PatchMethod;
                    Assembly? assembly = patchMethod?.DeclaringType?.Assembly ?? patchMethod?.Module.Assembly;
                    owners.Add(assembly is null ? "?" + patch.owner : AssemblyIdentity(assembly));
                }
            }
        }
        var list = owners.ToList();
        patchIdentity[method] = list;
        return list;
    }

    /// <summary>
    /// An assembly's code identity (memoized): its name and module version id; for an assembly compiled in memory from a mod's source
    /// (no file location, the mod's source path known) its name and a hash of that source instead, as such an assembly gets a new
    /// module version id on every compile. Throws when neither can be read (the caller's stack then has no fingerprint).
    /// </summary>
    private string AssemblyIdentity(Assembly assembly)
    {
        if (assembly is null)
        {
            return "?";
        }
        if (assemblyIdentity.TryGetValue(assembly, out string? known))
        {
            return known;
        }
        string name = assembly.GetName().Name ?? "?";
        string identity;
        if (string.IsNullOrEmpty(assembly.Location) && modSources.TryGetValue(assembly, out string? source))
        {
            identity = name + ":src:" + HandbookFingerprint.ToHex(SourceHash(source));
        }
        else
        {
            identity = name + ":" + assembly.ManifestModule.ModuleVersionId.ToString("N");
        }
        assemblyIdentity[assembly] = identity;
        return identity;
    }

    /// <summary>The hash of a mod's source: a file's bytes, or every <c>*.cs</c> file of a folder (relative path and bytes, sorted).</summary>
    private static ulong SourceHash(string path)
    {
        var fp = new HandbookFingerprint().Add("ebh-source");
        if (File.Exists(path))
        {
            // In chunks: the source may be a mod zip with assets.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            byte[] buffer = new byte[1 << 20];
            int read;
            while ((read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)) > 0)
            {
                fp.AddBytes(buffer.AsSpan(0, read));
            }
            return fp.GetHash();
        }
        if (!Directory.Exists(path))
        {
            throw new FileNotFoundException("the mod source is gone", path);
        }
        var files = Directory.GetFiles(path, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(path, f).Replace('\\', '/'), Full: f))
            .OrderBy(f => f.Relative, StringComparer.Ordinal)
            .ToList();
        fp.Add(files.Count);
        foreach ((string relative, string full) in files)
        {
            fp.Add(relative).AddBytes(File.ReadAllBytes(full));
        }
        return fp.GetHash();
    }

    private void Failed(string? what, Exception ex)
    {
        if (once.First("fingerprint-failed"))
        {
            logger.Warning("[EvenBetterHandbook] the handbook cache could not fingerprint {0}; its page is always rebuilt (further failures are not logged): {1}",
                what ?? "a stack", ex);
        }
    }
}
