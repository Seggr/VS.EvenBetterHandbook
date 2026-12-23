using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.PageIndex;

/// <summary>Which pages a comparison takes.</summary>
/// <param name="Spread">How many pages of the mixed part.</param>
/// <param name="WithAlways">Whether every tool, mold, container and grouped weapon comes on top.</param>
/// <param name="Code">Only this page (a page code), or null.</param>
internal sealed record PageCompareRequest(int Spread, bool WithAlways, string? Code);

/// <summary>
/// One page comparison (<c>.ebh debug comparepages</c>): builds item, meal and pie pages with <see cref="FullListPageBuild"/> and with the build under
/// test, compares what they show and writes a report file. Changes nothing in the handbook session: every page is a copy (of
/// a cloned stack, or of the recipe), never shown and disposed at once; the Harmony patches it needs are gone when it ends. At most one page build per frame,
/// with a rest as long as the build before the next one; it waits while a handbook is open. Main thread.
/// </summary>
internal sealed class PageCompareRun
{
    /// <summary>How often a differing page is built again with the full list to find out whether it is random.</summary>
    private const int Rereads = 3;

    /// <summary>Pages looked at per step while listing.</summary>
    private const int PagesPerStep = 500;

    private const double MaxRestMs = 250;
    private const long ProgressIntervalMs = 15000;

    // Private in 1.22.7. Null when a game update renamed them: meal pages are then left out.
    private static readonly FieldInfo? MealSlots = AccessTools.Field(typeof(GuiHandbookMealRecipePage), "slots");
    private static readonly FieldInfo? MealIsPie = AccessTools.Field(typeof(GuiHandbookMealRecipePage), "isPie");

    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly HandbookRuntime runtime;
    private readonly HandbookSession session;
    private readonly PageCompareRequest request;
    private readonly IHandbookPageBuild full = new FullListPageBuild();
    private readonly IHandbookPageBuild candidate;
    private readonly long buildId;
    private readonly ItemStack[] stacks;
    private readonly PageSectionProbe probe;
    private readonly PageContentReader reader;
    private readonly PageCompareReport report = new();
    private readonly DateTime startedUtc = DateTime.UtcNow;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly IEnumerator steps;
    private readonly long listener;
    private int sampled;
    private double restUntilMs;
    private long lastProgressMs;

    /// <summary>A page that can be compared.</summary>
    /// <param name="Copy">Makes a copy nobody shows.</param>
    /// <param name="CopyPerRead">The page keeps what it found the first time: every build needs a copy of its own. Otherwise both sides
    /// get the same copy, so that what a page's own stack gets at random is the same.</param>
    /// <param name="Item">What the sampler has to know.</param>
    /// <param name="Groups">Why it is in the report's groups.</param>
    private sealed record Source(System.Func<GuiHandbookPage> Copy, bool CopyPerRead, PageSampleItem Item, List<string> Groups);

    /// <summary>Starts comparing <paramref name="candidate"/> with the full list; the caller stops it when the world is left.</summary>
    public PageCompareRun(HandbookRuntime runtime, HandbookSession session, PageCompareRequest request, IHandbookPageBuild candidate)
    {
        this.runtime = runtime;
        this.session = session;
        this.request = request;
        this.candidate = candidate;
        capi = runtime.Api;
        logger = runtime.Logger;
        buildId = session.Builder.Plan.BuildId;
        stacks = session.AllStacks;
        probe = PageSectionProbe.Install(logger);
        reader = new PageContentReader(capi, probe);
        steps = Steps();
        try
        {
            listener = capi.Event.RegisterGameTickListener(OnTick, 1);
        }
        catch (Exception)
        {
            probe.Dispose();
            throw;
        }
    }

    /// <summary>Whether the run ended (done, cancelled or failed).</summary>
    public bool Finished { get; private set; }

    /// <summary>Ends the run early; the pages compared so far are reported. <paramref name="tell"/>: whether the player gets a message.</summary>
    public void Stop(string status, bool tell)
    {
        if (!Finished)
        {
            End(status, tell);
        }
    }

