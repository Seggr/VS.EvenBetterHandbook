using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;
using Builder = Vintagestory.GameContent.CollectibleBehaviorHandbookTextAndExtraInfo;
using RecipesByIngredient = System.Collections.Generic.OrderedDictionary<Vintagestory.API.Common.IRecipeIngredientBase, System.Collections.Generic.List<Vintagestory.API.Common.IRecipeBase>>;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What the index knows that "Ingredient for" and "Stored in" can use.</summary>
/// <param name="PlainEquality">The items whose stacks equal stacks of the same item only.</param>
/// <param name="Outputs">What grid recipes make, remembered; null: it cannot be.</param>
/// <param name="MayTake">Which of these recipes may take a stack (<see cref="PageCookingItems.MayTake"/>); null: that is not known.</param>
internal sealed record PageUsesFeed(IReadOnlySet<CollectibleObject> PlainEquality, PageOutputs? Outputs = null,
    System.Func<CookingRecipe[], ItemStack, CookingRecipe[]>? MayTake = null);

/// <summary>
/// The part of <see cref="PageBuilderPatches"/> for items used in thousands of recipes (DES-0005 section 9). "Ingredient for" and "Stored in"
/// collect stacks in a list that is looked through for every new one, and again for every slideshow. A transpiler makes both call these
/// instead, with the same outcome:
/// <list type="bullet">
/// <item><see cref="AddUniquely"/> for the builder's <c>addToListUniquely</c>: asks only the entries that can equal the new one.</item>
/// <item><see cref="Slideshow"/> for the constructor of the slideshow: gives it only the stacks it may group.</item>
/// <item><see cref="SearchFor"/>, <see cref="Generate"/> and <see cref="GridDone"/> around "Ingredient for"'s way through the grid recipes: from
/// the second page on only the recipes that may make something else each time are asked (<see cref="PageOutputs"/>).</item>
/// <item><see cref="PiesFor"/> behind its reading of the pie recipes: leaves out the ones that cannot take the item.</item>
/// </list>
/// Everything around them, other mods' code included, runs as before. Whenever the index is not there, or another mod changed something these
/// rely on, they do what the game does.
/// </summary>
internal static partial class PageBuilderPatches
{
    /// <summary>One list being collected.</summary>
    private sealed class Uses(List<ItemStack> list, PageUsesFeed? feed)
    {
        public readonly List<ItemStack> List = list;
        public readonly PageUsesFeed? Feed = feed;
        public PageUniqueList<ItemStack>? Unique;
        public PageStackGroups? Groups;
    }

    private const string IngredientFor = "addIngredientForInfo";

    private static readonly MethodInfo? AddToList = AccessTools.DeclaredMethod(typeof(Builder), "addToListUniquely",
        new[] { typeof(ICoreClientAPI), typeof(List<ItemStack>), typeof(ItemStack) });

    private static readonly Action<Builder, ICoreClientAPI, List<ItemStack>, ItemStack>? AddToListAsTheGame
        = AddToList?.CreateDelegate<Action<Builder, ICoreClientAPI, List<ItemStack>, ItemStack>>();

    private static readonly ConstructorInfo? NewSlideshow = AccessTools.DeclaredConstructor(typeof(SlideshowItemstackTextComponent),
        new[] { typeof(ICoreClientAPI), typeof(ItemStack), typeof(List<ItemStack>), typeof(double), typeof(EnumFloat), typeof(Action<ItemStack>) });

    private static Uses? uses;
    private static PageOutputs.Run? run;

    /// <summary>Whether the sections with long lists use the quicker ways.</summary>
    public static bool UsesInstalled { get; private set; }

