using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;
using Builder = Vintagestory.GameContent.CollectibleBehaviorHandbookTextAndExtraInfo;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What a page needs of the handbook's stacks and the game's grid recipes: null and a reason means all of them.</summary>
internal sealed record PageFeed(
    System.Func<ItemStack[]?, ItemStack?, (ItemStack[]? Stacks, PageFullListReason Reason)> Stacks,
    System.Func<List<GridRecipe>?, ItemStack?, (List<GridRecipe>? Recipes, PageFullListReason Reason)> Recipes)
{
    /// <summary>What the page of a meal or pie recipe needs of the handbook's stacks.</summary>
    public System.Func<ItemStack[]?, CookingRecipe?, (ItemStack[]? Stacks, PageFullListReason Reason)>? MealStacks { get; init; }

    /// <summary>What "Ingredient for" and "Stored in" use besides the lists; gives null while the index cannot answer.</summary>
    public System.Func<PageUsesFeed?>? Uses { get; init; }
}

/// <summary>The vanilla methods <see cref="PageBuilderPatches"/> acts on.</summary>
/// <param name="Page">Makes the whole page (<c>GetHandbookInfo</c>).</param>
/// <param name="CreatedBy">Its section that reads the grid recipes (<c>addCreatedByInfo</c>).</param>
/// <param name="Sections">Everything it calls that gets the stack list or the fuels.</param>
/// <param name="Slideshow">What the recipe slideshow does with the stack list while it is made.</param>
internal sealed record PageBuilderMethods(MethodBase Page, MethodBase CreatedBy, IReadOnlyList<MethodBase> Sections, IReadOnlyList<MethodBase> Slideshow)
{
    /// <summary>The builder of the game. Throws when it is not the known one.</summary>
    public static PageBuilderMethods OfGame()
    {
        List<MethodBase> slideshow = AccessTools.GetDeclaredConstructors(typeof(SlideshowGridRecipeTextComponent), searchForStatic: false).Cast<MethodBase>()
            .Concat(AccessTools.GetDeclaredMethods(typeof(SlideshowGridRecipeTextComponent))
                .Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(ItemStack[])))).ToList();
        PageBuilderMethods methods = Of(typeof(Builder), slideshow);
        return AccessTools.DeclaredMethod(typeof(BlockFruitTreeBranch), nameof(BlockFruitTreeBranch.OnHandbookPageComposed)) is { } branch
            ? methods with { Sections = methods.Sections.Append(branch).ToList() }
            : methods;
    }

    /// <summary>The methods of <paramref name="builder"/>, a class with the shape of the game's.</summary>
    public static PageBuilderMethods Of(Type builder, IReadOnlyList<MethodBase> slideshow)
    {
        MethodBase Get(string name) => AccessTools.DeclaredMethod(builder, name)
            ?? throw new InvalidOperationException(builder.Name + "." + name + " was not found");
        MethodBase page = Get("GetHandbookInfo");
        MethodBase createdBy = Get("addCreatedByInfo");
        List<MethodBase> sections = AccessTools.GetDeclaredMethods(builder).Where(m => m != page && !m.IsAbstract && PagePatchReview.Uses(m)).ToList<MethodBase>();
        foreach (MethodBase method in new[] { page, createdBy })
        {
            if (PagePatchReview.IndexOf(method, PagePatchReview.StacksParameter, typeof(ItemStack[])) < 0)
            {
                throw new InvalidOperationException(builder.Name + "." + method.Name + " does not take the handbook's stacks");
            }
        }
        return new PageBuilderMethods(page, createdBy, sections, slideshow);
    }
}

/// <summary>The methods of the game's meal and pie page <see cref="PageBuilderPatches"/> acts on.</summary>
/// <param name="Page">Makes the whole page (<c>GetPageText</c>).</param>
/// <param name="Sections">Everything it calls that gets the stack list.</param>
internal sealed record MealPageMethods(MethodBase Page, IReadOnlyList<MethodBase> Sections)
{
    /// <summary>The page of the game. Throws when it is not the known one.</summary>
    public static MealPageMethods OfGame()
    {
        MethodBase page = AccessTools.DeclaredMethod(typeof(GuiHandbookMealRecipePage), "GetPageText",
                new[] { typeof(ICoreClientAPI), typeof(ItemStack[]), typeof(ActionConsumable<string>) })
            ?? throw new InvalidOperationException("GuiHandbookMealRecipePage.GetPageText was not found");
        List<MethodBase> sections = AccessTools.GetDeclaredMethods(typeof(GuiHandbookMealRecipePage)).Where(m => m != page && PagePatchReview.Uses(m)).ToList<MethodBase>();
        return PagePatchReview.Uses(page) && sections.Count > 0
            ? new MealPageMethods(page, sections)
            : throw new InvalidOperationException("GuiHandbookMealRecipePage does not hand on the handbook's stacks");
    }
}

