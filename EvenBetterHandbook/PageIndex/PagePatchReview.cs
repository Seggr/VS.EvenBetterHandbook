using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What other mods' patches on the page builder allow right now.</summary>
/// <param name="WholePage">Every section needs the full stack list.</param>
/// <param name="Sections">Sections with code of another mod that nobody reviewed, in them or around them: they need it when the others do not, and
/// nothing they come to may be remembered. With <paramref name="WholePage"/> too.</param>
/// <param name="AllRecipes">"Created by" needs every grid recipe.</param>
internal sealed record PagePatchLimits(bool WholePage, IReadOnlySet<MethodBase> Sections, bool AllRecipes);

/// <summary>
/// Looks at other mods' Harmony patches on vanilla's item page builder, or on its meal page (DES-0005 section 5). A postfix is harmless: it gets the full stack
/// list back (<see cref="PageBuilderPatches"/>). What runs before or inside a section, or uses the list of fuels made from the short stack
/// list, may miss something, so it needs a review: read what it does, add it to <see cref="Reviewed"/>. Until then its section, or the whole
/// page, is built from the full list; that costs time and never content. Mods may patch at any time: every page asks again (about 0.01 ms per
/// patched method). Main thread.
/// </summary>
internal sealed class PagePatchReview
{
    /// <summary>The parameter with every handbook stack.</summary>
    public const string StacksParameter = "allStacks";

    /// <summary>The parameter with the fuels among them. Of the lists the builder makes itself only this one is shorter with the index: it
    /// keeps the hottest fuel, not all. Containers, molds, anvils and the blocks that drop the item are complete.</summary>
    public const string FuelsParameter = "fuels";

    /// <summary>
    /// Reviewed patches: <c>type.method</c>, or <c>type.*</c>. They do not look at the stack list before the section is done, and take only
    /// the highest temperature from the fuels. Read in the versions in <see cref="PageReviewedMods"/>.
    /// </summary>
    private static readonly HashSet<string> Reviewed = new(StringComparer.Ordinal)
    {
        "AttributeRenderingLibrary.HarmonyPatches.AttributeRedirectionPatch.*",
        "AttributeRenderingLibrary.HarmonyPatches.Handbook.CollectibleBehaviorHandbookTextAndExtraInfo_addCreatedByInfo_Patch.*",
        "AttributeRenderingLibrary.HarmonyPatches.Handbook.CollectibleBehaviorHandbookTextAndExtraInfo_addProcessesIntoInfo_Patch.*",
        "ACulinaryArtillery.GetHandbookCreatedByPatch.*",
        "ACulinaryArtillery.GetHandbookIngredientForPatch.*",
        "ACulinaryArtillery.GetHandbookProcessesIntoPatch.*",
        "ACulinaryArtillery.GetHandbookStorablePatch.*",
        "ACulinaryArtillery.GetHandbookStoredInPatch.*",
        "DairyPlus.Util.CheesePotCreatedByPatch.*",
        "DairyPlus.Util.CheesePotIngredientPatch.*",
        "LTOCookingPlus.HandbookGrindFix.Transpiler",
        // On a meal page's nutrition facts: the first caps the number of slots by the recipe, the second replaces facts that failed.
        "LTOCookingPlus.HandbookMealFix.Prefix",
        "LTOCookingPlus.HandbookMealFix.Finalizer",
        "LTOCookingPlus.HandbookUses.Transpiler",
        // On meal pages, for the mod's own recipes only: whether anything that fits an ingredient feeds (every item that fits is on the short
        // list), its own nutrition facts, and the heading of its pot roast.
        "RusticCookery.RoastHandbookPatch.NutritionPrefix",
        "RusticCookery.RoastHandbookPatch.NutritionPostfix",
        "RusticCookery.RoastHandbookPatch.Prefix",
        PageGroupedItems.Transpiler,
    };

    private readonly MethodBase page;
    private readonly MethodBase? createdBy;
    private readonly List<(MethodBase Method, int Stacks, int Fuels)> methods = new();
    private readonly List<MethodBase> slideshow;
    private readonly MethodInfo restore;
    private readonly ILogger logger;
    private readonly HandbookOnceLog once;

    /// <param name="page">The builder's method that makes the whole page.</param>
    /// <param name="createdBy">Its section that reads the grid recipes, or null.</param>
    /// <param name="sections">Every method that gets the stack list or the fuels (<see cref="Uses"/>).</param>
    /// <param name="slideshow">The methods of the recipe slideshow, which looks for ingredients in the stack list while it is made.</param>
    /// <param name="restore">EvenBetterHandbook's postfix that puts the full list back: without it no section may get a short one.</param>
    public PagePatchReview(MethodBase page, MethodBase? createdBy, IEnumerable<MethodBase> sections, IEnumerable<MethodBase> slideshow, MethodInfo restore,
        ILogger logger, HandbookOnceLog once)
    {
        this.page = page;
        this.createdBy = createdBy;
        this.slideshow = slideshow.ToList();
        this.restore = restore;
        this.logger = logger;
        this.once = once;
        foreach (MethodBase method in sections.Append(page).Distinct())
        {
            methods.Add((method, IndexOf(method, StacksParameter, typeof(ItemStack[])), IndexOf(method, FuelsParameter, typeof(List<ItemStack>))));
        }
    }

