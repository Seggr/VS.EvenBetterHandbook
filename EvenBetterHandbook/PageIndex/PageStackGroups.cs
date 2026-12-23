using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Search;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// Makes the slideshows of a list of stacks as the page builder does (VS 1.22.7): the first stack is taken off, and its slideshow takes the
/// ones grouped with it (<c>handbook.groupBy</c>) off too. The game's constructor looks through the whole rest for that; here it gets the
/// stacks that may be grouped only, and still picks from them itself. Main thread, for one list.
/// </summary>
internal sealed class PageStackGroups
{
    private static readonly ConstructorInfo?[] Constructors =
    {
        AccessTools.DeclaredConstructor(typeof(SlideshowItemstackTextComponent),
            new[] { typeof(ICoreClientAPI), typeof(ItemStack), typeof(List<ItemStack>), typeof(double), typeof(EnumFloat), typeof(Action<ItemStack>) }),
        AccessTools.DeclaredConstructor(typeof(SlideshowItemstackTextComponent),
            new[] { typeof(ICoreClientAPI), typeof(ItemStack), typeof(List<ItemStack>), typeof(double), typeof(EnumFloat), typeof(string), typeof(Action<ItemStack>) }),
    };

    private static readonly MethodInfo? Match = AccessTools.Method(typeof(WildcardUtil), nameof(WildcardUtil.Match), new[] { typeof(AssetLocation), typeof(AssetLocation) });

    /// <summary>AttributeRenderingLibrary lets a stack have a <c>handbook</c> of its own; the others are not changed.</summary>
    private const string Redirection = "AttributeRenderingLibrary.HarmonyPatches.AttributeRedirectionPatch";

    private readonly List<ItemStack> list;
    private readonly ItemStack first;
    private readonly bool asTheGame;
    private readonly Dictionary<ItemStack, int> places = new(ReferenceEqualityComparer.Instance);
    private readonly bool[] taken;
    private readonly ItemStack[] all;
    private HandbookPrefixIndex<int>? byCode;
    private int[] always = Array.Empty<int>();
    private int left;
    private int passed;

    /// <param name="first">The stack taken off already.</param>
    /// <param name="list">The rest.</param>
    public PageStackGroups(ItemStack first, List<ItemStack> list)
    {
        this.list = list;
        this.first = first;
        all = list.ToArray();
        taken = new bool[all.Length];
        left = all.Length;
        foreach (ItemStack? stack in all)
        {
            // The game takes the first of two entries that are the same stack: not worth knowing.
            if (stack?.Collectible?.Code is null || ReferenceEquals(stack, first) || !places.TryAdd(stack, places.Count))
            {
                asTheGame = true;
                return;
            }
        }
        asTheGame = Match is null || Constructors.Any(c => c is null) || Constructors.Append<MethodBase?>(Match).Any(ChangedByOthers);
    }

    /// <summary>Whether this still knows <paramref name="stacks"/>: only this class and taking off the first entry changed it.</summary>
    public bool Knows(List<ItemStack> stacks) => ReferenceEquals(stacks, list) && (asTheGame || stacks.Count <= left);

