extern alias mod;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using Patches = mod::EvenBetterHandbook.PageIndex.PageBuilderPatches;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Tests that patch the game's or a shared class with Harmony, or rely on nobody else doing so: one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class HarmonyPatchCollection
{
    public const string Name = "Harmony patches";
}

/// <summary>
/// A page builder with the shape of the game's: the same method and parameter names, sections that note what they were given. Never inlined:
/// methods this small would be, into callers that ran often enough, and patches made after that would not be reached.
/// </summary>
public class StandInBuilder
{
    /// <summary>Every list a section worked with, in order: <c>section: length</c>.</summary>
    public readonly List<string> Seen = new();

    public readonly List<GridRecipe> Shown = new();
    public Action<ItemStack[]>? During;
    public ItemStack[]? LastList;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual string[] GetHandbookInfo(ItemSlot inSlot, ICoreClientAPI capi, ItemStack[] allStacks, ActionConsumable<string> openDetailPageFor)
    {
        ItemStack stack = inSlot.Itemstack!;
        LastList = allStacks;
        Seen.Add("page: " + allStacks.Length);
        List<ItemStack> fuels = allStacks.Take(1).ToList();
        addObtainedThroughInfo(capi, allStacks, openDetailPageFor, stack);
        addAlloyForInfo(capi, stack, fuels);
        During?.Invoke(allStacks);
        addIngredientForInfo(capi, allStacks, openDetailPageFor, stack, fuels);
        addCreatedByInfo(capi, allStacks, openDetailPageFor, stack, fuels);
        return Seen.ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    protected void addObtainedThroughInfo(ICoreClientAPI capi, ItemStack[] allStacks, ActionConsumable<string> openDetailPageFor, ItemStack stack)
        => Seen.Add("obtained: " + allStacks.Length);

    [MethodImpl(MethodImplOptions.NoInlining)]
    protected void addAlloyForInfo(ICoreClientAPI capi, ItemStack stack, List<ItemStack> fuels) => Seen.Add("alloy");

    [MethodImpl(MethodImplOptions.NoInlining)]
    protected void addIngredientForInfo(ICoreClientAPI capi, ItemStack[] allStacks, ActionConsumable<string> openDetailPageFor, ItemStack stack, List<ItemStack> fuels)
        => Seen.Add("ingredient: " + allStacks.Length);

    [MethodImpl(MethodImplOptions.NoInlining)]
    protected void addCreatedByInfo(ICoreClientAPI capi, ItemStack[] allStacks, ActionConsumable<string> openDetailPageFor, ItemStack stack, List<ItemStack> fuels)
    {
        Seen.Add("created: " + allStacks.Length);
        foreach (GridRecipe recipe in capi.World.GridRecipes)
        {
            // A closure over the page's stack, as in the game's method.
            if (allStacks.Any(s => ReferenceEquals(s, stack)))
            {
                Shown.Add(recipe);
            }
        }
    }
}

/// <summary>The same with a section that reads the recipes twice.</summary>
public class OddBuilder
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual int GetHandbookInfo(ItemSlot inSlot, ICoreClientAPI capi, ItemStack[] allStacks) => addCreatedByInfo(capi, allStacks, inSlot.Itemstack!);

    [MethodImpl(MethodImplOptions.NoInlining)]
    protected int addCreatedByInfo(ICoreClientAPI capi, ItemStack[] allStacks, ItemStack stack)
        => capi.World.GridRecipes.Count + capi.World.GridRecipes.Count + allStacks.Length;
}

