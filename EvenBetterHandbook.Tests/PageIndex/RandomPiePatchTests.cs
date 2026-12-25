extern alias mod;

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;
using Xunit;
using ModCore = mod::EvenBetterHandbook.Core;
using ModRuntime = mod::EvenBetterHandbook.Runtime;
using Pies = mod::EvenBetterHandbook.Vanilla.RandomPiePatch;
using ValidStacks = System.Collections.Generic.Dictionary<Vintagestory.GameContent.CookingRecipeIngredient, System.Collections.Generic.HashSet<Vintagestory.API.Common.ItemStack?>>;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// The page of a pie's ingredient, made by the game's own page builder, opens with real pies while the recipe stage has not come to them; with
/// a replacement of the game's pie maker that behaves as A Culinary Artillery's does, and without one.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class RandomPiePatchTests : HandbookTestWorld
{
    private readonly Harmony foreign = new("ebh-tests-pies");
    private readonly Harmony seeing = new("ebh-tests-seeing");
    private readonly List<string> notes = new();
    private readonly ItemStack[] all;

    public RandomPiePatchTests()
    {
        ((GameStub)(object)logger).Answers["Notification"] = a =>
        {
            notes.Add((string)a[0]! + " " + string.Join(" ", a.Skip(1).Select(v => v is object[] list ? string.Join(" ", list) : v)));
            return null;
        };
        for (int i = 0; i < 30; i++)
        {
            Add("game:filler-" + i, new Item());
        }
        AddPots();
        foreach (string dough in new[] { "rye", "spelt" })
        {
            Add("game:dough-" + dough, new Item(), "{\"inPieProperties\":{\"partType\":\"Crust\",\"texture\":\"game:x\"}}");
        }
        foreach (string berry in new[] { "blue", "red", "black" })
        {
            Add("game:fruit-" + berry, new Item(), "{\"inPieProperties\":{\"partType\":\"Filling\",\"texture\":\"game:x\",\"allowMixing\":false}}");
        }
        Add("game:meat-raw", new Item());
        Add("game:meat-cooked", new Item());
        Add("game:plain", new Described());
        all = stacks.ToArray();
        mayMake.Set();
        (listed, madeOf, asked, seen) = (0, null, 0, 0);
        cache["handbookallstacks"] = all;
        cache["handbookpierecipes"] = new[]
        {
            Pie("berries", Valid("game:fruit-blue"), Valid("game:fruit-red")),
            Pie("wild", Valid("game:fruit-*")),
            Pie("meat", Valid("game:meat-raw", "game:meat-cooked")),
        };
    }

    public override void Dispose()
    {
        mayMake.Set();
        foreign.UnpatchAll("ebh-tests-pies");
        seeing.UnpatchAll("ebh-tests-seeing");
        Pies.OnUnpatched();
        base.Dispose();
    }

    private CookingRecipe Pie(string code, params CookingRecipeStack[] fillings)
        => Meal(code, ("dough", 1, 1, [Valid("game:dough-rye"), Valid("game:dough-spelt")]), ("filling", 4, 4, fillings), ("crust", 0, 1, [Valid("game:dough-rye"), Valid("game:dough-spelt")]));

    private CookingRecipe Recipe(string code) => ((CookingRecipe[])cache["handbookpierecipes"]).First(r => r.Code == code);

    private void Install() => Pies.Install(harmony, logger, new ModCore.HandbookOnceLog());

    /// <summary>What A Culinary Artillery 2.0.0-dev.33 does as far as it matters: without an entry it has null for every stack that is no liquid, and
    /// then looks for the item of the page among them.</summary>
    private static bool ReplacedPieMaker(ref ItemStack?[] __result, ICoreAPI api, ref ValidStacks? cachedValidStacksByIngredient, CookingRecipe recipe, ItemStack? ingredientStack)
    {
        cachedValidStacksByIngredient ??= recipe.Ingredients!.ToDictionary(i => i.Clone(), _ => new HashSet<ItemStack?> { null });
        string? wanted = ingredientStack is null ? null : recipe.Ingredients!.First(i => i.Matches(ingredientStack)).Code;
        ItemStack? Of(string code)
        {
            HashSet<ItemStack?> fitting = cached!.First(e => e.Key.Code == code).Value;
            return code == wanted ? fitting.First(s => s?.Collectible.Code == ingredientStack!.Collectible.Code) : fitting.First();
        }
        cached = cachedValidStacksByIngredient;
        ItemStack? filling = Of("filling");
        __result = [Of("dough"), filling, filling, filling, filling, Of("crust")];
        return false;
    }

    private static ValidStacks? cached;

    private static bool Throwing() => throw new InvalidOperationException("something else");

    private void Replace(string with) => foreign.Patch(AccessTools.Method(typeof(BlockPie), nameof(BlockPie.GenerateRandomPie)), prefix: new HarmonyMethod(typeof(RandomPiePatchTests), with));

    private ItemStack?[] Make(string recipe, string? wanted)
    {
        ValidStacks? none = null;
        return BlockPie.GenerateRandomPie(capi, ref none, Recipe(recipe), wanted is null ? null : Of(wanted));
    }

    private ValidStacks Entry(CookingRecipe recipe, ItemStack? wanted) => Pies.EntryOf(capi, all, recipe, wanted, out _);

    private static string Text(ValidStacks entry) => string.Join(" / ", entry.Select(e => e.Key.Code + "=" + Paths(e.Value)));

    [Fact]
    public void WithoutThePatchAReplacedPieMakerLeavesThePageUnmade()
    {
        Replace(nameof(ReplacedPieMaker));
        Assert.Contains("no matching element", Assert.Throws<InvalidOperationException>(() => Build(Of("game:fruit-blue"), all)).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePageOpensWithPiesOfItsItemBeforeTheRecipesAreBuilt(bool replaced)
    {
        if (replaced)
        {
            Replace(nameof(ReplacedPieMaker));
        }
        Install();
        foreach ((string item, string[] shown) in new[]
        {
            ("game:fruit-blue", new[] { "meal berries", "meal wild" }), ("game:fruit-black", ["meal wild"]), ("game:meat-cooked", ["meal meat"]),
            ("game:dough-spelt", ["meal berries", "meal wild", "meal meat"]),
        })
        {
            Assert.Equal(shown, Build(Of(item), all).Where(c => c.StartsWith("meal ", StringComparison.Ordinal)));
            // Once a second while the page is open.
            foreach (string pie in shown)
            {
                for (int i = 0; i < 20; i++)
                {
                    ItemStack?[] made = Make(pie["meal ".Length..], item);
                    Assert.Equal(6, made.Length);
                    Assert.All(made.Take(5), Assert.NotNull);
                    Assert.Contains(made, s => s?.Collectible.Code.ToString() == item);
                }
            }
        }
        Assert.Empty(notes);
        Assert.Empty(log);
        // Nothing of it is where the recipe stage puts its entries.
        Assert.DoesNotContain(cache.Keys, k => k.StartsWith("valstacksbying-", StringComparison.Ordinal));
    }

    [Fact]
    public void TheIngredientsAreThoseTheRecipeStageMakes()
    {
        CookingRecipe[] pies = (CookingRecipe[])cache["handbookpierecipes"];
        pies[1].Ingredients![1].ValidStacks[0].StackSize = 3;
        var queue = new ConcurrentQueue<ModRuntime.HandbookRecipeStage.Message>();
        ModRuntime.HandbookRecipeStage.Run(capi, null!, new ModRuntime.HandbookRecipeStage.Input(1, all, [], ModRuntime.HandbookPieRecipes.There(pies), [], null, null, null, false), queue, CancellationToken.None);
        Dictionary<string, string> stage = queue.OfType<ModRuntime.HandbookRecipeStage.Recipe>().ToDictionary(r => r.Source.Code!, r => Text(r.Valstacks!));
        Assert.Equal(pies.Length, stage.Count);
        foreach (CookingRecipe pie in pies)
        {
            Assert.Equal(stage[pie.Code!], Text(Entry(pie, null)));
            Assert.Equal(stage[pie.Code!], Text(Entry(pie, Of("game:fruit-red"))));
        }
        Assert.Contains("filling=fruit-blue*3,fruit-red*3,fruit-black*3", stage["wild"]);
        Assert.Contains("filling=meat-raw,meat-cooked", stage["meat"]);
        Assert.Contains(",none", stage["meat"]);
    }

    [Fact]
    public void AnEntryThatIsThereIsLeftAlone()
    {
        Replace(nameof(ReplacedPieMaker));
        Install();
        ValidStacks entry = Entry(Recipe("berries"), null);
        ValidStacks? given = entry;
        BlockPie.GenerateRandomPie(capi, ref given, Recipe("berries"), Of("game:fruit-red"));
        Assert.Same(entry, given);
        Assert.Same(entry, cached);
    }

    [Fact]
    public void WithoutTheHandbooksStacksTheGameIsLeftAlone()
    {
        Replace(nameof(ReplacedPieMaker));
        Install();
        cache.Remove("handbookallstacks");
        Assert.Throws<InvalidOperationException>(() => Make("berries", "game:fruit-red"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APieThatCannotBeMadeIsEmptyAndTheRestOfThePageIsThere(bool replaced)
    {
        if (replaced)
        {
            Replace(nameof(ReplacedPieMaker));
        }
        // An item the handbook does not list: the recipe takes it, but no handbook stack fits.
        Add("game:fruit-hidden", new Item());
        cache["handbookpierecipes"] = new[] { Pie("hidden", Valid("game:fruit-hidden")), Pie("both", Valid("game:fruit-hidden"), Valid("game:fruit-red")), Pie("berries", Valid("game:fruit-red")) };
        Install();
        Assert.Equal(["meal hidden", "meal both"], Build(Of("game:fruit-hidden"), all).Where(c => c.StartsWith("meal ", StringComparison.Ordinal)));
        Assert.Equal(["meal hidden", "meal both", "meal berries"], Build(Of("game:dough-rye"), all).Where(c => c.StartsWith("meal ", StringComparison.Ordinal)));
        Assert.All(Make("hidden", "game:dough-rye"), Assert.Null);
        Assert.All(Make("both", "game:fruit-hidden"), Assert.Null);
        Assert.NotNull(Make("both", "game:fruit-red")[1]);
        string note = Assert.Single(notes);
        Assert.Contains("hidden", note);
        Assert.Contains("no handbook stack fits its filling", note);
        Assert.Equal(replaced, note.Contains("ebh-tests-pies"));
        Assert.Empty(log);
    }

    private static int seen;

    private static void Sees() => seen++;

    private static void Nothing()
    {
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMessageNamesThoseWhosePatchesAreLeftOutAndTheOthersRun(bool byReference)
    {
        // What the game's method would have called, in each of its two forms, and one that only looks at the result.
        foreign.Patch(AccessTools.Method(typeof(CookingRecipe), nameof(CookingRecipe.Matches), byReference ? [typeof(ItemStack[]), typeof(int).MakeByRefType()] : [typeof(ItemStack[])]),
            postfix: new HarmonyMethod(typeof(RandomPiePatchTests), nameof(Nothing)));
        seeing.Patch(AccessTools.Method(typeof(BlockPie), nameof(BlockPie.GenerateRandomPie)), postfix: new HarmonyMethod(typeof(RandomPiePatchTests), nameof(Sees)));
        Add("game:fruit-hidden", new Item());
        cache["handbookpierecipes"] = new[] { Pie("hidden", Valid("game:fruit-hidden")) };
        Install();
        Assert.All(Make("hidden", null), Assert.Null);
        Assert.Equal(1, seen);
        string note = Assert.Single(notes);
        Assert.Contains("ebh-tests-pies", note);
        Assert.DoesNotContain("ebh-tests-seeing", note);
    }

    [Fact]
    public void AMessageThatCannotBeWrittenDoesNotKeepThePageFromOpening()
    {
        ((GameStub)(object)logger).Answers["Notification"] = _ => throw new InvalidOperationException("no log");
        ((GameStub)(object)logger).Answers["VerboseDebug"] = _ => throw new InvalidOperationException("no log");
        Add("game:fruit-hidden", new Item());
        cache["handbookpierecipes"] = new[] { Pie("hidden", Valid("game:fruit-hidden")), Pie("gone", Valid("game:fruit-hidden")) };
        Install();
        Assert.Equal(["meal hidden", "meal gone"], Build(Of("game:dough-rye"), all).Where(c => c.StartsWith("meal ", StringComparison.Ordinal)));
        Assert.All(Make("gone", "game:dough-rye"), Assert.Null);
    }

    // ---------- made once ----------

    private static int asked;

    private static void Asks() => asked++;

    /// <summary>Another mod that lets raw meat into every filling.</summary>
    private static void MeatFits(CookingRecipeIngredient __instance, ItemStack? inputStack, ref CookingRecipeStack? __result)
    {
        if (__instance.Code == "filling" && inputStack?.Collectible.Code.Path == "meat-raw")
        {
            __result ??= __instance.ValidStacks[0];
        }
    }

    [Fact]
    public void ThePagesOfAllItemsShareWhatWasMadeOfARecipe()
    {
        foreach (CookingRecipe recipe in (CookingRecipe[])cache["handbookpierecipes"])
        {
            ValidStacks rye = Entry(recipe, Of("game:dough-rye"));
            Assert.Same(rye, Entry(recipe, Of("game:dough-spelt")));
            Assert.Same(rye, Entry(recipe, Of("game:fruit-red")));
            Assert.Same(rye, Entry(recipe, Of("game:plain")));
            Assert.Same(rye, Entry(recipe, null));
        }
        Assert.Equal(3, Made);
    }

    [Fact]
    public void AnItemOnlyAnotherModsPatchLetsInHasItsOwn()
    {
        foreign.Patch(AccessTools.Method(typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.GetMatchingStack)), postfix: new HarmonyMethod(typeof(RandomPiePatchTests), nameof(MeatFits)));
        ValidStacks shared = Entry(Recipe("berries"), Of("game:dough-rye"));
        ItemStack meat = Of("game:meat-raw");
        ValidStacks own = Pies.EntryOf(capi, all, Recipe("berries"), meat, out string? problem);
        Assert.Null(problem);
        Assert.NotSame(shared, own);
        Assert.Contains("meat-raw", Text(own));
        Assert.DoesNotContain("meat-raw", Text(shared));
        Assert.Same(own, Entry(Recipe("berries"), Of("game:meat-raw")));
        Assert.Same(shared, Entry(Recipe("berries"), Of("game:dough-spelt")));
    }

    [Fact]
    public void WhetherAPieCanBeMadeIsAskedOncePerPage()
    {
        foreign.Patch(AccessTools.Method(typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.GetMatchingStack)), postfix: new HarmonyMethod(typeof(RandomPiePatchTests), nameof(Asks)));
        ItemStack page = Of("game:meat-raw");
        Pies.EntryOf(capi, all, Recipe("berries"), page, out string? problem);
        Assert.Contains("none of its ingredients takes", problem);
        Assert.True(asked > 0);
        asked = 0;
        // Once a second while the page is open.
        for (int i = 0; i < 10; i++)
        {
            Pies.EntryOf(capi, all, Recipe("berries"), page, out string? again);
            Assert.Equal(problem, again);
        }
        Assert.Equal(0, asked);
        // Another stack of the item may have attributes of its own.
        Pies.EntryOf(capi, all, Recipe("berries"), Of("game:meat-raw"), out _);
        Assert.True(asked > 0);
    }

    private static int Made => ((ICollection)AccessTools.Field(typeof(Pies), "made").GetValue(null)!).Count;

    [Fact]
    public void NothingOfItIsKeptAfterTheRecipesOrTheWorld()
    {
        Install();
        CookingRecipe berries = Recipe("berries");
        ModRuntime.HandbookSession session = Session();
        try
        {
            session.Builder.StartBuild([], all);
            Entry(berries, null);
            Assert.Equal(1, Made);
            Until(session, () => RecipesFinished(session), "the recipes do not end");
            Assert.Equal(0, Made);
            Entry(berries, null);
            Assert.Equal(1, Made);
        }
        finally
        {
            End(session);
        }
        Assert.Equal(0, Made);
    }

    [Fact]
    public void WhatOthersThrowIsNotCaught()
    {
        Replace(nameof(Throwing));
        Install();
        Assert.Equal("something else", Assert.Throws<InvalidOperationException>(() => Make("berries", "game:fruit-red")).Message);
        Assert.Equal("something else", Assert.Throws<InvalidOperationException>(() => Build(Of("game:fruit-red"), all)).Message);
    }

    [Fact]
    public void ItIsPutOnOnceAndComesBackWhenItWasTakenOff()
    {
        var method = AccessTools.Method(typeof(BlockPie), nameof(BlockPie.GenerateRandomPie));
        Install();
        Install();
        Assert.Single(Harmony.GetPatchInfo(method).Prefixes);
        harmony.Unpatch(method, HarmonyPatchType.All, "evenbetterhandbook");
        Assert.False(Pies.IsPatched());
        Install();
        Assert.True(Pies.IsPatched());
    }

    // ---------- the pie recipes themselves ----------

    private ModRuntime.HandbookSession Session()
        => new(null!, capi, logger, new ModCore.HandbookConfig { FrameBudgetMs = 0.0001, UsePageIndex = false, UseIndexCache = false },
            (ModSystemSurvivalHandbook)RuntimeHelpers.GetUninitializedObject(typeof(ModSystemSurvivalHandbook)), harmony, new ModCore.HandbookOnceLog());

    private static T Of<T>(ModRuntime.HandbookSession session, string field)
        => (T)AccessTools.Field(typeof(ModRuntime.HandbookBuilder), field).GetValue(session.Builder)!;

    private static bool RecipesFinished(ModRuntime.HandbookSession session) => Of<bool>(session, "recipeFinished");

    private void Until(ModRuntime.HandbookSession session, Func<bool> done, string what)
    {
        for (var watch = Stopwatch.StartNew(); !done(); Thread.Sleep(1))
        {
            Assert.True(watch.ElapsedMilliseconds < 30_000, what + "; " + string.Join("\n", log));
            session.OnRenderFrame(0.016f, EnumRenderStage.Before);
        }
    }

    private static void End(ModRuntime.HandbookSession session)
    {
        mayMake.Set();
        session.Dispose();
        SpinWait.SpinUntil(() => Of<int>(session, "backgroundWork") == 0, 30_000);
    }

    private static readonly ManualResetEventSlim mayMake = new(initialState: true);
    private static int listed;
    private static ItemStack[]? madeOf;

    /// <summary>Another mod that looks at what the pie recipes are made of, and takes its time.</summary>
    private static void Listing(ItemStack[] allStacks)
    {
        madeOf = allStacks;
        Interlocked.Increment(ref listed);
        mayMake.Wait(TimeSpan.FromSeconds(60));
    }

    private void PatchList(string with)
        => foreign.Patch(AccessTools.Method(typeof(BlockPie), nameof(BlockPie.GetHandbookRecipes)), prefix: new HarmonyMethod(typeof(RandomPiePatchTests), with));

    [Fact]
    public void ThePieRecipesAreMadeOnceForAnOpenedPageAndTheRecipeStage()
    {
        cache.Remove("handbookpierecipes");
        PatchList(nameof(Listing));
        mayMake.Reset();
        string code = GuiHandbookItemStackPage.PageCodeForStack(Of("game:plain"));
        ModRuntime.HandbookSession session = Session();
        try
        {
            session.Builder.StartBuild([], all);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref listed) == 1, 30_000));
            // The names are read meanwhile, and the recipe stage waits.
            Until(session, () => session.Pages.Knows(code) && Of<bool>(session, "recipeStarted"), "the build stands still");
            Assert.False(session.Builder.IsQuiet);
            Assert.False(cache.ContainsKey("handbookpierecipes"));

            _ = Task.Delay(200).ContinueWith(_ => mayMake.Set(), TaskScheduler.Default);
            Assert.IsType<GuiHandbookItemStackPage>(session.Pages.Materialize(code));
            Assert.True(mayMake.IsSet);
            var pies = (CookingRecipe[])cache["handbookpierecipes"];
            Assert.Equal(3, pies.Length);

            Until(session, () => RecipesFinished(session), "the recipes do not end");
            Assert.Same(pies, cache["handbookpierecipes"]);
            Assert.Same(pies, Of<CookingRecipe[]>(session, "pieRecipes"));
            Assert.Equal(1, listed);
            // The other thread had stacks of its own.
            Assert.Equal(all.Select(s => s.Collectible), madeOf!.Select(s => s.Collectible));
            Assert.Empty(madeOf!.Intersect(all, ReferenceEqualityComparer.Instance));
        }
        finally
        {
            End(session);
        }
    }

    [Fact]
    public void ThePieRecipesArePutInPlaceWithoutAPageOrTheRecipeStage()
    {
        cache.Remove("handbookpierecipes");
        ModRuntime.HandbookSession session = Session();
        try
        {
            session.Builder.StartBuild([], all);
            // The recipe stage is held back.
            session.Builder.HoldRecipes = () => true;
            Until(session, () => cache.ContainsKey("handbookpierecipes"), "no pie recipes");
            Assert.False(Of<bool>(session, "recipeStarted"));
        }
        finally
        {
            End(session);
        }
    }

    private static void NoList() => throw new InvalidOperationException("no list");

    [Fact]
    public void PieRecipesThatCannotBeMadeAreReportedOnceAndLeaveNothing()
    {
        cache.Remove("handbookpierecipes");
        PatchList(nameof(NoList));
        ModRuntime.HandbookSession session = Session();
        try
        {
            session.Builder.StartBuild([], all);
            session.Builder.EnsurePieRecipes();
            session.Builder.EnsurePieRecipes();
            Assert.Contains("no list", Assert.Single(log));
            Assert.False(cache.ContainsKey("handbookpierecipes"));
        }
        finally
        {
            End(session);
        }
    }

    [Fact]
    public void PieRecipesThatComeAfterTheWaitEndedAreTakenByTheNextPage()
    {
        cache.Remove("handbookpierecipes");
        PatchList(nameof(Listing));
        mayMake.Reset();
        ModRuntime.HandbookSession session = Session();
        try
        {
            session.Builder.PieWaitLimitMs = 0;
            session.Builder.StartBuild([], all);
            session.Builder.EnsurePieRecipes();
            session.Builder.EnsurePieRecipes();
            Assert.Contains("the pie recipes are not there", Assert.Single(log));
            Assert.False(cache.ContainsKey("handbookpierecipes"));

            // No frame of the build comes any more.
            mayMake.Set();
            Assert.True(SpinWait.SpinUntil(() => Of<ModRuntime.HandbookPieRecipes>(session, "pieSource").IsDone, 30_000));
            Assert.False(cache.ContainsKey("handbookpierecipes"));
            session.Builder.EnsurePieRecipes();
            Assert.Equal(3, ((CookingRecipe[])cache["handbookpierecipes"]).Length);
            Assert.Equal(1, listed);
            Assert.Single(log);
        }
        finally
        {
            End(session);
        }
    }

    [Fact]
    public void OnlyStacksThatBelongIntoPiesAreCopiedAndGiveTheSameRecipes()
    {
        ItemStack[] copies = ModRuntime.HandbookPieRecipes.Copies(all);
        Assert.Equal("dough-rye,dough-spelt,fruit-blue,fruit-red,fruit-black", Paths(copies));
        Assert.Empty(copies.Intersect(all, ReferenceEqualityComparer.Instance));
        string Recipes(ItemStack[] of) => string.Join("\n", ModRuntime.HandbookRecipeStage.MakePies(capi, of).Select(p => p.Code + ": "
            + string.Join(" / ", p.Ingredients!.Select(i => i.Code + "=" + string.Join(",", i.ValidStacks.Select(s => s.Code + "*" + s.StackSize))))));
        Assert.Contains("fruit-blue", Recipes(all));
        Assert.Equal(Recipes(all), Recipes(copies));
    }

    [Fact]
    public void AnItemPageOpenedBeforeThePieRecipesAreMadeHasThem()
    {
        cache.Remove("handbookpierecipes");
        // What the game does without them.
        Assert.Throws<NullReferenceException>(() => Build(Of("game:fruit-blue"), all));

        Install();
        ModRuntime.HandbookSession session = Session();
        try
        {
            session.Builder.StartBuild([], all);
            session.Builder.EnsurePieRecipes();
            var pies = (CookingRecipe[])cache["handbookpierecipes"];
            Assert.Equal(3, pies.Length);
            session.Builder.EnsurePieRecipes();
            Assert.Same(pies, cache["handbookpierecipes"]);
            Assert.Equal(["meal single-fruit-blue"], Build(Of("game:fruit-blue"), all).Where(c => c.StartsWith("meal ", StringComparison.Ordinal)));
            Assert.Empty(log);
        }
        finally
        {
            End(session);
        }
    }

    [Fact]
    public void PieRecipesTakeWhatTheyTakeAfterMatchingFromTheStart()
    {
        // The game drops a stack's attributes when it matches the recipe: a page must not show a pie for it before and fail after.
        ItemStack marked = Of("game:fruit-blue");
        marked.Attributes.SetString("kind", "marked");
        ItemStack[] with = [.. all.Where(s => s.Collectible.Code.Path != "fruit-blue"), marked];
        CookingRecipe[] pies = ModRuntime.HandbookRecipeStage.MakePies(capi, with);
        bool before = pies.Any(p => p.Ingredients!.Any(i => i.Matches(marked)));
        foreach (CookingRecipeIngredient ingredient in pies.SelectMany(p => p.Ingredients!))
        {
            AccessTools.Method(typeof(CookingRecipeIngredient), "Resolve").Invoke(ingredient, [world, "test"]);
        }
        Assert.False(before);
        Assert.Equal(before, pies.Any(p => p.Ingredients!.Any(i => i.Matches(marked))));
    }
}
