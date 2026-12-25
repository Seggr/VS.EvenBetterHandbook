using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// The fingerprint of everything an item's facts are made from (DES-0005 section 7): when it is the one of the last load, the saved facts
/// are used and the item is not asked at all. Reads plain fields only, on ONE worker thread. Nothing that differs after a restart may enter
/// it, nor anything that differs between worlds: tags go in by name, items by code, code by module id, sets sorted.
/// </summary>
internal sealed class PageFactHasher
{
    /// <summary>Raise when <see cref="PageFactReader"/> or this class reads something else: every saved fact is then made anew.</summary>
    public const int LogicVersion = 4;

    /// <summary>Raise when the hashes of the saved outputs (<see cref="RecipeHash"/>, <see cref="CraftingHash"/>) are made from something else, or
    /// <see cref="PageOutputs"/> remembers them by another rule: only they are made anew.</summary>
    public const int OutputsVersion = 3;

    private readonly IWorldAccessor world;
    private readonly HandbookCodeIdentity codes;
    private readonly HandbookTagTable tags;
    private readonly HashSet<string> ignored;
    private readonly Dictionary<Type, ulong> types = new();
    private readonly Dictionary<string, ulong> domains;

    public PageFactHasher(IWorldAccessor world, HandbookCodeIdentity codes, HandbookTagTable tags)
    {
        this.world = world;
        this.codes = codes;
        this.tags = tags;
        ignored = new HashSet<string>(GlobalConstants.IgnoredStackAttributes ?? Array.Empty<string>(), StringComparer.Ordinal);
        domains = world.Collectibles.Where(c => c?.Code is not null && !c.IsMissing)
            .GroupBy(c => c.Code.Domain, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g =>
            {
                var fp = new HandbookFingerprint();
                foreach (string code in g.Select(c => PageKey.Of(c.ItemClass == EnumItemClass.Block, c.Code.Path)).Order(StringComparer.Ordinal))
                {
                    fp.Add(code);
                }
                return fp.GetHash();
            }, StringComparer.Ordinal);
    }

    /// <summary>The name of the folder for facts made by this version of the game and of this code.</summary>
    public static ulong FolderKey()
    {
        var fp = new HandbookFingerprint().Add("ebh-page-index").Add(PageIndexFile.FormatVersion).Add(LogicVersion).Add(GameVersion.LongGameVersion);
        foreach (string attribute in (GlobalConstants.IgnoredStackAttributes ?? Array.Empty<string>()).Order(StringComparer.Ordinal))
        {
            fp.Add(attribute);
        }
        return fp.GetHash();
    }

    /// <summary>The item's JSON: its attributes, then the properties of its behaviours. Without the block numbers worldgen writes into the
    /// attributes: they differ between worlds, and no fact is made from them.</summary>
    public static string Text(CollectibleObject collectible)
    {
        var text = new StringBuilder(HandbookAttributeText.Of(collectible.Attributes, codeOf: null));
        foreach (CollectibleBehavior behavior in Behaviors(collectible))
        {
            text.Append('\n').Append(behavior.propertiesAtString);
        }
        return text.ToString();
    }