/// <summary>
/// The patches that make the page builder use the page index (DES-0005 sections 5 and 6), on a stand-in for the game's class: who sees which
/// list, whatever other mods patch and whatever goes wrong.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageBuilderPatchesTests : IDisposable
{
    private const string Foreign = "ebh-tests-foreign";

    private readonly Harmony harmony = new("evenbetterhandbook");
    private readonly Harmony foreign = new(Foreign);
    private readonly ModCore.HandbookOnceLog once = new();
    private readonly List<string> log = new();
    private readonly ILogger logger;
    private readonly ItemStack[] full = Enumerable.Range(1, 10).Select(i => new ItemStack(new Item { ItemId = i, Code = new AssetLocation("game:i" + i) })).ToArray();
    private readonly List<GridRecipe> recipes = Enumerable.Range(0, 6).Select(_ => new GridRecipe()).ToList();
    private readonly ICoreClientAPI capi;
    private readonly StandInBuilder builder = new();
    private Game.PageFullListReason stackReason = Game.PageFullListReason.None;
    private Game.PageFullListReason recipeReason = Game.PageFullListReason.None;
    private bool throws;
    private static readonly List<string> Notes = new();

    public PageBuilderPatchesTests()
    {
        Notes.Clear();
        System.Func<object?[], object?> note = a =>
        {
            log.Add(string.Format((string)a[0]!, a.Length > 1 && a[1] is object[] args ? args : Array.Empty<object>()));
            return null;
        };
        logger = GameStub.Make<ILogger>(("Notification", note), ("Warning", note));
        IClientWorldAccessor world = GameStub.Make<IClientWorldAccessor>(("get_GridRecipes", _ => recipes));
        capi = GameStub.Make<ICoreClientAPI>(("get_World", _ => world));
    }

    public void Dispose()
    {
        foreign.UnpatchAll(Foreign);
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
    }

    /// <summary>The page of stack n gets itself and its successor, and the recipes 1 and 4.</summary>
    private Game.PageFeed Feed() => new(
        (all, stack) => throws ? throw new InvalidOperationException("broken")
            : stackReason != Game.PageFullListReason.None ? (null, stackReason)
            : !ReferenceEquals(all, full) ? (null, Game.PageFullListReason.OtherList)
            : (new[] { stack!, full[^1] }, Game.PageFullListReason.None),
        (all, _) => throws ? throw new InvalidOperationException("broken")
            : recipeReason != Game.PageFullListReason.None ? (null, recipeReason) : (new List<GridRecipe> { all![1], all[4] }, Game.PageFullListReason.None));

    private void Install(Type? type = null, IReadOnlyList<MethodBase>? slideshow = null)
        => Patches.Install(harmony, logger, once, Feed, Game.PageBuilderMethods.Of(type ?? typeof(StandInBuilder), slideshow ?? Array.Empty<MethodBase>()));

    private void Patch(string method, string? prefix = null, string? postfix = null, string? transpiler = null, string? finalizer = null,
        Action<HarmonyMethod>? with = null)
    {
        HarmonyMethod? Of(string? name)
        {
            if (name is null)
            {
                return null;
            }
            var made = new HarmonyMethod(typeof(PageBuilderPatchesTests), name);
            with?.Invoke(made);
            return made;
        }
        foreign.Patch(AccessTools.DeclaredMethod(typeof(StandInBuilder), method), Of(prefix), Of(postfix), Of(transpiler), Of(finalizer));
    }

    private void Build(ItemStack[]? stacks = null, int page = 0) => builder.GetHandbookInfo(new DummySlot(full[page]), capi, stacks ?? full, _ => true);

    // What other mods' patches look like.
    private static void NoteStacks(ItemStack[] allStacks, MethodBase __originalMethod) => Notes.Add(__originalMethod.Name + ": " + allStacks.Length);

    private static void NoteArgs(object[] __args) => Notes.Add("args: " + __args.OfType<ItemStack[]>().Single().Length);

    private static void NoteFuels(List<ItemStack> fuels) => Notes.Add("fuels: " + fuels.Count);

    private static void NoteNothing()
    {
    }

    private static bool Skip() => false;

    private static void Throw() => throw new InvalidOperationException("another mod");

    private static void NoteRenamed([HarmonyArgument("allStacks")] ItemStack[] everything) => Notes.Add("renamed: " + everything.Length);

    private static void NoteByNumber(ItemStack[] __1) => Notes.Add("number: " + __1.Length);

    private static IEnumerable<CodeInstruction> Unchanged(IEnumerable<CodeInstruction> instructions) => instructions;

    // ---------- the swap ----------

    [Fact]
    public void ThePageAndEverySectionGetTheShortListAndTheirRecipes()
    {
        Install();
        Assert.True(Patches.Installed);
        Assert.True(Patches.RecipesFed);
        Build();
        Assert.Equal(new[] { "page: 2", "obtained: 2", "alloy", "ingredient: 2", "created: 2" }, builder.Seen);
        Assert.Equal(new[] { recipes[1], recipes[4] }, builder.Shown);
        Assert.Equal(new Game.PageBuildUse(2, Game.PageFullListReason.None, 2), Patches.Last);
        Assert.Empty(log);
    }

    [Fact]
    public void OtherModsPostfixesSeeTheFullListWhoeverPatchedFirst()
    {
        Patch("addObtainedThroughInfo", postfix: nameof(NoteStacks), with: m => m.priority = Priority.First);
        Install();
        Patch("addCreatedByInfo", postfix: nameof(NoteStacks), with: m => m.priority = Priority.First);
        Patch("GetHandbookInfo", postfix: nameof(NoteStacks));
        Patch("addIngredientForInfo", postfix: nameof(NoteByNumber));
        Build();
        Assert.Equal(new[] { "addObtainedThroughInfo: 10", "number: 10", "addCreatedByInfo: 10", "GetHandbookInfo: 10" }, Notes);
        Assert.Contains("created: 2", builder.Seen);
        Assert.Empty(log);
    }

    [Theory]
    [InlineData("NotReady")]
    [InlineData("NotListed")]
    public void AReasonMeansTheFullList(string name)
    {
        var reason = Enum.Parse<Game.PageFullListReason>(name);
        stackReason = recipeReason = reason;
        Install();
        Build();
        Assert.Contains("page: 10", builder.Seen);
        Assert.Contains("created: 10", builder.Seen);
        Assert.Equal(recipes, builder.Shown);
        Assert.Equal(new Game.PageBuildUse(10, reason, 6, reason), Patches.Last);
    }

    [Fact]
    public void ACallWithAnotherListIsLeftAlone()
    {
        Install();
        Build(full.Take(5).ToArray());
        Assert.Contains("created: 5", builder.Seen);
    }

    [Fact]
    public void AFailureOfOursMeansTheFullListAndOneLine()
    {
        throws = true;
        Install();
        Build();
        Build();
        Assert.All(builder.Seen.Where(s => s != "alloy"), s => Assert.EndsWith(": 10", s));
        Assert.Equal(12, builder.Shown.Count);
        Assert.Contains("built from all of them", Assert.Single(log));
    }

    [Fact]
    public void AnExceptionGoesOnAndTheNextPageIsRight()
    {
        Install();
        Patch("GetHandbookInfo", postfix: nameof(NoteStacks));
        builder.During = _ => throw new FormatException("page");
        Assert.Throws<FormatException>(() => Build());
        ItemStack[] left = builder.LastList!;
        Assert.Equal(2, left.Length);
        builder.During = null;
        builder.Seen.Clear();
        // The short list of a page that ended is any other list again: no page is running that could give the full one for it.
        Build(left);
        Assert.Equal("page: 2", builder.Seen[0]);
        Build();
        Assert.Equal(new Game.PageBuildUse(2, Game.PageFullListReason.None, 2), Patches.Last);
        Assert.Equal(new[] { "GetHandbookInfo: 2", "GetHandbookInfo: 10" }, Notes);
    }

    [Fact]
    public void AnotherModsThrowingPostfixLeavesNothingBehind()
    {
        Install();
        Patch("addIngredientForInfo", postfix: nameof(Throw));
        Assert.Throws<InvalidOperationException>(() => Build());
        foreign.UnpatchAll(Foreign);
        builder.Seen.Clear();
        ItemStack[] left = builder.LastList!;
        Build(left);
        Assert.Contains("created: 2", builder.Seen);
        Assert.Equal(Game.PageFullListReason.OtherList, Patches.Last!.StackReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APageBuiltWhileAnotherIsBuiltGetsItsOwnList(bool passOnTheShortList)
    {
        Install();
        Patch("GetHandbookInfo", postfix: nameof(NoteStacks));
        Patch("addIngredientForInfo", postfix: nameof(NoteStacks));
        ItemStack[]? outer = null, inner = null;
        builder.During = list =>
        {
            outer = list;
            builder.During = l => inner = l;
            Build(passOnTheShortList ? list : full, page: 3);
            builder.During = null;
        };
        Build();
        Assert.Same(full[0], outer![0]);
        Assert.Same(full[3], inner![0]);
        Assert.Equal(2, inner.Length);
        Assert.Equal(new[] { "addIngredientForInfo: 10", "GetHandbookInfo: 10", "addIngredientForInfo: 10", "GetHandbookInfo: 10" }, Notes);
        // The outer page's sections after it still got theirs.
        Assert.Equal("created: 2", builder.Seen[^1]);
        Assert.Equal(4, builder.Shown.Count);
    }

    [Fact]
    public void AnExceptionInAnInnerPageKeepsTheOuterOne()
    {
        Install();
        Patch("addIngredientForInfo", postfix: nameof(NoteStacks));
        builder.During = _ =>
        {
            builder.During = _ => throw new FormatException();
            Assert.Throws<FormatException>(() => Build(page: 3));
            builder.During = null;
        };
        Build();
        Assert.Equal(new[] { "addIngredientForInfo: 10" }, Notes);
        Assert.Equal("created: 2", builder.Seen[^1]);
    }

    [Fact]
    public void WithFullListsSwitchesBothOffForItsCall()
    {
        Install();
        Patches.WithFullLists(() => Build());
        Assert.Equal(new Game.PageBuildUse(10, Game.PageFullListReason.SwitchedOff, 6, Game.PageFullListReason.SwitchedOff), Patches.Last);
        Assert.Throws<FormatException>(() => Patches.WithFullLists(() => throw new FormatException()));
        builder.Seen.Clear();
        Build();
        Assert.Equal("page: 2", builder.Seen[0]);
    }

    [Fact]
    public void AnotherThreadGetsTheFullList()
    {
        Install();
        var worker = new System.Threading.Thread(() => Build());
        worker.Start();
        worker.Join();
        Assert.Contains("created: 10", builder.Seen);
        Assert.Equal(6, builder.Shown.Count);
        Assert.Null(Patches.Last);
    }

    // ---------- other mods' patches ----------

    [Fact]
    public void APrefixOnASectionGivesThatSectionTheFullList()
    {
        Install();
        Patch("addIngredientForInfo", prefix: nameof(NoteStacks), with: m => m.priority = Priority.First);
        Build();
        Build();
        Assert.Equal(new[] { "addIngredientForInfo: 10", "addIngredientForInfo: 10" }, Notes);
        Assert.Equal(new[] { "page: 2", "obtained: 2", "alloy", "ingredient: 10", "created: 2" }, builder.Seen.Take(5));
        Assert.Equal(1, Patches.Last!.FullSections);
        Assert.Contains("not an error", Assert.Single(log));
        Assert.Contains(Foreign, log[0]);
    }

    [Fact]
    public void ARewrittenCreatedByGetsEverything()
    {
        Install();
        // Its code also gets the fuels, which are made from the page's list: the whole page is full.
        Patch("addCreatedByInfo", transpiler: nameof(Unchanged));
        Build();
        Assert.Equal(new Game.PageBuildUse(10, Game.PageFullListReason.UnreviewedPagePatch, 6, Game.PageFullListReason.UnreviewedRecipePatch), Patches.Last);
        foreign.UnpatchAll(Foreign);
        Build();
        Assert.Equal(new Game.PageBuildUse(2, Game.PageFullListReason.None, 2), Patches.Last);
        Patch("addCreatedByInfo", prefix: nameof(NoteNothing));
        Build();
        Assert.Equal("addCreatedByInfo", Assert.Single(Patches.Last!.FullSectionMethods).Name);
        Assert.Equal(new Game.PageBuildUse(2, Game.PageFullListReason.None, 6, Game.PageFullListReason.UnreviewedRecipePatch, 1),
            Patches.Last with { FullSectionMethods = Array.Empty<MethodBase>() });
        Assert.Equal("created: 10", builder.Seen[^1]);
    }

    [Theory]
    [InlineData("GetHandbookInfo", nameof(NoteNothing), null, null)]
    [InlineData("GetHandbookInfo", null, null, nameof(Unchanged))]
    [InlineData("GetHandbookInfo", null, nameof(NoteArgs), null)]
    [InlineData("addAlloyForInfo", null, nameof(NoteFuels), null)]
    [InlineData("addAlloyForInfo", null, null, nameof(Unchanged))]
    [InlineData("addIngredientForInfo", null, nameof(NoteFuels), null)]
    [InlineData("addIngredientForInfo", null, nameof(NoteArgs), null)]
    [InlineData("addIngredientForInfo", null, nameof(NoteRenamed), null)]
    public void WhatMayMissSomethingAnywhereGetsAFullPage(string method, string? prefix, string? postfix, string? transpiler)
    {
        Install();
        Patch(method, prefix, postfix, transpiler);
        Build();
        Assert.Equal(Game.PageFullListReason.UnreviewedPagePatch, Patches.Last!.StackReason);
        Assert.All(builder.Seen.Where(s => s != "alloy"), s => Assert.EndsWith(": 10", s));
        Assert.All(Notes.Where(n => n != "fuels: 1"), n => Assert.EndsWith(": 10", n));
        Assert.Single(log);
    }

    [Fact]
    public void ReviewedPatchesCostNothing()
    {
        Install();
        MethodInfo created = AccessTools.DeclaredMethod(typeof(StandInBuilder), "addCreatedByInfo");
        foreign.Patch(created, postfix: new HarmonyMethod(typeof(ACulinaryArtillery.GetHandbookCreatedByPatch), "Postfix"));
        foreign.Patch(created, transpiler: new HarmonyMethod(typeof(LTOCookingPlus.HandbookGrindFix), "Transpiler"));
        Build();
        Assert.Equal(new Game.PageBuildUse(2, Game.PageFullListReason.None, 2), Patches.Last);
        Assert.Equal(10, ACulinaryArtillery.GetHandbookCreatedByPatch.Seen);
        Assert.Empty(log);
    }

    [Theory]
    [InlineData("addAlloyForInfo", nameof(NoteNothing), null)]
    [InlineData("addObtainedThroughInfo", null, nameof(NoteNothing))]
    [InlineData("GetHandbookInfo", null, nameof(NoteNothing))]
    public void WhatCannotMissAnythingCostsNothing(string method, string? prefix, string? postfix)
    {
        Install();
        Patch(method, prefix, postfix);
        Build();
        Assert.Equal(new Game.PageBuildUse(2, Game.PageFullListReason.None, 2), Patches.Last);
        Assert.Empty(log);
    }

    [Fact]
    public void APostfixThatAsksToRunBeforeOursStillSeesTheFullList()
    {
        Install();
        Patch("addObtainedThroughInfo", postfix: nameof(NoteStacks), with: m => m.before = new[] { "evenbetterhandbook" });
        Build();
        Assert.Equal(new[] { "addObtainedThroughInfo: 10" }, Notes);
        Assert.Contains("obtained: 10", builder.Seen);
        Assert.Contains("created: 2", builder.Seen);
    }

    [Fact]
    public void AReplacedPageOrSectionLeavesTheOthersAlone()
    {
        Install();
        Patch("addIngredientForInfo", prefix: nameof(Skip));
        Build();
        Assert.Equal(new[] { "page: 2", "obtained: 2", "alloy", "created: 2" }, builder.Seen);
        Patch("GetHandbookInfo", prefix: nameof(Skip));
        Patch("GetHandbookInfo", postfix: nameof(NoteStacks));
        builder.Seen.Clear();
        Build();
        Assert.Empty(builder.Seen);
        Assert.Equal(new[] { "GetHandbookInfo: 10" }, Notes);
    }

    [Fact]
    public void APatchedSlideshowGetsAFullPage()
    {
        MethodInfo slideshow = AccessTools.Method(typeof(OddBuilder), "GetHandbookInfo");
        Install(slideshow: new[] { slideshow });
        foreign.Patch(slideshow, postfix: new HarmonyMethod(typeof(PageBuilderPatchesTests), nameof(NoteNothing)));
        Build();
        Assert.Equal(new Game.PageBuildUse(10, Game.PageFullListReason.UnreviewedPagePatch, 6, Game.PageFullListReason.UnreviewedRecipePatch), Patches.Last);
    }

    [Fact]
    public void WithoutThePostfixThatRestoresNothingIsShort()
    {
        Install();
        MethodInfo section = AccessTools.DeclaredMethod(typeof(StandInBuilder), "addObtainedThroughInfo");
        harmony.Unpatch(section, HarmonyPatchType.Postfix, "evenbetterhandbook");
        Build();
        Assert.Contains("page: 10", builder.Seen);
    }

    // ---------- the recipes ----------

    [Fact]
    public void ACreatedByOfAnotherShapeStaysAsItIs()
    {
        Install(typeof(OddBuilder));
        Assert.True(Patches.Installed);
        Assert.False(Patches.RecipesFed);
        Assert.Equal(6 + 6 + 2, new OddBuilder().GetHandbookInfo(new DummySlot(full[0]), capi, full));
        Assert.Contains("2 times instead of once", Assert.Single(log));
        // Patched again by somebody: the same answer, said once.
        foreign.Patch(AccessTools.DeclaredMethod(typeof(OddBuilder), "addCreatedByInfo"), postfix: new HarmonyMethod(typeof(PageBuilderPatchesTests), nameof(NoteNothing)));
        Assert.Single(log);
    }

    [Fact]
    public void ABuilderWithoutTheKnownMethodsIsNotPatched()
    {
        Patches.Install(harmony, logger, once, Feed, new Game.PageBuilderMethods(AccessTools.Method(typeof(OddBuilder), "GetHandbookInfo"),
            AccessTools.Method(typeof(OddBuilder), "addCreatedByInfo"), new MethodBase[] { AccessTools.Method(typeof(OddBuilder), "addCreatedByInfo") },
            Array.Empty<MethodBase>()));
        Assert.True(Patches.Installed);
        Patches.OnUnpatched();
        harmony.UnpatchAll("evenbetterhandbook");
        Assert.Throws<InvalidOperationException>(() => Game.PageBuilderMethods.Of(typeof(string), Array.Empty<MethodBase>()));
    }

    /// <summary>A builder whose page method does not name its slot as the game does: the patch cannot be made.</summary>
    private sealed class Renamed
    {
        public int GetHandbookInfo(ItemSlot slot, ItemStack[] allStacks) => addCreatedByInfo(allStacks, slot.Itemstack!);

        private int addCreatedByInfo(ItemStack[] allStacks, ItemStack stack) => allStacks.Length;
    }

    [Fact]
    public void AFailedInstallTakesEverythingOffAgain()
    {
        Install(typeof(Renamed));
        Assert.False(Patches.Installed);
        Assert.Contains(log, l => l.Contains("Patching the game's page builder failed"));
        foreach (string name in new[] { "GetHandbookInfo", "addCreatedByInfo" })
        {
            Assert.DoesNotContain("evenbetterhandbook", Harmony.GetPatchInfo(AccessTools.Method(typeof(Renamed), name))?.Owners ?? new(Array.Empty<string>()));
        }
        Install();
        Assert.False(Patches.Installed);
    }

    [Fact]
    public void InstallingTwiceDoesNothingAndOnlyOurIdGoes()
    {
        Install();
        Install();
        Patch("addIngredientForInfo", postfix: nameof(NoteStacks));
        MethodInfo page = AccessTools.DeclaredMethod(typeof(StandInBuilder), "GetHandbookInfo");
        Assert.Single(Harmony.GetPatchInfo(page).Prefixes);
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
        Build();
        Assert.Contains("page: 10", builder.Seen);
        Assert.Equal(6, builder.Shown.Count);
        Assert.Equal(new[] { "addIngredientForInfo: 10" }, Notes);
    }
}

/// <summary>
/// The same patches on the game's own class (<c>CollectibleBehaviorHandbookTextAndExtraInfo</c> of the game folder the tests are built
/// against): they apply, and the real code of "Created by" gets the call in the right place, together with rewrites like other mods'.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageBuilderPatchesOnTheGameTests : IDisposable
{
    private const string Foreign = "ebh-tests-foreign-game";
    private static readonly MethodInfo CreatedBy = AccessTools.DeclaredMethod(typeof(CollectibleBehaviorHandbookTextAndExtraInfo), "addCreatedByInfo");

    private readonly Harmony harmony = new("evenbetterhandbook");
    private readonly Harmony foreign = new(Foreign);
    private readonly List<string> log = new();

    public void Dispose()
    {
        foreign.UnpatchAll(Foreign);
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
    }

    private void Install(Game.PageFeed? feed = null)
    {
        System.Func<object?[], object?> note = a =>
        {
            log.Add((string)a[0]! + " " + string.Join(" ", a.Skip(1).Select(v => v is object[] list ? string.Join(" ", list) : v)));
            return null;
        };
        Patches.Install(harmony, GameStub.Make<ILogger>(("Notification", note), ("Warning", note)), new ModCore.HandbookOnceLog(), () => feed);
        Assert.Empty(log);
        Assert.True(Patches.Installed);
    }

    // Like OverhaulLib: another comparison in place of ItemStack.Satisfies.
    private static bool AlsoSatisfies(ItemStack candidate, ItemStack stack) => candidate.Satisfies(stack);

    private static IEnumerable<CodeInstruction> ReplaceSatisfies(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo satisfies = AccessTools.Method(typeof(ItemStack), nameof(ItemStack.Satisfies), new[] { typeof(ItemStack) });
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(satisfies))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(PageBuilderPatchesOnTheGameTests), nameof(AlsoSatisfies));
            }
            yield return instruction;
        }
    }

    // Like AttributeRenderingLibrary: declares a local and puts code at the start.
    private static IEnumerable<CodeInstruction> AddLocal(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        LocalBuilder local = generator.DeclareLocal(typeof(object));
        yield return new CodeInstruction(OpCodes.Ldarg_0);
        yield return new CodeInstruction(OpCodes.Stloc, local);
        foreach (CodeInstruction instruction in instructions)
        {
            yield return instruction;
        }
    }

    private static void CheckCreatedBy(List<CodeInstruction> code)
    {
        MethodInfo ours = AccessTools.Method(typeof(Patches), nameof(Patches.For));
        int call = Assert.Single(Enumerable.Range(0, code.Count), i => code[i].Calls(ours));
        Assert.Equal("get_GridRecipes", (code[call - 2].operand as MethodInfo)?.Name);
        Assert.Single(code, c => (c.operand as MethodInfo)?.Name == "get_GridRecipes");
        ParameterInfo argument = CreatedBy.GetParameters()[code[call - 1].ArgumentIndex() - 1];
        Assert.Equal(("stack", typeof(ItemStack)), (argument.Name, argument.ParameterType));
        // The list goes where it went before: into the loop.
        Assert.Equal("GetEnumerator", (code[call + 1].operand as MethodInfo)?.Name);
    }

    [Fact]
    public void TheIndexKnowsLtoCookingPlussRewriteOfCreatedBy()
    {
        Game.PageCodeReview Review() => new((mod::EvenBetterHandbook.Runtime.HandbookCodeIdentity)Activator.CreateInstance(
            typeof(mod::EvenBetterHandbook.Runtime.HandbookCodeIdentity), nonPublic: true)!);
        foreign.Patch(CreatedBy, transpiler: new HarmonyMethod(typeof(LTOCookingPlus.HandbookGrindFix), "Transpiler"));
        Assert.False(Review().CreatedByUnknown);
        foreign.Patch(CreatedBy, transpiler: new HarmonyMethod(typeof(PageBuilderPatchesOnTheGameTests), nameof(ReplaceSatisfies)));
        Assert.True(Review().CreatedByUnknown);
    }

    [Fact]
    public void ThePatchesApplyToTheGamesClass()
    {
        Install();
        Assert.True(Patches.RecipesFed);
        CheckCreatedBy(PatchProcessor.GetCurrentInstructions(CreatedBy));
        string[] patched = Harmony.GetAllPatchedMethods().Where(m => Harmony.GetPatchInfo(m).Postfixes.Any(p => p.owner == "evenbetterhandbook")).Select(m => m.Name).ToArray();
        foreach (string name in new[] { "GetHandbookInfo", "addObtainedThroughInfo", "addAlloyedFromInfo", "addProcessorForInfo", "addIngredientForInfo", "addCreatedByInfo",
                     "addStorableInfo", "addStoredInInfo", "OnHandbookPageComposed",
                     "GetPageText", "addGeneralInfo", "addIngredientLists", "getNutritionFacts", "getIngredientStacks" })
        {
            Assert.Contains(name, patched);
        }
        Assert.Equal(14, patched.Length);
        Assert.True(Patches.MealsInstalled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheyWorkWithOtherRewritesOfCreatedByInEitherOrder(bool oursFirst)
    {
        void Others()
        {
            foreign.Patch(CreatedBy, transpiler: new HarmonyMethod(typeof(PageBuilderPatchesOnTheGameTests), nameof(ReplaceSatisfies)));
            foreign.Patch(CreatedBy, transpiler: new HarmonyMethod(typeof(PageBuilderPatchesOnTheGameTests), nameof(AddLocal)));
        }
        if (!oursFirst)
        {
            Others();
        }
        Install();
        if (oursFirst)
        {
            Others();
        }
        Assert.True(Patches.RecipesFed);
        List<CodeInstruction> code = PatchProcessor.GetCurrentInstructions(CreatedBy);
        CheckCreatedBy(code);
        Assert.Contains(code, c => (c.operand as MethodInfo)?.Name == nameof(AlsoSatisfies));
    }
}