/// <summary>What the last page was built from.</summary>
/// <param name="Stacks">The length of the stack list its sections got.</param>
/// <param name="StackReason">Why that was the full list.</param>
/// <param name="Recipes">How many grid recipes "Created by" looked at; null when it did not ask.</param>
/// <param name="RecipeReason">Why those were all.</param>
/// <param name="FullSections">How many sections got the full stack list although the page did not.</param>
internal sealed record PageBuildUse(int Stacks, PageFullListReason StackReason, int? Recipes = null, PageFullListReason RecipeReason = PageFullListReason.None,
    int FullSections = 0)
{
    /// <summary>Those sections.</summary>
    public IReadOnlyCollection<MethodBase> FullSectionMethods { get; init; } = Array.Empty<MethodBase>();

    /// <summary>Where "Ingredient for" took the outputs of the grid recipes from, or why it asked every recipe; null when it did not ask.</summary>
    public string? Outputs { get; init; }

    /// <summary>How many pie recipes "Ingredient for" asked; null when it did not ask.</summary>
    public int? Pies { get; init; }
}

/// <summary>
/// Makes vanilla's item page builder use the page index (DES-0005 sections 5 and 6), under <see cref="EvenBetterHandbookModSystem.HarmonyId"/>:
/// <list type="bullet">
/// <item>A prefix on <c>GetHandbookInfo</c>, innermost, gives the builder the stacks its page needs instead of all of them. Other mods'
/// prefixes there ran before it and saw the full list.</item>
/// <item>A postfix, outermost, on that method and on every section puts the full list back, so other mods' postfixes work with every
/// stack: some keep what they find there for the whole session (A Culinary Artillery).</item>
/// <item>A prefix, outermost, on every section gives it the full list when another mod's patch on it asks for that
/// (<see cref="PagePatchReview"/>).</item>
/// <item>A transpiler on <c>addCreatedByInfo</c> puts one call behind the one place that reads the game's grid recipes.</item>
/// </list>
/// "Ingredient for" and "Stored in" also get quicker ways to do what they do with long lists: see <c>PageUsesPatches.cs</c>. The two sections
/// that go through the creatures of the game do not read their JSON at every page: see <c>PageCreaturePatches.cs</c>.
/// The game's meal and pie page (<c>GuiHandbookMealRecipePage.GetPageText</c>) gets the first three of these too, apart from the item
/// pages': when one of the two cannot be patched the other still works.
/// Lists are told apart by reference, so a call with any other list is left alone, and a page that was left by an exception cannot change
/// the next one. Every doubt, failure or other thread means the full list. Vanilla's window, EvenBetterHandbook's, BetterUIX and
/// OverhaulLib's grouped pages all end in <c>GetHandbookInfo</c>. Main thread.
/// </summary>
internal static partial class PageBuilderPatches
{
    /// <summary>The priority of a patch that runs before all others.</summary>
    public const int Outermost = int.MaxValue;

    /// <summary>The priority of a prefix that runs right before the original.</summary>
    private const int Innermost = int.MinValue;

    /// <summary>One running call of <c>GetHandbookInfo</c>; without a short list it changes nothing.</summary>
    private sealed class Frame(Frame? parent)
    {
        public readonly Frame? Parent = parent;
        public ItemStack[]? Full;
        public ItemStack[]? Short;
        public PagePatchLimits? Limits;

        /// <summary>What the page around this one was collecting.</summary>
        public (Uses? Uses, PageOutputs.Run? Run) Outer;
    }

    private static readonly MethodInfo ForMethod = AccessTools.Method(typeof(PageBuilderPatches), nameof(For));

    private static readonly List<(MethodBase Method, MethodInfo Patch)> applied = new();
    private static ILogger? logger;
    private static HandbookOnceLog? once;
    private static System.Func<PageFeed?>? feed;
    private static PagePatchReview? review;
    private static PagePatchReview? mealReview;
    private static int thread;
    private static int switchedOff;
    private static Frame? current;

    /// <summary>Whether the patches are on.</summary>
    public static bool Installed { get; private set; }

    /// <summary>Whether the patches on meal and pie pages are on.</summary>
    public static bool MealsInstalled { get; private set; }