    private void OnTick(float _)
    {
        if (Finished)
        {
            return;
        }
        try
        {
            if (!ReferenceEquals(runtime.Session, session) || session.Builder.Plan.BuildId != buildId || !ReferenceEquals(session.AllStacks, stacks))
            {
                End("rebuilt", true);
                return;
            }
            double now = clock.Elapsed.TotalMilliseconds;
            if (now < restUntilMs || HandbookIsOpen())
            {
                return;
            }
            bool more = steps.MoveNext();
            double after = clock.Elapsed.TotalMilliseconds;
            restUntilMs = after + Math.Min(MaxRestMs, after - now);
            if (!more)
            {
                End("done", true);
            }
            else if (sampled > 0 && clock.ElapsedMilliseconds - lastProgressMs >= ProgressIntervalMs)
            {
                lastProgressMs = clock.ElapsedMilliseconds;
                capi.ShowChatMessage(HandbookText.L("command-ebh-comparepages-progress", report.Results.Count, sampled));
            }
        }
        catch (Exception ex)
        {
            logger.Error("Page comparison: It failed and was stopped; the pages compared so far are reported: {0}", ex);
            End("failed", true);
        }
    }

    /// <summary>Whether a window that shows handbook pages is open: its drawing would count into the times.</summary>
    private bool HandbookIsOpen()
        => runtime.IsOpened() || session.Dialog?.IsOpened() == true || capi.Gui.OpenedGuis.Exists(d => d is GuiDialogHandbook);