    private static void InstallUses(Harmony harmony, PageBuilderMethods methods)
    {
        int before = applied.Count;
        try
        {
            if (AddToListAsTheGame is null || NewSlideshow is null)
            {
                throw new InvalidOperationException("the page builder is not the known one");
            }
            foreach (MethodBase section in methods.Sections.Where(m => m.Name is IngredientFor or "addStoredInInfo"))
            {
                Patch(harmony, section, transpiler: Of(nameof(UsesTranspiler)));
            }
            UsesInstalled = true;
        }
        catch (Exception ex)
        {
            logger?.Warning("Item pages: Patching the sections with long lists failed; pages of items used in many recipes open as slowly as without EvenBetterHandbook: {0}", ex);
            Unpatch(harmony, before);
            OutputsFed = PiesFed = false;
        }
    }

    /// <summary>Whether "Ingredient for" remembers what grid recipes make.</summary>
    public static bool OutputsFed { get; private set; }

    /// <summary>Whether "Ingredient for" asks the pie recipes that may take the item only.</summary>
    public static bool PiesFed { get; private set; }

    /// <summary>Replaces the calls; what is not there is not replaced. Harmony runs it again whenever someone patches the method.</summary>
    private static IEnumerable<CodeInstruction> UsesTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        List<CodeInstruction> code = instructions.ToList();
        foreach (CodeInstruction step in code)
        {
            // Changed in place: labels and blocks stay.
            if (step.operand is MethodInfo method && method == AddToList)
            {
                step.opcode = OpCodes.Call;
                step.operand = Of(nameof(AddUniquely));
            }
            else if (step.opcode == OpCodes.Newobj && step.operand is ConstructorInfo constructor && constructor == NewSlideshow)
            {
                step.opcode = OpCodes.Call;
                step.operand = Of(nameof(Slideshow));
            }
        }
        if (original.Name == IngredientFor)
        {
            OutputsFed = InsertOutputs(code, original);
            PiesFed = InsertPies(code, original);
            if (!(OutputsFed && PiesFed) && original.DeclaringType == typeof(Builder) && once?.First("page-builder-uses") == true)
            {
                logger?.Notification("Item pages: {0}.{1} is not the known one (another mod or another game version changed it); pages of items used in many recipes may open slower.",
                    original.DeclaringType?.Name, original.Name);
            }
        }
        return code;
    }

    private static bool InsertOutputs(List<CodeInstruction> code, MethodBase original)
    {
        List<int> Where(System.Func<CodeInstruction, bool> test) => Enumerable.Range(0, code.Count).Where(i => test(code[i])).ToList();
        List<int> search = Where(c => c.operand is MethodInfo { Name: "get_FastSearchRecipesByIngredient" } m && m.ReturnType == typeof(RecipesByIngredient));
        List<int> generate = Where(c => c.opcode == OpCodes.Callvirt && c.operand is MethodInfo { Name: nameof(RecipeBase.GenerateOutputStack) } m
            && typeof(RecipeBase).IsAssignableFrom(m.DeclaringType));
        List<int> done = Where(c => c.opcode == OpCodes.Ldstr && c.operand is "handbook-recipematch-gridrecipes");
        // The first list made is the one of the outputs.
        int list = code.FindIndex(c => c.opcode == OpCodes.Newobj && c.operand is ConstructorInfo made && made.DeclaringType == typeof(List<ItemStack>));
        int capi = PagePatchReview.IndexOf(original, "capi", typeof(ICoreClientAPI));
        int stack = PagePatchReview.IndexOf(original, "stack", typeof(ItemStack));
        if (search.Count != 1 || generate.Count != 1 || done.Count != 1 || list < 0 || !(list < search[0] && search[0] < generate[0] && generate[0] < done[0])
            || !code[list + 1].IsStloc() || capi < 0 || stack < 0 || done[0] + 2 >= code.Count
            || code[done[0] + 1].operand is not MethodInfo { Name: nameof(FrameProfilerUtil.Mark) } || code[done[0] + 2].labels.Count > 0)
        {
            return false;
        }
        CodeInstruction Argument(int index) => CodeInstruction.LoadArgument(original.IsStatic ? index : index + 1);
        CodeInstruction store = code[list + 1];
        // From the end, so the places before stay right.
        code.InsertRange(done[0] + 2, new[]
        {
            Argument(capi), CodeInstruction.LoadLocal(store.LocalIndex()), Argument(stack), new CodeInstruction(OpCodes.Call, Of(nameof(GridDone))),
        });
        code[generate[0]].opcode = OpCodes.Call;
        code[generate[0]].operand = Of(nameof(Generate));
        code.InsertRange(search[0] + 1, new[] { Argument(stack), new CodeInstruction(OpCodes.Call, Of(nameof(SearchFor))) });
        return true;
    }

    private static bool InsertPies(List<CodeInstruction> code, MethodBase original)
    {
        List<int> reads = Enumerable.Range(1, code.Count - 1).Where(i => code[i - 1].operand is "handbookpierecipes"
            && code[i].operand is MethodInfo m && m.ReturnType == typeof(CookingRecipe[])).ToList();
        int stack = PagePatchReview.IndexOf(original, "stack", typeof(ItemStack));
        if (reads.Count != 1 || stack < 0)
        {
            return false;
        }
        code.InsertRange(reads[0] + 1, new[] { CodeInstruction.LoadArgument(original.IsStatic ? stack : stack + 1), new CodeInstruction(OpCodes.Call, Of(nameof(PiesFor))) });
        return true;
    }

    /// <summary>What may be used now: nothing without the index, or for the comparison's own page.</summary>
    private static PageUsesFeed? FeedNow()
    {
        try
        {
            return switchedOff == 0 && Environment.CurrentManagedThreadId == thread ? feed?.Invoke()?.Uses?.Invoke() : null;
        }
        catch (Exception ex)
        {
            Failed(ex);
            return null;
        }
    }

    /// <summary>
    /// Whether everything "Ingredient for" does with a recipe is known: another mod's code in or around it may treat each one differently, and
    /// differently next time. Then every recipe is asked at every page. Main thread.
    /// </summary>
    private static bool IngredientForIsKnown()
        => review is { } patches && !(current?.Limits ?? patches.Check()).Sections.Any(m => m.Name == IngredientFor) && PagePatchInfo.Of(AddToList) is null;

    // ---------- the grid recipes ----------

    /// <summary>The recipes "Ingredient for" has to go through for <paramref name="stack"/>, out of the game's search.</summary>
    private static RecipesByIngredient SearchFor(RecipesByIngredient search, ItemStack stack)
    {
        if (Environment.CurrentManagedThreadId != thread)
        {
            return search;
        }
        run = null;
        string source;
        try
        {
            if (!IngredientForIsKnown())
            {
                source = "all:unreviewedPatch";
            }
            else if (FeedNow() is not { } now)
            {
                source = switchedOff > 0 ? "all:switchedOff" : "all:notReady";
            }
            else if (now.Outputs is not { } outputs)
            {
                source = "all:unreviewedCrafting";
            }
            else
            {
                run = outputs.Start(search, stack);
                source = run is null ? "all:itemNotPlain" : run.Remembers ? "all:notRememberedYet" : "remembered";
            }
        }
        catch (Exception ex)
        {
            source = "all:failed";
            Failed(ex);
        }
        Note(use => use with { Outputs = source });
        return run?.Recipes ?? search;
    }

    /// <summary>Adds to <see cref="Last"/> when it is that page which runs, not one inside it.</summary>
    private static void Note(System.Func<PageBuildUse, PageBuildUse> change)
    {
        if (Last is { } last && current is null or { Parent: null })
        {
            Last = change(last);
        }
    }

    /// <summary>Lets <paramref name="recipe"/> make its output.</summary>
    private static void Generate(RecipeBase recipe, ItemSlot[] inputs, ItemSlot output)
    {
        recipe.GenerateOutputStack(inputs, output);
        if (run is not null && Environment.CurrentManagedThreadId == thread)
        {
            run.Made(recipe, output.Itemstack);
        }
    }

    /// <summary>"Ingredient for" is through the grid recipes, and nothing else is on its <paramref name="list"/> yet.</summary>
    private static void GridDone(ICoreClientAPI capi, List<ItemStack> list, ItemStack stack)
    {
        if (Environment.CurrentManagedThreadId != thread || run is not { } done)
        {
            return;
        }
        run = null;
        try
        {
            done.Done(stack, list, s => AddUniquely(null, capi, list, s));
        }
        catch (Exception ex) when (done.Remembers)
        {
            // The page is complete without it.
            Failed(ex);
        }
    }

    /// <summary>The pie recipes "Ingredient for" has to ask for <paramref name="stack"/>.</summary>
    private static CookingRecipe[] PiesFor(CookingRecipe[] all, ItemStack stack)
    {
        if (Environment.CurrentManagedThreadId != thread)
        {
            return all;
        }
        try
        {
            CookingRecipe[] asked = all is not null && stack?.Collectible is { } item && IngredientForIsKnown() && FeedNow() is { MayTake: { } mayTake } known
                && known.PlainEquality.Contains(item) ? mayTake(all, stack) : all!;
            Note(use => use with { Pies = asked?.Length });
            return asked;
        }
        catch (Exception ex)
        {
            Failed(ex);
            return all;
        }
    }

    // ---------- the lists ----------

    /// <summary>The state for <paramref name="list"/>; a page collects one list after the other.</summary>
    private static Uses UsesOf(List<ItemStack> list)
    {
        if (uses is { } known && ReferenceEquals(known.List, list))
        {
            return known;
        }
        PageUsesFeed? now = PagePatchInfo.Of(AddToList) is null ? FeedNow() : null;
        return uses = new Uses(list, now);
    }

    /// <summary>Adds <paramref name="entry"/> to <paramref name="list"/> unless something in it equals it, like the builder's own method.</summary>
    private static void AddUniquely(Builder? builder, ICoreClientAPI capi, List<ItemStack> list, ItemStack entry)
    {
        if (Environment.CurrentManagedThreadId == thread && run is { } page)
        {
            try
            {
                if (page.Adds(entry))
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                run = null;
                Failed(ex);
            }
        }
        if (Environment.CurrentManagedThreadId != thread || UsesOf(list) is not { Feed: { } known } state)
        {
            AddToListAsTheGame!(builder!, capi, list, entry);
            return;
        }
        state.Unique ??= new PageUniqueList<ItemStack>(list, KindOf, s => s?.Collectible is { } item && known.PlainEquality.Contains(item),
            (s, other) => s.Equals(capi.World, other, GlobalConstants.IgnoredStackAttributes));
        state.Unique.Add(entry);
    }

    /// <summary>What a stack has to share with another to equal it.</summary>
    internal static long KindOf(ItemStack? stack) => stack is null ? long.MinValue : ((long)stack.Class << 32) | (uint)stack.Id;

    /// <summary>The slideshow of <paramref name="first"/> and the stacks of <paramref name="list"/> grouped with it, which it takes off the
    /// list, like the constructor it stands for.</summary>
    private static SlideshowItemstackTextComponent Slideshow(ICoreClientAPI capi, ItemStack first, List<ItemStack> list, double size, EnumFloat floatType,
        Action<ItemStack> onClick)
    {
        if (switchedOff > 0 || Environment.CurrentManagedThreadId != thread)
        {
            return new SlideshowItemstackTextComponent(capi, first, list, size, floatType, onClick);
        }
        Uses state = UsesOf(list);
        if (state.Groups?.Knows(list) != true)
        {
            state.Groups = new PageStackGroups(first, list);
        }
        return state.Groups.Make(capi, first, size, floatType, onClick);
    }
}
