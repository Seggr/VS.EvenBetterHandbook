using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.PageIndex;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;
using Builder = Vintagestory.GameContent.CollectibleBehaviorHandbookTextAndExtraInfo;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Tells where the time of an opened page goes: which section of the page builder, and whose code (config <c>LogPageTimings</c> only; part of
/// <see cref="PageOpenTimings"/>). Non-replacing Harmony patches (<see cref="EvenBetterHandbookModSystem.HarmonyId"/>), which do nothing while
/// no page is being built:
/// <list type="bullet">
/// <item>Around every section method of vanilla's item page builder and meal page.</item>
/// <item>Around other mods' patch methods themselves, for the methods only a page being built runs (<see cref="IsPageOnly"/>), so their time is
/// counted for the mod whose Harmony id put them there. Code a transpiler put into a method cannot be told from the method's own.</item>
/// <item>Around EvenBetterHandbook's own patches there that do work.</item>
/// </list>
/// Methods of items, behaviours, recipes and page codes are not patched again for it: Harmony takes a method's old detour away before it makes
/// the new one, and the new one can be lost while the runtime recompiles the method. Build workers and the page index read those methods, then
/// or at a later rebuild, and what they read without the other mods' patches would be saved. Mods with patches there are named instead
/// (<see cref="NotTimed"/>).
/// Counting itself takes a fraction of a microsecond per call, which shows for a patch that is called for every stack of the handbook. Main
/// thread. A patch never throws into the game.
/// </summary>
internal static class PagePartTimings
{
    /// <summary>The time before the builder's first section: choosing the stacks, other mods' prefixes, the item's name and picture.</summary>
    private const string Begin = "(start)";

    /// <summary>A link's page is looked up right before the page opens; anything older belongs to something else.</summary>
    private const double LinkGapMs = 50;

    /// <summary>What the meal page does besides its sections and is worth a name of its own.</summary>
    private static readonly string[] MealWork = ["getNutritionFacts"];

    /// <summary>Methods of the item page builder that are asked without a page too.</summary>
    private static readonly HashSet<string> FactMethods = new(StringComparer.Ordinal) { "getjuiceableProps", "getDistillationProps" };

    /// <summary>Methods of items, blocks and their behaviours that the builder asks.</summary>
    private static readonly HashSet<string> ItemMethods = new(StringComparer.Ordinal)
    {
        "GetHeldItemInfo", "GetHeldItemName", "GetNutritionProperties", "GetTransitionableProperties", "GetDropsForHandbook", "GetHandbookDropsFromBreakDrops",
        "OnHandbookPageComposed", "GetHandbookStacks", "OnCreatedByCrafting", "GetCollectibleInterface",
    };

    private static readonly Dictionary<MethodBase, string> Owners = new();
    private static readonly Dictionary<MethodBase, Patches> Seen = new();
    private static readonly HashSet<MethodBase> Timed = new();
    private static readonly Dictionary<MethodBase, string[]> Untimed = new();
    private static readonly PageTimeSheet Sheet = new();
    private static Harmony? harmony;
    private static ILogger? logger;
    private static int thread;
    private static bool building;
    private static bool failed;
    private static int links;
    private static long linkStarted, linkEnded, linkTicks;

    /// <summary>Puts the patches on that do not depend on other mods. Contains failures of single methods.</summary>
    public static void Start(Harmony patches, ILogger log)
    {
        harmony = patches;
        logger = log;
        thread = Environment.CurrentManagedThreadId;
        failed = false;
        foreach (string name in new[] { "PagePrefix", "MealPrefix", nameof(PageBuilderPatches.For), "SearchFor", "GridDone", "PiesFor" })
        {
            Time(AccessTools.DeclaredMethod(typeof(PageBuilderPatches), name), EvenBetterHandbookModSystem.HarmonyId);
        }
        foreach (MethodInfo? section in PageSectionProbe.SectionMethods.Select(name => AccessTools.DeclaredMethod(typeof(Builder), name))
                     .Concat(PageSectionProbe.MealSectionMethods.Concat(MealWork).Select(name => AccessTools.DeclaredMethod(typeof(GuiHandbookMealRecipePage), name))))
        {
            Put(section, nameof(SectionPrefix), nameof(SectionPostfix));
        }
        // Workers ask this one too, but none runs yet: the timings start with the mod, before any world.
        Put(AccessTools.DeclaredMethod(typeof(GuiHandbookItemStackPage), nameof(GuiHandbookItemStackPage.PageCodeForStack)), nameof(LinkPrefix), nameof(LinkFinalizer));
    }

    /// <summary>EvenBetterHandbook unpatched its Harmony id: nothing is measured any more.</summary>
    public static void OnUnpatched()
    {
        harmony = null;
        logger = null;
        building = false;
        links = 0;
        linkStarted = linkEnded = linkTicks = 0;
        Owners.Clear();
        Seen.Clear();
        Timed.Clear();
        Untimed.Clear();
    }

    /// <summary>
    /// Harmony ids of other mods whose patches on items, behaviours, recipes or page codes are not measured: their time there counts for the
    /// section. As of the last <see cref="Cover"/>, sorted.
    /// </summary>
    public static IReadOnlyCollection<string> NotTimed => Untimed.Values.SelectMany(o => o).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Finds other mods' patches that are not counted yet: they may come at any time. The first time takes a moment, so it is done before the
    /// first page is opened where possible. May run while the handbook is built: it patches only what no worker runs. Main thread, never throws.
    /// </summary>
    public static void Cover()
    {
        if (harmony is null || failed)
        {
            return;
        }
        try
        {
            foreach (MethodBase method in Harmony.GetAllPatchedMethods().Where(IsAsked).ToList())
            {
                if (PagePatchInfo.Of(method) is not { } info || (Seen.TryGetValue(method, out Patches? seen) && ReferenceEquals(seen, info)))
                {
                    continue;
                }
                List<Patch> patches = info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers).Concat(info.InnerPrefixes).Concat(info.InnerPostfixes)
                    .Where(PageCodeReview.IsForeign).ToList();
                if (!IsPageOnly(method))
                {
                    Untimed[method] = patches.Select(p => p.owner ?? "?").ToArray();
                    Seen[method] = info;
                    continue;
                }
                int before = Owners.Count;
                foreach (Patch patch in patches)
                {
                    Time(patch.PatchMethod, patch.owner ?? "?");
                }
                if (Owners.Count > before)
                {
                    // The code Harmony made for the method may have short patches inlined, which are not measured then: it makes it again.
                    harmony.CreateProcessor(method).Patch();
                }
                Seen[method] = PagePatchInfo.Of(method) ?? info;
            }
        }
        catch (Exception ex)
        {
            failed = true;
            logger?.Warning("Page timings: Looking for other mods' patches on the page builder failed; their time counts for the game: {0}", ex.Message);
        }
    }

    /// <summary>How long finding the page that opens now took when a link was clicked for it, in ms.</summary>
    public static double? TakeLink()
    {
        double? link = linkEnded > 0 && links == 0 && Stopwatch.GetElapsedTime(linkEnded).TotalMilliseconds < LinkGapMs
            ? Stopwatch.GetElapsedTime(0, linkTicks).TotalMilliseconds : null;
        linkEnded = 0;
        return link;
    }

    /// <summary>A page starts to build.</summary>
    public static void Open()
    {
        building = harmony is not null;
        Sheet.Start(Begin, Stopwatch.GetTimestamp());
    }

    /// <summary>The page is built. Where the time went, in <see cref="Stopwatch"/> ticks.</summary>
    public static IReadOnlyList<PageTimeEntry> Close()
    {
        if (!building)
        {
            return [];
        }
        building = false;
        return Sheet.End(Stopwatch.GetTimestamp());
    }

    /// <summary>Whether what a page shows, or which page a stack has, may come from <paramref name="method"/>.</summary>
    private static bool IsAsked(MethodBase method)
    {
        if (method.DeclaringType is not { } type || type.Assembly == typeof(PagePartTimings).Assembly)
        {
            return false;
        }
        return PageCodeReview.Watches(method) || type == typeof(Builder) || typeof(GuiHandbookPage).IsAssignableFrom(type)
            || (typeof(RichTextComponentBase).IsAssignableFrom(type) && method.IsConstructor)
            || typeof(IRecipeIngredientBase).IsAssignableFrom(type) || typeof(IRecipeBase).IsAssignableFrom(type)
            || type == typeof(CookingRecipe) || type == typeof(CookingRecipeIngredient)
            || ((typeof(CollectibleObject).IsAssignableFrom(type) || typeof(CollectibleBehavior).IsAssignableFrom(type)) && ItemMethods.Contains(method.Name));
    }

    /// <summary>
    /// Whether only the main thread runs <paramref name="method"/>, and only to build a page: neither a build worker nor the page index asks it,
    /// so nothing that is saved comes from it.
    /// </summary>
    private static bool IsPageOnly(MethodBase method)
    {
        Type type = method.DeclaringType!;
        if (type == typeof(Builder))
        {
            // What it overrides (GetHeldItemInfo) belongs to the item's description.
            return method is MethodInfo own && own.GetBaseDefinition().DeclaringType == type && !FactMethods.Contains(method.Name);
        }
        if (typeof(GuiHandbookPage).IsAssignableFrom(type))
        {
            // GetPageText without arguments gives the search text.
            return method.Name == nameof(GuiHandbookPage.ComposePage) || (method.Name == nameof(GuiHandbookPage.GetPageText) && method.GetParameters().Length > 0)
                || (type == typeof(GuiHandbookMealRecipePage) && (PageSectionProbe.MealSectionMethods.Contains(method.Name) || MealWork.Contains(method.Name)));
        }
        return typeof(RichTextComponentBase).IsAssignableFrom(type);
    }

    private static void Time(MethodInfo? patch, string owner)
    {
        // Made at run time, or for more than one type: Harmony cannot patch it.
        if (patch?.DeclaringType is null || patch.ContainsGenericParameters || patch.IsGenericMethod || patch.DeclaringType.IsGenericType)
        {
            return;
        }
        if (Owners.TryAdd(patch, owner))
        {
            Put(patch, nameof(OwnerPrefix), nameof(OwnerPostfix));
        }
    }

    private static void Put(MethodInfo? method, string prefix, string after)
    {
        if (method is null || !Timed.Add(method))
        {
            return;
        }
        try
        {
            var last = new HarmonyMethod(typeof(PagePartTimings), after) { priority = after == nameof(LinkFinalizer) ? int.MaxValue : int.MinValue };
            bool finalizer = after == nameof(LinkFinalizer);
            harmony!.Patch(method, new HarmonyMethod(typeof(PagePartTimings), prefix) { priority = PageBuilderPatches.Outermost },
                postfix: finalizer ? null : last, finalizer: finalizer ? last : null);
        }
        catch (Exception ex)
        {
            logger?.VerboseDebug("Page timings: {0}.{1} cannot be measured; its time counts for what is around it: {2}", method.DeclaringType?.Name, method.Name, ex.Message);
        }
    }

    private static bool Counts => building && Environment.CurrentManagedThreadId == thread;

    private static void SectionPrefix(MethodBase __originalMethod, out int __state)
        => __state = Counts ? Sheet.EnterPart(PageSectionProbe.NameOf(__originalMethod), Stopwatch.GetTimestamp()) : 0;

    private static void SectionPostfix(MethodBase __originalMethod, int __state)
    {
        if (__state > 0 && Counts)
        {
            long now = Stopwatch.GetTimestamp();
            Sheet.Leave(__state, now);
            Sheet.Rest(PageSectionProbe.IsBeforeStackLoop(__originalMethod) ? PageSections.StackLoop : PageSections.Other, now);
        }
    }

    private static void OwnerPrefix(MethodBase __originalMethod, out int __state)
        => __state = Counts && Owners.TryGetValue(__originalMethod, out string? owner) ? Sheet.EnterOwner(owner, Stopwatch.GetTimestamp()) : 0;

    private static void OwnerPostfix(int __state)
    {
        if (__state > 0 && Counts)
        {
            Sheet.Leave(__state, Stopwatch.GetTimestamp());
        }
    }

    // Which page a clicked stack has is asked right before that page opens, and another mod looks through every stack there (OverhaulLib). The
    // answer may ask the same for other stacks.
    private static void LinkPrefix(out bool __state)
    {
        __state = !building && Environment.CurrentManagedThreadId == thread;
        if (__state && links++ == 0)
        {
            linkStarted = Stopwatch.GetTimestamp();
            if (linkEnded == 0 || Stopwatch.GetElapsedTime(linkEnded, linkStarted).TotalMilliseconds >= LinkGapMs)
            {
                linkTicks = 0;
            }
        }
    }

    /// <summary>Also after an exception, which goes on unchanged.</summary>
    private static void LinkFinalizer(bool __state)
    {
        if (__state && --links == 0)
        {
            linkEnded = Stopwatch.GetTimestamp();
            linkTicks += linkEnded - linkStarted;
        }
    }
}