    private IEnumerator Steps()
    {
        List<GuiHandbookPage> pages = session.Pages.AllPages();
        var found = new List<Source>();
        var meals = new List<Source>();
        for (int i = 0; i < pages.Count; i++)
        {
            GuiHandbookPage page = pages[i];
            if (PageStack(page) is { Collectible: not null } stack)
            {
                List<string> groups = Groups(page, stack);
                var facets = new List<string>(groups)
                {
                    "class " + stack.Collectible.GetType().Name, "mod " + stack.Collectible.Code?.Domain,
                };
                found.Add(new Source(() => new GuiHandbookItemStackPage(capi, stack.Clone()), false,
                    new PageSampleItem(found.Count, page.PageCode, facets, groups.Count > 0), groups));
            }
            else if (MealCopy(capi, page) is { } copy)
            {
                string kind = page.PageCode.EndsWith("-pie", StringComparison.Ordinal) ? "pie" : "meal";
                meals.Add(new Source(copy, true, new PageSampleItem(meals.Count, page.PageCode, [kind], false), [kind]));
            }
            else if (IsForeign(page.GetType()))
            {
                report.Skipped.Add((page.PageCode, "The page class " + page.GetType().FullName + " has no stacks to copy."));
            }
            if (i % PagesPerStep == PagesPerStep - 1)
            {
                yield return null;
            }
        }
        List<Source> sample = request.Code is { } code
            ? found.Concat(meals).Where(f => f.Item.Code == code).Take(1).ToList()
            : PageSampler.Select(found.Select(f => f.Item), request.Spread, request.WithAlways).Select(i => found[i.Index])
                .Concat(PageSampler.Select(meals.Select(f => f.Item), MealSpread(request.Spread), false).Select(i => meals[i.Index])).ToList();
        sampled = sample.Count;
        report.Header.Add(("itemPages", Number(found.Count)));
        report.Header.Add(("mealPages", Number(meals.Count)));
        report.Header.Add(("sampled", Number(sampled)));
        foreach (IGrouping<string, string> group in found.Concat(meals).SelectMany(f => f.Groups).GroupBy(g => g, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            report.Header.Add(("pages." + group.Key, Number(group.Count())));
        }
        yield return null;

        bool candidateFirst = false;
        foreach (Source source in sample)
        {
            GuiHandbookPage? copy = null;
            PageSampleItem item = source.Item;
            try
            {
                string? failure = null;
                try
                {
                    copy = source.Copy();
                }
                catch (Exception ex)
                {
                    failure = ex.GetType().Name + ": " + ex.Message;
                }
                if (copy is null)
                {
                    report.Skipped.Add((item.Code, "The page could not be copied: " + failure));
                    continue;
                }
                bool used = false;
                (PageContent Content, PageSideCost Cost) Read(IHandbookPageBuild build)
                {
                    if (used && source.CopyPerRead)
                    {
                        copy.Dispose();
                        copy = source.Copy();
                    }
                    used = true;
                    return reader.Read(build, copy, stacks);
                }
                // Who goes first alternates: the second build finds the game's own caches filled.
                (PageContent Content, PageSideCost Cost) first = Read(candidateFirst ? candidate : full);
                yield return null;
                (PageContent Content, PageSideCost Cost) second = Read(candidateFirst ? full : candidate);
                yield return null;
                var (a, b) = candidateFirst ? (second, first) : (first, second);
                candidateFirst = !candidateFirst;
                var rereads = new List<PageContent>();
                PageComparison comparison = PageComparer.Classify(a.Content, b.Content, rereads);
                while (comparison.Different.Count > 0 && rereads.Count < Rereads)
                {
                    rereads.Add(Read(full).Content);
                    yield return null;
                    comparison = PageComparer.Classify(a.Content, b.Content, rereads);
                }
                report.Add(new PageCompareResult(item.Code, request.Code is null ? source.Groups : ["named"], a.Cost, b.Cost,
                    a.Content.Components.Count, comparison, a.Content.Error));
            }
            finally
            {
                copy?.Dispose();
            }
        }
    }

    // ---------- pages ----------

    /// <summary>
    /// The stack whose item page <paramref name="page"/> shows, or null when it is not an item page. Grouped pages (vanilla's, and other
    /// mods' with a list of stacks named <c>Stacks</c>, e.g. grouped weapons) show the page of their first stack.
    /// </summary>
    internal static ItemStack? PageStack(GuiHandbookPage page) => page switch
    {
        StackStubPage stub => stub.Stack,
        GuiHandbookGroupedItemstackPage grouped => grouped.Stacks?.FirstOrDefault(),
        GuiHandbookItemStackPage item => item.Stack,
        _ => IsForeign(page.GetType()) ? ForeignStacks(page)?.FirstOrDefault() : null,
    };

    /// <summary>Makes copies of a meal or pie page of the game's own class; null for any other page. Another mod's class derived from it may
    /// need more than the recipe.</summary>
    internal static System.Func<GuiHandbookPage>? MealCopy(ICoreClientAPI capi, GuiHandbookPage page)
    {
        if (page.GetType() != typeof(GuiHandbookMealRecipePage) || MealSlots?.GetValue(page) is not int slots || MealIsPie?.GetValue(page) is not bool isPie)
        {
            return null;
        }
        CookingRecipe recipe = ((GuiHandbookMealRecipePage)page).Recipe;
        return () => new GuiHandbookMealRecipePage(capi, recipe, slots, isPie);
    }

    /// <summary>How many meal and pie pages come on top of <paramref name="spread"/> item pages: each takes longer.</summary>
    private static int MealSpread(int spread) => (spread + 3) / 4;

    private static IEnumerable<ItemStack>? ForeignStacks(GuiHandbookPage page)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try
        {
            return (page.GetType().GetProperty("Stacks", flags)?.GetValue(page) ?? page.GetType().GetField("Stacks", flags)?.GetValue(page))
                as IEnumerable<ItemStack>;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Whether a page class is another mod's.</summary>
    private static bool IsForeign(Type type)
        => type.Assembly != typeof(GuiHandbookItemStackPage).Assembly && type.Assembly != typeof(PageCompareRun).Assembly;

    /// <summary>Why the page is always compared: the kinds of page whose content depends on the most other stacks and recipes.</summary>
    private static List<string> Groups(GuiHandbookPage page, ItemStack stack)
    {
        var groups = new List<string>();
        CollectibleObject collectible = stack.Collectible;
        Block? block = stack.Block;
        if (page is GuiHandbookGroupedItemstackPage || IsForeign(page.GetType()))
        {
            groups.Add("grouped");
        }
        if (collectible.Tool is not null)
        {
            groups.Add("tool");
        }
        if (block is BlockToolMold or BlockIngotMold)
        {
            groups.Add("mold");
        }
        if (block is BlockContainer or BlockGenericTypedContainer or BlockCookingContainer or BlockSmeltingContainer
            || block?.GetBehavior<BlockBehaviorContainer>() is not null || collectible.GetCollectibleInterface<ILiquidInterface>() is not null
            || collectible.GetCollectibleInterface<IBlockMealContainer>() is not null || IsDisplay(block, collectible))
        {
            groups.Add("container");
        }
        return groups;
    }

    /// <summary>What vanilla's "stored in" section lists contents for, besides vessels.</summary>
    private static bool IsDisplay(Block? block, CollectibleObject collectible)
        => block is BlockShelf or BlockToolRack or BlockPlantContainer or BlockTroughBase or BlockAnimalTrap or BlockMoldRack or BlockBookshelf
                or BlockScrollRack or BlockDisplayCase or BlockAntlerMount or BlockOmokTable
            || block?.GetBehavior<BlockBehaviorDisplay>() is { PlacementSurfaces.Length: > 0 }
            || collectible.Attributes?["allowedDresstypes"].Exists == true;

    // ---------- the end ----------

    private void End(string status, bool tell)
    {
        Finished = true;
        try
        {
            // Runs the finally blocks of a page that is half compared.
            (steps as IDisposable)?.Dispose();
        }
        catch (Exception ex)
        {
            logger.Warning("Page comparison: Disposing the last page failed: {0}", ex.Message);
        }
        List<string> missing = probe.Missing;
        probe.Dispose();
        capi.Event.UnregisterGameTickListener(listener);
        string? file = null;
        try
        {
            file = Save(status, missing);
        }
        catch (Exception ex)
        {
            logger.Error("Page comparison: Writing the report failed: {0}", ex);
        }
        (double fullMs, double candidateMs) = report.MedianMs;
        logger.Notification("Page comparison: {0}; {1} of {2} pages compared, {3} different, {4} random, {5} not buildable; median {6} ms with the {7}, {8} ms with the {9}; report {10}.",
            status, report.Results.Count, sampled, report.Different, report.Random, report.Failed, HandbookTimingFormat.Ms(fullMs), full.Name,
            HandbookTimingFormat.Ms(candidateMs), candidate.Name, file ?? "not written");
        if (tell)
        {
            capi.ShowChatMessage(HandbookText.L(status switch
            {
                "done" => "command-ebh-comparepages-done",
                "cancelled" => "command-ebh-comparepages-cancelled",
                "rebuilt" => "command-ebh-comparepages-rebuilt",
                _ => "command-ebh-comparepages-failed",
            }, report.Results.Count, report.Different, file ?? "-"));
        }
    }

    /// <summary>Writes the report file; returns its path below the game's data folder (safe to show and log).</summary>
    private string Save(string status, List<string> missing)
    {
        report.Header.InsertRange(0,
        [
            ("status", status),
            ("started", startedUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC"),
            ("seconds", Number((int)clock.Elapsed.TotalSeconds)),
            ("game", GameVersion.LongGameVersion),
            ("build", typeof(PageCompareRun).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "EvenBetterHandbook.BuildStamp")?.Value ?? "?"),
            ("language", Lang.CurrentLocale ?? "?"),
            ("full", full.Name),
            ("candidate", candidate.Name),
            ("stacks", Number(stacks.Length)),
            ("gridRecipes", Number(capi.World?.GridRecipes?.Count ?? 0)),
            ("pageIndex", session.PageIndex is null ? "off" : session.PageIndex.IsReady ? "ready" : "not ready"),
            ("recipesFed", PageBuilderPatches.RecipesFed ? "true" : "false"),
            ("sectionsNotTold", missing.Count == 0 ? "-" : string.Join(",", missing)),
            .. ForeignPatches(),
        ]);
        string folder = Path.Combine(GamePaths.DataPath, "EvenBetterHandbook", "page-compare");
        Directory.CreateDirectory(folder);
        string stamp = startedUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string name = stamp + ".txt";
        for (int i = 2; File.Exists(Path.Combine(folder, name)); i++)
        {
            name = stamp + "-" + Number(i) + ".txt";
        }
        File.WriteAllText(Path.Combine(folder, name), report.Format());
        return "EvenBetterHandbook/page-compare/" + name;
    }

    /// <summary>Other mods' patches on the page builder, which decide what a candidate list may leave out.</summary>
    private static IEnumerable<(string Name, string Value)> ForeignPatches()
    {
        foreach (MethodInfo method in AccessTools.GetDeclaredMethods(typeof(CollectibleBehaviorHandbookTextAndExtraInfo))
                     .Concat(AccessTools.GetDeclaredMethods(typeof(GuiHandbookMealRecipePage))))
        {
            if (Harmony.GetPatchInfo(method) is not { } info)
            {
                continue;
            }
            List<string> owners = new[]
                {
                    ("prefix", info.Prefixes), ("postfix", info.Postfixes), ("transpiler", info.Transpilers), ("finalizer", info.Finalizers),
                }
                .SelectMany(k => k.Item2.Where(p => p.owner != EvenBetterHandbookModSystem.HarmonyId)
                    .Select(p => k.Item1 + " " + p.PatchMethod?.DeclaringType?.FullName + "." + p.PatchMethod?.Name)).ToList();
            if (owners.Count > 0)
            {
                yield return ("patches." + PageSectionProbe.NameOf(method), string.Join(", ", owners));
            }
        }
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