    /// <summary>
    /// Adds what the facts of <paramref name="collectible"/> are made from to <paramref name="fp"/>. <paramref name="part"/> (the key dump) is
    /// told where each kind of input starts. Throws when something cannot be read: such an item is asked at every load.
    /// </summary>
    public void Add(HandbookFingerprint fp, CollectibleObject collectible, IReadOnlyList<ItemStack> stacks, PageReviewResult review, string text,
        Action<string>? part = null)
    {
        part?.Invoke("item");
        fp.Add((int)collectible.ItemClass).Add(collectible.Code.ToString());
        part?.Invoke("json");
        fp.Add(text);

        part?.Invoke("code");
        fp.Add(TypeHash(collectible.GetType()));
        foreach (CollectibleBehavior behavior in Behaviors(collectible))
        {
            fp.Add(TypeHash(behavior.GetType()));
        }
        fp.Add((uint)review.Unknown);
        fp.Add(review.Codes.Count);
        foreach (string code in review.Codes)
        {
            fp.Add(code);
        }
        fp.Add(review.Reviewed.Count);
        foreach (string code in review.Reviewed)
        {
            fp.Add(code);
        }

        part?.Invoke("tags");
        fp.Add(tags.Set(collectible.Tags));

        part?.Invoke("props");
        fp.Add(collectible.Tool.HasValue).Add(collectible.CombustibleProps?.BurnTemperature ?? 0);
        Add(fp, collectible.CombustibleProps?.SmeltedStack);
        Add(fp, collectible.GrindingProps?.GroundStack);
        Add(fp, collectible.CrushingProps?.CrushedStack);
        fp.Add(collectible.TransitionableProps?.Length ?? -1);
        foreach (TransitionableProperties? change in collectible.TransitionableProps ?? Array.Empty<TransitionableProperties>())
        {
            fp.Add((int)(change?.Type ?? EnumTransitionType.None));
            Add(fp, change?.TransitionedStack);
        }
        // Variants enter the code; the ore is read from the variant itself.
        fp.Add(collectible is ItemOre ? collectible.Variant?["ore"] : null);
        AddLive(fp, collectible);

        part?.Invoke("drops");
        if (collectible is Block block)
        {
            Add(fp, block.Drops);
            Add(fp, block.GetBehavior<BlockBehaviorHarvestable>()?.harvestedStacks);
            Add(fp, block.GetBehavior<BlockBehaviorFruitingBush>()?.harvestedStacks);
            if (block is BlockReeds)
            {
                // Its drops are those of two of its variants.
                foreach (string state in new[] { "normal", "harvested" })
                {
                    Add(fp, world.GetBlock(block.CodeWithVariant("state", state))?.Drops);
                }
            }
        }

        // Codes read through these resolve to nothing while the mod they name is absent, or lost the item: its list of codes goes in. The
        // blocks drop another variant of theirs.
        part?.Invoke("domains");
        if (review.Codes.Count > 0 || collectible is BlockLootVessel or BlockBed or BlockFenceGate or BlockFenceGateRoughHewn or BlockGroundAndSideAttachable
                or BlockSimpleCoating or BlockTroughDoubleBlock or BlockVines or BlockSkep || Behaviors(collectible).Any(b => b is CollectibleBehaviorSqueezable))
        {
            AddDomains(fp, collectible.Code.Domain + ": game: " + text);
        }

        part?.Invoke("stacks");
        var kinds = new SortedSet<string>(StringComparer.Ordinal);
        foreach (ItemStack stack in stacks)
        {
            kinds.Add(Attributes(stack.Attributes));
        }
        fp.Add(kinds.Count);
        foreach (string kind in kinds)
        {
            fp.Add(kind);
        }
    }

    /// <summary>What the facts take from the behaviours themselves: made from their JSON, which is hashed too, but other mods change it in
    /// code afterwards.</summary>
    private void AddLive(HandbookFingerprint fp, CollectibleObject collectible)
    {
        foreach (CollectibleBehavior behavior in Behaviors(collectible))
        {
            switch (behavior)
            {
                case CollectibleBehaviorSqueezable squeezable:
                    fp.Add(squeezable.ReturnStacks?.Length ?? -1);
                    foreach (JsonItemStack? returned in squeezable.ReturnStacks ?? Array.Empty<JsonItemStack>())
                    {
                        Add(fp, returned);
                    }
                    fp.Add(squeezable.SqueezedLiquid?.Code?.ToString());
                    break;
                case CollectibleBehaviorGroundStoredProcessable processable:
                    Add(fp, processable.ProcessedStacks);
                    Add(fp, processable.RemainingItem);
                    break;
                case BlockBehaviorDisplay display:
                    fp.Add(display.PlacementSurfaces?.Length ?? -1);
                    foreach (PlacementSurface? surface in display.PlacementSurfaces ?? Array.Empty<PlacementSurface>())
                    {
                        fp.Add(surface?.DisplayCategory);
                    }
                    break;
            }
        }
        if (collectible is BlockFruitTreeBranch { TypeProps: { } trees })
        {
            fp.Add(trees.Count);
            foreach ((string tree, FruitTreeTypeProperties? props) in trees.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                fp.Add(tree);
                Add(fp, props?.FruitStacks);
            }
        }
    }

    /// <summary>The hash of what decides which ingredients an item fits, besides its code.</summary>
    public ulong MatchHash(CollectibleObject collectible) => new HandbookFingerprint().Add(tags.Set(collectible.Tags)).GetHash();