    /// <summary>Whether <paramref name="method"/> gets the stack list or the fuels.</summary>
    public static bool Uses(MethodBase method)
        => IndexOf(method, StacksParameter, typeof(ItemStack[])) >= 0 || IndexOf(method, FuelsParameter, typeof(List<ItemStack>)) >= 0;

    public static int IndexOf(MethodBase method, string name, Type type)
        => Array.FindIndex(method.GetParameters(), p => p.Name == name && p.ParameterType == type);

    /// <summary>What the patches of this moment allow. Names every mod that costs time, once per game session.</summary>
    public PagePatchLimits Check()
    {
        bool wholePage = false;
        bool allRecipes = false;
        HashSet<MethodBase>? full = null;
        foreach ((MethodBase method, int stacks, int fuels) in methods)
        {
            Patches? info = PagePatchInfo.Of(method);
            if (stacks >= 0 && method != page && info?.Postfixes.Any(p => p.PatchMethod == restore) != true)
            {
                // Somebody took it off.
                wholePage = true;
            }
            foreach ((Patch patch, bool inside, bool before) in Unreviewed(info))
            {
                bool renamed = Has(patch, "__args") || Renames(patch);
                bool usesFuels = fuels >= 0 && (inside || Uses(patch, FuelsParameter, fuels));
                bool rewrites = inside || before;
                bool costs = false;
                bool section = method != page && (renamed || usesFuels || (stacks >= 0 && (rewrites || SeesShortList(patch, stacks))));
                if (section)
                {
                    (full ??= new HashSet<MethodBase>()).Add(method);
                    costs = true;
                }
                if (renamed || usesFuels || (method == page && (rewrites || SeesShortList(patch, stacks))))
                {
                    wholePage = costs = true;
                }
                if (method == createdBy && rewrites)
                {
                    allRecipes = costs = true;
                }
                if (costs)
                {
                    Report(patch, method);
                }
            }
        }
        foreach (MethodBase method in slideshow)
        {
            foreach ((Patch patch, _, _) in Unreviewed(PagePatchInfo.Of(method)))
            {
                wholePage = allRecipes = true;
                Report(patch, method);
            }
        }
        return new PagePatchLimits(wholePage, full ?? NoSections, allRecipes);
    }

    private static readonly HashSet<MethodBase> NoSections = new();

    /// <summary>Other mods' patches nobody reviewed; whether each changes the method's code (inside) or runs around it and may keep it from
    /// running (before).</summary>
    private static IEnumerable<(Patch Patch, bool Inside, bool Before)> Unreviewed(Patches? info)
    {
        if (info is null)
        {
            return Array.Empty<(Patch, bool, bool)>();
        }
        return info.Transpilers.Concat(info.InnerPrefixes).Concat(info.InnerPostfixes).Select(p => (Patch: p, Inside: true, Before: false))
            .Concat(info.Prefixes.Concat(info.Finalizers).Select(p => (Patch: p, Inside: false, Before: true)))
            .Concat(info.Postfixes.Select(p => (Patch: p, Inside: false, Before: false)))
            .Where(p => PageCodeReview.IsForeign(p.Patch) && !Reviewed.Contains(PageCodeReview.NameOf(p.Patch))
                && !Reviewed.Contains(PageCodeReview.TypeOf(p.Patch) + ".*"));
    }

    /// <summary>A postfix that takes the stack list and asks to run before EvenBetterHandbook puts the full one back.</summary>
    private static bool SeesShortList(Patch patch, int stacks)
        => stacks >= 0 && Uses(patch, StacksParameter, stacks)
            && (patch.priority == PageBuilderPatches.Outermost || patch.before?.Contains(EvenBetterHandbookModSystem.HarmonyId) == true);

    private static bool Uses(Patch patch, string name, int index) => Has(patch, name) || Has(patch, "__" + index);

    private static bool Has(Patch patch, string parameter) => patch.PatchMethod?.GetParameters().Any(p => p.Name == parameter) != false;

    /// <summary>Whether the patch gives parameters other names, so that theirs say nothing.</summary>
    private static bool Renames(Patch patch)
        => patch.PatchMethod is not { } method || method.IsDefined(typeof(HarmonyArgument), true)
            || method.DeclaringType?.IsDefined(typeof(HarmonyArgument), true) == true
            || method.GetParameters().Any(p => p.IsDefined(typeof(HarmonyArgument), true));

    private void Report(Patch patch, MethodBase method)
    {
        string owner = patch.owner ?? "?";
        if (once.First("page-builder-patch:" + owner))
        {
            logger.Notification("Item pages: Another mod ({0}) patches {1}.{2} with {3}, which EvenBetterHandbook does not know; what it may change is built from every item and opens slower (this is not an error).",
                owner, method.DeclaringType?.Name, method.Name, PageCodeReview.NameOf(patch));
        }
    }
}