    /// <summary>Whether "Created by" asks for its recipes (its code had the known shape when it was patched last).</summary>
    public static bool RecipesFed { get; private set; }

    /// <summary>What the last page was built from, or null since <see cref="Forget"/>.</summary>
    public static PageBuildUse? Last { get; private set; }

    /// <summary>
    /// Puts the patches on, once per game session (more calls do nothing). Never throws: when one of them fails, all come off again and
    /// pages are built from the full lists. Main thread.
    /// </summary>
    /// <param name="harmony">The Harmony of EvenBetterHandbook's id.</param>
    /// <param name="log">The logger.</param>
    /// <param name="onceLog">What was said this game session.</param>
    /// <param name="pageFeed">Gives the feed of the running world, or null when there is none.</param>
    /// <param name="methods">The builder; null: the game's.</param>
    public static void Install(Harmony harmony, ILogger log, HandbookOnceLog onceLog, System.Func<PageFeed?> pageFeed, PageBuilderMethods? methods = null)
    {
        if (Installed || !onceLog.First("page-builder-install"))
        {
            return;
        }
        logger = log;
        once = onceLog;
        feed = pageFeed;
        thread = Environment.CurrentManagedThreadId;
        try
        {
            methods ??= PageBuilderMethods.OfGame();
            review = new PagePatchReview(methods.Page, methods.CreatedBy, methods.Sections, methods.Slideshow, Of(nameof(SectionPostfix)), log, onceLog);
            foreach (MethodBase section in methods.Sections.Where(m => PagePatchReview.IndexOf(m, PagePatchReview.StacksParameter, typeof(ItemStack[])) >= 0))
            {
                Patch(harmony, section, prefix: Of(nameof(SectionPrefix)), postfix: Of(nameof(SectionPostfix)));
            }
            Patch(harmony, methods.CreatedBy, transpiler: Of(nameof(RecipeTranspiler)));
            // Last: nothing gets a short list before every section can give the full one back.
            Patch(harmony, methods.Page, prefix: Of(nameof(PagePrefix)), postfix: Of(nameof(PagePostfix)), finalizer: Of(nameof(PageFinalizer)));
            Installed = true;
        }
        catch (Exception ex)
        {
            log.Warning("Item pages: Patching the game's page builder failed; item pages are built from every item and recipe, as without EvenBetterHandbook: {0}", ex);
            Remove(harmony);
            return;
        }
        InstallUses(harmony, methods);
        InstallCreatures(harmony);
        int before = applied.Count;
        try
        {
            MealPageMethods meals = MealPageMethods.OfGame();
            mealReview = new PagePatchReview(meals.Page, null, meals.Sections, Array.Empty<MethodBase>(), Of(nameof(SectionPostfix)), log, onceLog);
            foreach (MethodBase section in meals.Sections)
            {
                Patch(harmony, section, prefix: Of(nameof(SectionPrefix)), postfix: Of(nameof(SectionPostfix)));
            }
            Patch(harmony, meals.Page, prefix: Of(nameof(MealPrefix)), postfix: Of(nameof(PagePostfix)), finalizer: Of(nameof(PageFinalizer)));
            MealsInstalled = true;
        }
        catch (Exception ex)
        {
            log.Warning("Item pages: Patching the game's meal pages failed; meal and pie pages are built from every item, as without EvenBetterHandbook: {0}", ex);
            Unpatch(harmony, before);
            mealReview = null;
        }
    }

    /// <summary>EvenBetterHandbook unpatched its Harmony id: nothing is left to do here.</summary>
    public static void OnUnpatched()
    {
        applied.Clear();
        Installed = RecipesFed = MealsInstalled = UsesInstalled = CreaturesFed = false;
        food = null;
        logger = null;
        once = null;
        feed = null;
        review = mealReview = null;
        current = null;
        uses = null;
        run = null;
        OutputsFed = PiesFed = false;
        Last = null;
        switchedOff = 0;
    }

    /// <summary>Forgets <see cref="Last"/>, before a page that may not ask at all.</summary>
    public static void Forget() => Last = null;

    /// <summary>Runs <paramref name="build"/> with the full stack list and all recipes.</summary>
    public static void WithFullLists(Action build)
    {
        switchedOff++;
        try
        {
            build();
        }
        finally
        {
            switchedOff--;
        }
    }

    private static MethodInfo Of(string name) => AccessTools.DeclaredMethod(typeof(PageBuilderPatches), name);