    /// <summary>The hash of what decides which items fit <paramref name="ingredient"/>.</summary>
    public ulong IngredientHash(IRecipeIngredientBase ingredient)
    {
        var fp = new HandbookFingerprint().Add((int)ingredient.Type).Add(ingredient.Code?.ToString()).Add((int)ingredient.MatchingType);
        foreach (string[]? variants in new[] { ingredient.AllowedVariants, ingredient.SkipVariants })
        {
            fp.Add(variants?.Length ?? -1);
            foreach (string variant in variants ?? Array.Empty<string>())
            {
                fp.Add(variant);
            }
        }
        return fp.Add(tags.Condition(ingredient.Tags)).GetHash();
    }

    /// <summary>
    /// The hash of everything a grid recipe's output and returned stacks come from: the recipe, the items it makes with their code, and the items it
    /// names as ingredients (how long those last may go over to the output).
    /// </summary>
    /// <param name="recipe">The recipe.</param>
    /// <param name="itemHash">The hash of an item (<see cref="ItemHash"/>).</param>
    public ulong RecipeHash(GridRecipe recipe, System.Func<CollectibleObject, ulong> itemHash)
    {
        void AddStack(HandbookFingerprint fp, AssetLocation? code, EnumItemClass type, ItemStack? stack)
        {
            Add(fp, type, code, stack);
            fp.Add(stack?.StackSize ?? -1);
            if (stack?.Collectible is { } collectible)
            {
                fp.Add(itemHash(collectible)).Add(HandbookFingerprinter.Canonical(stack.Attributes));
            }
        }
        var fp = new HandbookFingerprint().Add(codes.NameOf(recipe.GetType())).Add(recipe.Name?.ToString()).Add(recipe.Width).Add(recipe.Height).Add(recipe.Shapeless)
            .Add(recipe.AverageDurability).Add(recipe.CopyAttributesFrom).Add(string.Join('\n', recipe.MergeAttributesFrom ?? Array.Empty<string>()))
            .Add(recipe.Attributes?.ToString());
        AddStack(fp, recipe.Output?.Code, recipe.Output?.Type ?? EnumItemClass.Item, recipe.Output is { } output ? HandbookComponentScan.ResolvedField?.Invoke(output) : null);
        fp.Add(recipe.Output?.RecipeAttributes?.ToString()).Add(recipe.ResolvedIngredients?.Length ?? -1);
        foreach (CraftingRecipeIngredient? ingredient in recipe.ResolvedIngredients ?? Array.Empty<CraftingRecipeIngredient?>())
        {
            fp.Add(ingredient is not null);
            if (ingredient is null)
            {
                continue;
            }
            fp.Add(codes.NameOf(ingredient.GetType())).Add(IngredientHash(ingredient)).Add(ingredient.Quantity).Add(ingredient.Consume).Add(ingredient.IsTool).Add(ingredient.Id)
                .Add(ingredient.RecipeAttributes?.ToString()).Add(HandbookFingerprinter.Canonical(ingredient.ResolvedAttributes)).Add(ingredient.ReturnedStack is not null);
            // By code: the ingredient's own stack may not be there yet.
            if (ingredient is { MatchingType: EnumRecipeMatchType.Exact, Code: { } code })
            {
                CollectibleObject? named = ingredient.Type == EnumItemClass.Block ? world.GetBlock(code) : world.GetItem(code);
                fp.Add(named is null ? 0ul : itemHash(named));
            }
            if (ingredient.ReturnedStack is { } returned)
            {
                AddStack(fp, returned.Code, returned.Type, returned.ResolvedItemstack);
            }
        }
        return fp.GetHash();
    }

    /// <summary>The hash of an item's code, JSON and what else crafting looks at (<see cref="CraftingHash"/>).</summary>
    public ulong ItemHash(CollectibleObject collectible)
    {
        var fp = new HandbookFingerprint().Add(TypeHash(collectible.GetType())).Add(Text(collectible)).Add(CraftingHash(collectible));
        foreach (CollectibleBehavior behavior in Behaviors(collectible))
        {
            fp.Add(TypeHash(behavior.GetType()));
        }
        return fp.GetHash();
    }

