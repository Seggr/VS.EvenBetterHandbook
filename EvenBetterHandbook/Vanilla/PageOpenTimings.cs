using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.PageIndex;
using EvenBetterHandbook.Runtime;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Measures what opening a handbook page takes (config <c>LogPageTimings</c>, off by default: nothing is patched then) and logs one
/// <c>[EBH-Page]</c> line per opened page (<see cref="HandbookTimingFormat.PageOpen"/>). Non-replacing Harmony patches
/// (<see cref="EvenBetterHandbookModSystem.HarmonyId"/>):
/// <list type="bullet">
/// <item><c>ComposePage</c> of the page classes: the page building its content. Vanilla's classes from the start, other mods' (e.g. grouped
/// weapon pages) once the page list is there (<see cref="Cover"/>).</item>
/// <item><c>GuiComposer.Compose</c> of the composer that page went into: the window's whole compose.</item>
/// <item><c>GuiElementRichtext.CalcHeightAndPositions</c> / <c>Compose</c> of that page's rich text element within it: layout and
/// drawing.</item>
/// </list>
/// A second line (<see cref="HandbookPagePartsLine"/>) tells which sections and whose code the build time went to, and why a page was built
/// from full lists (<see cref="PagePartTimings"/>).
/// Every window shows a page this way (EvenBetterHandbook's plain window, BetterUIX, vanilla's), so all of them are measured without a call
/// from their code. Main thread, like all GUI code. A patch never throws into the game.
/// </summary>
internal static class PageOpenTimings
{
    /// <summary>The page being opened.</summary>
    private sealed class Opening(GuiComposer composer, GuiHandbookPage page, int? stacks)
    {
        public readonly GuiComposer Composer = composer;
        public readonly GuiHandbookPage Page = page;

        /// <summary>The length of the stack list the page was built from: the one the page index chose, else the one it was given.</summary>
        public int? Stacks = stacks;
        public readonly long Started = Stopwatch.GetTimestamp();
        public bool Built;
        public double BuildMs, LayoutMs, DrawMs;
        public GuiElementRichtext? Element;

        /// <summary>The handbook's stacks, as the page got them.</summary>
        public readonly int? AllStacks = stacks;
        public double? LinkMs;
        public PageBuildUse? Use;
        public IReadOnlyList<PageTimeEntry> Parts = [];
    }

    private static readonly HashSet<MethodBase> Covered = new();
    private static Harmony? harmony;
    private static ILogger? logger;
    private static string mode = HandbookLoadTimings.ModeEbh;
    private static string version = "?";
    private static Opening? open;

    /// <summary>
    /// The name of a composer whose pages are not opened for the player: the page comparison's. Their pages are not logged.
    /// </summary>
    public const string IgnoredComposer = "evenbetterhandbook-pagecompare";

    /// <summary>
    /// Starts measuring (main thread). <paramref name="timingMode"/>: whose handbook runs (<see cref="HandbookLoadTimings.ModeEbh"/> or
    /// <see cref="HandbookLoadTimings.ModeVanilla"/>). Never throws; a failure is logged and leaves the timings off.
    /// </summary>
    public static void Start(Harmony patches, ILogger log, string timingMode, string ebhVersion)
    {
        harmony = patches;
        logger = log;
        mode = timingMode;
        version = ebhVersion;
        open = null;
        try
        {
            MethodInfo? compose = AccessTools.DeclaredMethod(typeof(GuiComposer), nameof(GuiComposer.Compose), [typeof(bool)]);
            MethodInfo? layout = AccessTools.DeclaredMethod(typeof(GuiElementRichtext), nameof(GuiElementRichtext.CalcHeightAndPositions), Type.EmptyTypes);
            MethodInfo? draw = AccessTools.DeclaredMethod(typeof(GuiElementRichtext), nameof(GuiElementRichtext.Compose), [typeof(bool)]);
            if (compose is null || layout is null || draw is null)
            {
                logger.Warning("Page timings: {0} was not found (game version?); page timings stay off.",
                    compose is null ? "GuiComposer.Compose" : layout is null ? "GuiElementRichtext.CalcHeightAndPositions" : "GuiElementRichtext.Compose");
                harmony = null;
                return;
            }
            foreach (Type type in new[]
                     {
                         typeof(GuiHandbookItemStackPage), typeof(GuiHandbookGroupedItemstackPage), typeof(GuiHandbookMealRecipePage),
                         typeof(GuiHandbookTextPage), typeof(GuiHandbookCommandPage), typeof(GuiHandbookTutorialPage),
                     })
            {
                CoverClass(type);
            }
            harmony.Patch(compose, First(nameof(ComposePrefix)), Last(nameof(ComposePostfix)));
            harmony.Patch(layout, First(nameof(ElementPrefix)), Last(nameof(LayoutPostfix)));
            harmony.Patch(draw, First(nameof(ElementPrefix)), Last(nameof(DrawPostfix)));
            PagePartTimings.Start(harmony, logger);
            logger.Notification("Page timings: On (mode {0}); one {1} and one {2} line follow per opened handbook page.", mode, HandbookTimingFormat.PageTag,
                HandbookPagePartsLine.Tag);
        }
        catch (Exception ex)
        {
            logger.Warning("Page timings: Starting failed; some or all page opens are not measured: {0}", ex.Message);
        }
    }

    /// <summary>Whether page opens are measured.</summary>
    public static bool Active => harmony is not null;