    private static void Patch(Harmony harmony, MethodBase method, MethodInfo? prefix = null, MethodInfo? postfix = null, MethodInfo? transpiler = null,
        MethodInfo? finalizer = null)
    {
        static HarmonyMethod? At(MethodInfo? patch, int priority) => patch is null ? null : new HarmonyMethod(patch) { priority = priority };
        applied.AddRange(new[] { prefix, postfix, transpiler, finalizer }.OfType<MethodInfo>().Select(p => (method, p)));
        harmony.Patch(method, At(prefix, prefix?.Name is nameof(PagePrefix) or nameof(MealPrefix) ? Innermost : Outermost), At(postfix, Outermost), At(transpiler, Priority.Last),
            At(finalizer, Outermost));
    }

    private static void Remove(Harmony harmony)
    {
        Unpatch(harmony, 0);
        ILogger? log = logger;
        OnUnpatched();
        logger = log;
    }

    /// <summary>Takes the patches off that were put on after the first <paramref name="keep"/>.</summary>
    private static void Unpatch(Harmony harmony, int keep)
    {
        foreach ((MethodBase method, MethodInfo patch) in applied.Skip(keep).Reverse())
        {
            try
            {
                harmony.Unpatch(method, patch);
            }
            catch (Exception ex)
            {
                logger?.VerboseDebug("Item pages: Taking a patch off {0} failed: {1}", method.Name, ex.Message);
            }
        }
        applied.RemoveRange(keep, applied.Count - keep);
    }

    // ---------- the page ----------

    // Harmony hands all three the same __state, because they are in one class. A prefix with ref parameters does not run when another
    // mod's prefix replaced the method: then __state stays null and the others do nothing.

    private static void PagePrefix(ItemSlot inSlot, ref ItemStack[] allStacks, out Frame? __state)
        => __state = Enter(ref allStacks, review, (source, full) => source.Stacks(full, inSlot?.Itemstack));

    private static void MealPrefix(GuiHandbookMealRecipePage __instance, ref ItemStack[] allStacks, out Frame? __state)
        => __state = Enter(ref allStacks, mealReview, (source, full) => source.MealStacks is { } meals ? meals(full, __instance.Recipe) : (null, PageFullListReason.Unavailable));

    private static Frame? Enter(ref ItemStack[] allStacks, PagePatchReview? patches,
        System.Func<PageFeed, ItemStack[]?, (ItemStack[]? Stacks, PageFullListReason Reason)> ask)
    {
        if (Environment.CurrentManagedThreadId != thread)
        {
            return null;
        }
        var frame = new Frame(current) { Outer = (uses, run) };
        (uses, run) = (null, null);
        ItemStack[] full = allStacks;
        try
        {
            // Page content that builds another page may pass on the short list of its own.
            full = FrameOf(allStacks)?.Full ?? allStacks;
            PageBuildUse use = Choose(frame, full, patches, ask);
            if (frame.Parent is null)
            {
                Last = use;
            }
        }
        catch (Exception ex)
        {
            frame.Short = null;
            Failed(ex);
        }
        allStacks = frame.Short ?? full;
        return current = frame;
    }

    private static PageBuildUse Choose(Frame frame, ItemStack[] full, PagePatchReview? patches,
        System.Func<PageFeed, ItemStack[]?, (ItemStack[]? Stacks, PageFullListReason Reason)> ask)
    {
        int count = full?.Length ?? 0;
        if (switchedOff > 0)
        {
            return new PageBuildUse(count, PageFullListReason.SwitchedOff);
        }
        if (patches is null || feed?.Invoke() is not { } source)
        {
            return new PageBuildUse(count, PageFullListReason.Unavailable);
        }
        PagePatchLimits limits = frame.Limits = patches.Check();
        if (limits.WholePage)
        {
            return new PageBuildUse(count, PageFullListReason.UnreviewedPagePatch);
        }
        (ItemStack[]? found, PageFullListReason reason) = ask(source, full);
        if (found is null || reason != PageFullListReason.None)
        {
            return new PageBuildUse(count, reason == PageFullListReason.None ? PageFullListReason.Failed : reason);
        }
        frame.Full = full;
        frame.Short = found;
        return new PageBuildUse(found.Length, PageFullListReason.None, FullSections: limits.Sections.Count) { FullSectionMethods = limits.Sections.ToArray() };
    }

    private static void PagePostfix(ref ItemStack[] allStacks, Frame? __state)
    {
        if (__state?.Short is not null)
        {
            allStacks = __state.Full!;
        }
    }