    /// <summary>The slideshow of <paramref name="stack"/>, which is off the list already.</summary>
    public SlideshowItemstackTextComponent Make(ICoreClientAPI capi, ItemStack stack, double size, EnumFloat floatType, Action<ItemStack> onClick)
    {
        SlideshowItemstackTextComponent component;
        if (asTheGame || !(ReferenceEquals(stack, first) || (places.TryGetValue(stack, out int place) && Take(place))) || HasOwnHandbook(stack)
            || (stack.Collectible.GetCollectibleInterface<IHandbookGrouping>() is { } grouping && !IsGame(grouping)))
        {
            component = AsTheGame();
        }
        else if (stack.Collectible.Attributes?["handbook"]?["groupBy"]?.AsArray<string>() is not { } groups)
        {
            // It takes nothing but the first stack itself, which is not there any more.
            component = new SlideshowItemstackTextComponent(capi, stack, null, size, floatType, onClick);
        }
        else
        {
            component = Grouped(groups);
        }
        left = list.Count;
        return component;

        SlideshowItemstackTextComponent AsTheGame()
        {
            int before = list.Count;
            var made = new SlideshowItemstackTextComponent(capi, stack, list, size, floatType, onClick);
            if (!asTheGame && list.Count != before)
            {
                var rest = new HashSet<ItemStack>(list, ReferenceEqualityComparer.Instance);
                for (int i = 0; i < all.Length; i++)
                {
                    taken[i] |= !rest.Contains(all[i]);
                }
            }
            return made;
        }

        SlideshowItemstackTextComponent Grouped(string?[] groups)
        {
            int[] places;
            try
            {
                var grouping = stack.Collectible.GetCollectibleInterface<IHandbookGrouping>();
                places = PlacesFor(groups.Select(g => grouping?.GetWildcardForHandbookGrouping(g!, stack) ?? g!));
            }
            catch (Exception)
            {
                // Let the game find out.
                return AsTheGame();
            }
            List<ItemStack> few = places.Select(p => all[p]).ToList();
            var made = new SlideshowItemstackTextComponent(capi, stack, few, size, floatType, onClick);
            if (few.Count < places.Length)
            {
                int next = 0;
                foreach (int p in places)
                {
                    if (next < few.Count && ReferenceEquals(few[next], all[p]))
                    {
                        next++;
                    }
                    else
                    {
                        taken[p] = true;
                    }
                }
                list.RemoveAll(s => taken[this.places[s]]);
            }
            return made;
        }
    }

    /// <summary>The places of the stacks these wildcards may take and of the ones a grouped slideshow always takes, in the list's order.</summary>
    private int[] PlacesFor(IEnumerable<string> wildcards)
    {
        if (byCode is null)
        {
            var codes = new List<(string, int)>();
            var open = new List<int>();
            for (int i = 0; i < all.Length; i++)
            {
                CollectibleObject collectible = all[i].Collectible;
                var grouping = collectible.GetCollectibleInterface<IHandbookGrouping>();
                if (collectible.Attributes?["handbook"]?["isDuplicate"].AsBool() == true || HasOwnHandbook(all[i]) || (grouping is not null && !IsGame(grouping)))
                {
                    open.Add(i);
                }
                else
                {
                    codes.Add(((grouping?.GetCodeForHandbookGrouping(all[i]) ?? collectible.Code).Path, i));
                }
            }
            always = open.ToArray();
            byCode = new HandbookPrefixIndex<int>(codes);
        }
        return wildcards.SelectMany(w => byCode.WithPrefix(HandbookPrefixIndex<int>.LiteralPrefix(w[(w.IndexOf(':') + 1)..].ToLowerInvariant())))
            .Concat(always).Where(p => !taken[p]).Distinct().Order().ToArray();
    }

    /// <summary>Notes that the stack at <paramref name="place"/> is off the list, and with it the ones before: the builder made something else
    /// of them. False: it was off before.</summary>
    private bool Take(int place)
    {
        bool there = !taken[place];
        for (; passed <= place; passed++)
        {
            taken[passed] = true;
        }
        return there;
    }

    private static bool HasOwnHandbook(ItemStack stack) => stack.Collectible.Attributes?.Token?["ARL_attributes"]?["handbook"] is not null;

    private static bool IsGame(IHandbookGrouping grouping) => PageCodeReview.IsGame(grouping.GetType().Assembly);

    private static bool ChangedByOthers(MethodBase? method) => Harmony.GetPatchInfo(method) is { } info
        && info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers).Concat(info.InnerPrefixes).Concat(info.InnerPostfixes)
            .Any(p => p.owner != EvenBetterHandbookModSystem.HarmonyId && p.PatchMethod.DeclaringType?.FullName != Redirection);
}