    /// <summary>
    /// The hash of the properties crafting looks at besides an item's code and JSON (VS 1.22.7 <c>CollectibleObject.OnCreatedByCrafting</c>): an output
    /// that spoils gets a state of its own, one may get the durability of what it is made from, and ingredients are matched by tags.
    /// </summary>
    public ulong CraftingHash(CollectibleObject collectible)
    {
        var fp = new HandbookFingerprint().Add(collectible.Durability).Add(tags.Set(collectible.Tags)).Add(collectible.TransitionableProps?.Length ?? -1);
        var domains = new SortedSet<string>(StringComparer.Ordinal);
        foreach (TransitionableProperties? change in collectible.TransitionableProps ?? Array.Empty<TransitionableProperties>())
        {
            HandbookFingerprinter.AddTransition(fp, change, domains);
        }
        return fp.GetHash();
    }

    /// <summary>The behaviours of an item, a block's own included, each once and in their order.</summary>
    private static IEnumerable<CollectibleBehavior> Behaviors(CollectibleObject collectible)
    {
        IEnumerable<CollectibleBehavior?> all = collectible.CollectibleBehaviors ?? Array.Empty<CollectibleBehavior>();
        if (collectible is Block { BlockBehaviors: { } own })
        {
            all = all.Concat(own);
        }
        return all.OfType<CollectibleBehavior>().Distinct<CollectibleBehavior>(ReferenceEqualityComparer.Instance);
    }

    /// <summary>The names of a type's base classes; for other mods' classes the build too (the game's version is in the folder's name).</summary>
    private ulong TypeHash(Type type)
    {
        if (!types.TryGetValue(type, out ulong hash))
        {
            var fp = new HandbookFingerprint();
            for (Type? t = type; t is not null && t != typeof(object); t = t.BaseType)
            {
                fp.Add(codes.NameOf(t)).Add(PageCodeReview.IsGame(t.Assembly) ? null : codes.Of(t.Assembly));
            }
            types[type] = hash = fp.GetHash();
        }
        return hash;
    }

    /// <summary>Adds the list of codes of every asset domain <paramref name="text"/> mentions.</summary>
    private void AddDomains(HandbookFingerprint fp, string text)
    {
        var named = new SortedSet<string>(StringComparer.Ordinal);
        for (int colon = text.IndexOf(':'); colon >= 0; colon = text.IndexOf(':', colon + 1))
        {
            int start = colon;
            while (start > 0 && (char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '-'))
            {
                start--;
            }
            if (start < colon)
            {
                named.Add(text[start..colon].ToLowerInvariant());
            }
        }
        foreach (string domain in named)
        {
            if (domains.TryGetValue(domain, out ulong codesHash))
            {
                fp.Add(domain).Add(codesHash);
            }
        }
    }

    private void Add(HandbookFingerprint fp, BlockDropItemStack?[]? drops)
    {
        fp.Add(drops?.Length ?? -1);
        foreach (BlockDropItemStack? drop in drops ?? Array.Empty<BlockDropItemStack?>())
        {
            Add(fp, drop?.Type, drop?.Code, drop?.ResolvedItemstack);
            // A random item: what it can become is in its own JSON.
            if (drop?.ResolvedItemstack?.Collectible is IResolvableCollectible and CollectibleObject random)
            {
                string text = Text(random);
                fp.Add(TypeHash(random.GetType())).Add(text).Add(Attributes(drop.ResolvedItemstack.Attributes));
                AddDomains(fp, random.Code.Domain + ": game: " + text);
            }
        }
    }

    private static void Add(HandbookFingerprint fp, JsonItemStack? stack) => Add(fp, stack?.Type, stack?.Code, stack?.ResolvedItemstack);

    /// <summary>An output: its code, and the item it stands for when a mod made that another one.</summary>
    private static void Add(HandbookFingerprint fp, EnumItemClass? type, AssetLocation? code, ItemStack? resolved)
    {
        string? named = code is null ? null : PageKey.Of(type == EnumItemClass.Block, code.ToString());
        string? actual = resolved?.Collectible?.Code is { } own ? PageKey.Of(resolved.Collectible.ItemClass == EnumItemClass.Block, own.ToString()) : null;
        fp.Add(named).Add(actual == named ? null : actual);
    }

    /// <summary>A stack's attributes as text, sorted, without the ones the game ignores when it compares stacks.</summary>
    private string Attributes(ITreeAttribute? attributes)
        => string.Join(";", (attributes ?? Enumerable.Empty<KeyValuePair<string, IAttribute>>())
            .Where(p => !ignored.Contains(p.Key))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key.Length + ":" + p.Key + "=" + HandbookFingerprinter.Canonical(p.Value)));
}