    /// <summary>
    /// Also measures the classes of <paramref name="pages"/> not covered yet (other mods' page classes), when the timings are on. Main
    /// thread, never throws.
    /// </summary>
    public static void Cover(IEnumerable<GuiHandbookPage> pages)
    {
        if (!Active)
        {
            return;
        }
        try
        {
            var types = new HashSet<Type>();
            foreach (GuiHandbookPage page in pages)
            {
                if (page is not null and not StackStubPage && types.Add(page.GetType()))
                {
                    CoverClass(page.GetType());
                }
            }
        }
        catch (Exception ex)
        {
            logger?.Warning("Page timings: Covering other mods' page classes failed; their pages are not measured: {0}", ex.Message);
        }
        PagePartTimings.Cover();
    }

    /// <summary>EvenBetterHandbook unpatched its Harmony id: nothing is measured any more.</summary>
    public static void OnUnpatched()
    {
        harmony = null;
        logger = null;
        open = null;
        Covered.Clear();
        PagePartTimings.OnUnpatched();
    }

    /// <summary>Patches the <c>ComposePage</c> that pages of <paramref name="type"/> run, unless it is patched already.</summary>
    private static void CoverClass(Type type)
    {
        MethodInfo? method = AccessTools.Method(type, nameof(GuiHandbookPage.ComposePage));
        if (method?.DeclaringType is null || method.IsAbstract)
        {
            return;
        }
        // The declaring class's own MethodInfo: an inherited one reflects another type.
        method = AccessTools.DeclaredMethod(method.DeclaringType, method.Name) ?? method;
        if (Covered.Add(method))
        {
            harmony!.Patch(method, First(nameof(PagePrefix)), Last(nameof(PagePostfix)), finalizer: Last(nameof(PageFinalizer)));
        }
    }

    // Outermost, so other mods' patches on these methods count into the times.
    private static HarmonyMethod First(string name) => new(typeof(PageOpenTimings), name) { priority = Priority.First };

    private static HarmonyMethod Last(string name) => new(typeof(PageOpenTimings), name) { priority = Priority.Last };

    // Positional arguments: other mods' overrides name their parameters differently.
    private static void PagePrefix(GuiHandbookPage __instance, GuiComposer __0, ItemStack[] __2, out bool __state)
    {
        // A page that lets another page compose itself (into the same composer) is one page.
        __state = __0 is not null && __0.DialogName != IgnoredComposer && !(open is { Built: false } running && ReferenceEquals(running.Composer, __0));
        if (__state)
        {
            PageBuilderPatches.Forget();
            double? link = PagePartTimings.TakeLink();
            PagePartTimings.Cover();
            open = new Opening(__0!, __instance, __2?.Length) { LinkMs = link };
            PagePartTimings.Open();
        }
    }

    private static void PagePostfix(bool __state)
    {
        if (__state && open is { } opening)
        {
            opening.BuildMs = Stopwatch.GetElapsedTime(opening.Started).TotalMilliseconds;
            opening.Parts = PagePartTimings.Close();
            opening.Element = opening.Composer.LastAddedElement as GuiElementRichtext;
            opening.Built = true;
            opening.Use = PageBuilderPatches.Last;
            opening.Stacks = opening.Use?.Stacks ?? opening.Stacks;
        }
    }

    /// <summary>The page threw (the exception goes on unchanged): it has no line, and the next page starts anew.</summary>
    private static void PageFinalizer(bool __state)
    {
        if (__state && open is { Built: false })
        {
            open = null;
            PagePartTimings.Close();
        }
    }

    private static void ComposePrefix(GuiComposer __instance, out long __state)
        => __state = open is { Built: true } opening && ReferenceEquals(opening.Composer, __instance) ? Stopwatch.GetTimestamp() : 0;

    private static void ComposePostfix(long __state)
    {
        if (__state == 0 || open is not { } opening)
        {
            return;
        }
        open = null;
        try
        {
            double composeMs = Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
            logger?.Notification("{0}", HandbookTimingFormat.PageOpen(mode, version, opening.Page.PageCode, opening.Page.GetType().Name, opening.BuildMs,
                composeMs, opening.LayoutMs, opening.DrawMs, opening.Element?.Components?.Length, opening.Stacks));
            PageBuildUse? use = opening.Use;
            logger?.Notification("{0}", HandbookPagePartsLine.Format(opening.Page.PageCode, opening.BuildMs, opening.LinkMs,
                new HandbookPageSources(opening.Stacks, opening.AllStacks, use?.StackReason.ToString(), use?.FullSectionMethods.Select(PageSectionProbe.NameOf).ToList(),
                    use?.Recipes, use?.Recipes is null ? null : use.RecipeReason.ToString(), use?.Outputs, use?.Pies),
                opening.Parts, Stopwatch.Frequency / 1000.0, PagePartTimings.NotTimed));
        }
        catch (Exception)
        {
            // Another mod's page code getter failed: this page has no line.
        }
    }

    private static void ElementPrefix(GuiElementRichtext __instance, out long __state)
        => __state = open is { Built: true } opening && ReferenceEquals(opening.Element, __instance) ? Stopwatch.GetTimestamp() : 0;

    private static void LayoutPostfix(long __state)
    {
        if (__state != 0 && open is { } opening)
        {
            opening.LayoutMs += Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
        }
    }

    private static void DrawPostfix(long __state)
    {
        if (__state != 0 && open is { } opening)
        {
            opening.DrawMs += Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
        }
    }
}