    /// <summary>Also after an exception, which goes on unchanged.</summary>
    private static void PageFinalizer(ref ItemStack[] allStacks, Frame? __state)
    {
        if (__state is not null)
        {
            current = __state.Parent;
            (uses, run) = __state.Outer;
            if (__state.Short is not null)
            {
                allStacks = __state.Full!;
            }
        }
    }

    // ---------- the sections ----------

    private static void SectionPrefix(ref ItemStack[] allStacks, MethodBase __originalMethod)
    {
        if (FrameOf(allStacks) is { } frame && frame.Limits?.Sections.Contains(__originalMethod) == true)
        {
            allStacks = frame.Full!;
        }
    }

    private static void SectionPostfix(ref ItemStack[] allStacks)
    {
        if (FrameOf(allStacks) is { } frame)
        {
            allStacks = frame.Full!;
        }
    }

    /// <summary>The running page whose short list <paramref name="stacks"/> is, or null for any other list.</summary>
    private static Frame? FrameOf(ItemStack[]? stacks)
    {
        Frame? frame = current;
        while (frame is not null && (stacks is null || !ReferenceEquals(frame.Short, stacks)))
        {
            frame = frame.Parent;
        }
        return frame;
    }

    // ---------- the recipes ----------

    /// <summary>
    /// The recipes "Created by" has to look at for the page of <paramref name="stack"/>; called by its rewritten code with the game's list,
    /// right after reading it. The original still asks every recipe whether it makes the item. Never throws.
    /// </summary>
    public static List<GridRecipe> For(List<GridRecipe> all, ItemStack stack)
    {
        if (Environment.CurrentManagedThreadId != thread)
        {
            return all;
        }
        List<GridRecipe>? found = null;
        PageFullListReason reason;
        try
        {
            reason = switchedOff > 0 ? PageFullListReason.SwitchedOff
                : review is not { } patches || feed?.Invoke() is not { } source ? PageFullListReason.Unavailable
                : (current?.Limits ?? patches.Check()).AllRecipes ? PageFullListReason.UnreviewedRecipePatch
                : Ask(source, out found);
        }
        catch (Exception ex)
        {
            found = null;
            reason = PageFullListReason.Failed;
            Failed(ex);
        }
        if (Last is { } last && current is null or { Parent: null })
        {
            Last = last with { Recipes = (found ?? all)?.Count, RecipeReason = reason };
        }
        return found ?? all;

        PageFullListReason Ask(PageFeed source, out List<GridRecipe>? recipes)
        {
            (recipes, PageFullListReason why) = source.Recipes(all, stack);
            recipes = why == PageFullListReason.None ? recipes : null;
            return recipes is null && why == PageFullListReason.None ? PageFullListReason.Failed : why;
        }
    }

    /// <summary>
    /// Puts <c>For(…, stack)</c> behind the one call that reads the game's grid recipes. Harmony runs it again whenever someone patches the
    /// method. Any other shape: the code stays as it is, with one log line.
    /// </summary>
    private static IEnumerable<CodeInstruction> RecipeTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        List<CodeInstruction> code = instructions.ToList();
        RecipesFed = false;
        try
        {
            List<int> reads = Enumerable.Range(0, code.Count).Where(i => code[i].operand is MethodInfo { Name: "get_GridRecipes" } method
                && method.ReturnType == typeof(List<GridRecipe>) && method.GetParameters().Length == 0
                && (code[i].opcode == OpCodes.Callvirt || code[i].opcode == OpCodes.Call)).ToList();
            int stack = PagePatchReview.IndexOf(original, "stack", typeof(ItemStack));
            if (reads.Count != 1 || stack < 0)
            {
                if (once?.First("page-builder-recipes") == true)
                {
                    logger?.Notification("Item pages: {0}.{1} reads the grid recipes {2} times instead of once (another mod or another game version changed it); it looks through all of them, as without EvenBetterHandbook.",
                        original.DeclaringType?.Name, original.Name, reads.Count);
                }
                return code;
            }
            code.InsertRange(reads[0] + 1, new[]
            {
                CodeInstruction.LoadArgument(original.IsStatic ? stack : stack + 1), new CodeInstruction(OpCodes.Call, ForMethod),
            });
            RecipesFed = true;
            return code;
        }
        catch (Exception ex)
        {
            Failed(ex);
            return code;
        }
    }

    private static void Failed(Exception ex)
    {
        if (once?.First("page-builder-failed") == true)
        {
            logger?.Warning("Item pages: Choosing the items and recipes of a page failed; it is built from all of them: {0}", ex);
        }
    }
}
