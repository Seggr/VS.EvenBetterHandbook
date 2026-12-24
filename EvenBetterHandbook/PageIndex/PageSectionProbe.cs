using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// Tells which section method of vanilla's item page builder (<c>CollectibleBehaviorHandbookTextAndExtraInfo</c>) or meal page
/// (<c>GuiHandbookMealRecipePage</c>) added a component, and how long each section took, whatever the language. Non-replacing Harmony patches (<see cref="EvenBetterHandbookModSystem.HarmonyId"/>)
/// around every section method, outermost, so what other mods' patches add counts to the section they patched. Only there while a page
/// comparison runs: <see cref="Install"/> and <see cref="Dispose"/> put them on and take exactly them off again. Main thread.
/// </summary>
internal sealed class PageSectionProbe : IDisposable
{
    /// <summary>The section methods in the order <c>GetHandbookInfo</c> calls them (VS 1.22.7).</summary>
    public static readonly string[] SectionMethods =
    [
        FirstSection, SecondSection, "addObtainedThroughInfo", "addFoundInInfo", "addAlloyForInfo", "addAlloyedFromInfo", "addProcessesIntoInfo",
        "addProcessorForInfo", "addIngredientForInfo", "addCreatedByInfo", "addExtraSections", "addEatenByInfo", "addStorableInfo", "addStoredInInfo",
    ];

    /// <summary>The section methods of meal and pie pages (VS 1.22.7).</summary>
    public static readonly string[] MealSectionMethods = [FirstSection, "addIngredientLists", "addCookingDirections", "addRecipeNotes"];

    // Between these two the builder itself walks every stack (fuels, molds, what drops from blocks).
    private const string FirstSection = "addGeneralInfo";
    private const string SecondSection = "addDropsInfo";

    private static readonly MethodInfo Prefix = AccessTools.Method(typeof(PageSectionProbe), nameof(EnterPrefix));
    private static readonly MethodInfo Postfix = AccessTools.Method(typeof(PageSectionProbe), nameof(LeavePostfix));

    /// <summary>The probe of the page being composed; null (nearly always): the patches do nothing.</summary>
    private static PageSectionProbe? active;

    private readonly Harmony harmony;
    private readonly List<MethodInfo> patched = new();
    private readonly Dictionary<RichTextComponentBase, string> sections = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, double> times = new(StringComparer.Ordinal);
    private string? previous;
    private long mark;

    private PageSectionProbe(Harmony harmony)
    {
        this.harmony = harmony;
    }

    /// <summary>Section methods that were not found or could not be patched: what they add counts as <see cref="PageSections.Other"/>.</summary>
    public List<string> Missing { get; } = new();

    /// <summary>The patches of EvenBetterHandbook's Harmony id; the caller disposes the probe. Contains patch failures (<see cref="Missing"/>).</summary>
    public static PageSectionProbe Install(ILogger logger)
    {
        var probe = new PageSectionProbe(new Harmony(EvenBetterHandbookModSystem.HarmonyId));
        foreach ((Type builder, string name) in SectionMethods.Select(m => (typeof(CollectibleBehaviorHandbookTextAndExtraInfo), m))
                     .Concat(MealSectionMethods.Select(m => (typeof(GuiHandbookMealRecipePage), m))))
        {
            string told = NameOf(builder, name);
            try
            {
                if (AccessTools.DeclaredMethod(builder, name) is not { } method)
                {
                    probe.Missing.Add(told);
                    continue;
                }
                probe.harmony.Patch(method, new HarmonyMethod(Prefix) { priority = Priority.First }, new HarmonyMethod(Postfix) { priority = Priority.Last });
                probe.patched.Add(method);
            }
            catch (Exception ex)
            {
                probe.Missing.Add(told);
                logger.Debug("Page comparison: Watching {0} failed; what it adds is not told apart: {1}", told, ex.Message);
            }
        }
        return probe;
    }

    /// <summary>What a builder's method is called in the report: both builders have an <c>addGeneralInfo</c>.</summary>
    public static string NameOf(MethodBase method) => NameOf(method.DeclaringType, method.Name);

    private static string NameOf(Type? builder, string name) => builder == typeof(GuiHandbookMealRecipePage) ? "meal." + name : name;

    /// <summary>Whether the item page builder walks every stack itself right after <paramref name="section"/>.</summary>
    public static bool IsBeforeStackLoop(MethodBase section) => NameOf(section) == FirstSection;

    /// <summary>Starts watching one page.</summary>
    public void Begin()
    {
        sections.Clear();
        times.Clear();
        previous = null;
        active = this;
        mark = Stopwatch.GetTimestamp();
    }

    /// <summary>Stops watching; the time since the last section counts as <see cref="PageSections.Other"/>. Returns the time per section (ms).</summary>
    public IReadOnlyDictionary<string, double> End()
    {
        if (ReferenceEquals(active, this))
        {
            active = null;
            Spend(PageSections.Other);
        }
        return new Dictionary<string, double>(times, StringComparer.Ordinal);
    }

    /// <summary>The section that added <paramref name="component"/> to the page watched last.</summary>
    public string SectionOf(RichTextComponentBase component) => sections.GetValueOrDefault(component, PageSections.Other);

    public void Dispose()
    {
        if (ReferenceEquals(active, this))
        {
            active = null;
        }
        foreach (MethodInfo method in patched)
        {
            harmony.Unpatch(method, Prefix);
            harmony.Unpatch(method, Postfix);
        }
        patched.Clear();
        sections.Clear();
    }

    private void Spend(string section)
    {
        long now = Stopwatch.GetTimestamp();
        times[section] = times.GetValueOrDefault(section) + Stopwatch.GetElapsedTime(mark, now).TotalMilliseconds;
        mark = now;
    }

    private void Claim(string section, List<RichTextComponentBase>? components)
    {
        foreach (RichTextComponentBase component in components ?? [])
        {
            if (component is not null)
            {
                sections.TryAdd(component, section);
            }
        }
    }

    // Harmony fills "components" by the name all section methods give it.
    private static void EnterPrefix(MethodBase __originalMethod, List<RichTextComponentBase> components)
    {
        if (active is not { } probe)
        {
            return;
        }
        probe.Claim(PageSections.Other, components);
        string name = NameOf(__originalMethod);
        probe.Spend(probe.previous == FirstSection && name == SecondSection ? PageSections.StackLoop : PageSections.Other);
        probe.previous = name;
    }

    private static void LeavePostfix(MethodBase __originalMethod, List<RichTextComponentBase> components)
    {
        if (active is { } probe)
        {
            string name = NameOf(__originalMethod);
            probe.Claim(name, components);
            probe.Spend(name);
        }
    }
}
