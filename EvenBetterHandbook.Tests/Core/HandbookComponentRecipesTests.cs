using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookComponentRecipes"/>: <see cref="HandbookComponentRecipes.Pages"/> per reference kind (the Output fallback to the
/// collectible's pages, references without a collectible, the lookups it must not call), and <see cref="HandbookComponentRecipes.Replay"/>
/// (the same frozen <see cref="HandbookComponentIndex"/> as calling <see cref="HandbookComponentIndex.AddRecipe"/> directly: names, their
/// order, the per-direction cap; page codes resolved at replay time).
/// </summary>
public sealed class HandbookComponentRecipesTests
{
    private const ulong Key = 0x1122334455667788UL;

    // The collectible table: index -> its handbook stacks' page codes.
    private static readonly string?[][] Table =
    {
        new[] { "item-a-1", "item-a-2" },
        new[] { "item-stick" },
        Array.Empty<string?>(),
        new[] { "block-log-oak", null, "", "block-log-oak-ns" },
    };

    private static readonly HashSet<string> PageSet = new(Table.SelectMany(p => p).OfType<string>().Where(p => p.Length > 0), StringComparer.Ordinal)
    {
        "handbook-mealrecipe-stew",
    };

    /// <summary>The table lookup as the component scan does it (HandbookComponentScan.Replay): out-of-range indices give no pages.</summary>
    private static IEnumerable<string?> TablePages(int index) => (uint)index < (uint)Table.Length ? Table[index] : Array.Empty<string?>();

    private static bool IsPage(string code) => PageSet.Contains(code);

    private static HandbookComponentRef Collectible(int index) => new(HandbookComponentRefKind.Collectible, index, null);

    private static HandbookComponentRef Output(int index, string? code) => new(HandbookComponentRefKind.Output, index, code);

    private static HandbookComponentRef Page(string code) => new(HandbookComponentRefKind.Page, -1, code);

    private static Func<int, IEnumerable<string?>> NoCollectibleLookup => i => throw new InvalidOperationException("collectible lookup " + i);

    private static Func<string, bool> NoPageLookup => c => throw new InvalidOperationException("page lookup " + c);

    // ---- Pages -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void CollectibleIsEveryPageOfTheCollectible()
    {
        Assert.Equal(Table[0], HandbookComponentRecipes.Pages(Collectible(0), TablePages, NoPageLookup));
        Assert.Equal(Table[3], HandbookComponentRecipes.Pages(Collectible(3), TablePages, NoPageLookup)); // as given: AddRecipe skips null / ""
        Assert.Empty(HandbookComponentRecipes.Pages(Collectible(2), TablePages, NoPageLookup));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-2)]
    [InlineData(int.MinValue)]
    public void CollectibleWithoutAnIndexHasNoPagesAndNoLookup(int index)
        => Assert.Empty(HandbookComponentRecipes.Pages(Collectible(index), NoCollectibleLookup, NoPageLookup));

    [Theory]
    [InlineData(4)]
    [InlineData(1000)]
    [InlineData(int.MaxValue)]
    public void OutOfRangeCollectibleHasNoPages(int index)
    {
        Assert.Empty(HandbookComponentRecipes.Pages(Collectible(index), TablePages, NoPageLookup));
        Assert.Empty(HandbookComponentRecipes.Pages(Output(index, "not-a-page"), TablePages, IsPage));
        Assert.Empty(HandbookComponentRecipes.Pages(Output(index, null), TablePages, IsPage));
    }

    [Fact]
    public void OutOfRangeCollectibleIsLeftToTheTableLookup()
    {
        // Pages has no table size: any index >= 0 goes to the lookup, whose job the range check is.
        var asked = new List<int>();
        IEnumerable<string?> Lookup(int i)
        {
            asked.Add(i);
            return Array.Empty<string?>();
        }
        Assert.Empty(HandbookComponentRecipes.Pages(Collectible(99), Lookup, NoPageLookup));
        Assert.Equal(new[] { 99 }, asked);
    }

    [Fact]
    public void OutputIsItsOwnPageWhenTheHandbookHasIt()
        => Assert.Equal(new[] { "item-a-2" }, HandbookComponentRecipes.Pages(Output(0, "item-a-2"), NoCollectibleLookup, IsPage));

    [Fact]
    public void OutputWithAPageCodeAndNoCollectibleIsItsPage()
        => Assert.Equal(new[] { "item-stick" }, HandbookComponentRecipes.Pages(Output(-1, "item-stick"), NoCollectibleLookup, IsPage));

    [Fact]
    public void OutputFallsBackToItsCollectiblesPagesWhenItsCodeIsNoPage()
    {
        var checkedCodes = new List<string>();
        bool Checking(string code)
        {
            checkedCodes.Add(code);
            return IsPage(code);
        }
        // e.g. a stack with random attributes whose page code changed since the scan.
        Assert.Equal(Table[0], HandbookComponentRecipes.Pages(Output(0, "item-a-old"), TablePages, Checking));
        Assert.Equal(new[] { "item-a-old" }, checkedCodes);
    }

    [Fact]
    public void OutputWithANullCodeIsItsCollectiblesPagesWithoutAPageLookup()
        => Assert.Equal(Table[1], HandbookComponentRecipes.Pages(Output(1, null), TablePages, NoPageLookup));

    [Fact]
    public void OutputWithAnEmptyCodeFallsBackToItsCollectible()
        => Assert.Equal(Table[1], HandbookComponentRecipes.Pages(Output(1, ""), TablePages, IsPage));

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-page")]
    public void OutputWithNeitherAPageNorACollectibleHasNoPages(string? code)
        => Assert.Empty(HandbookComponentRecipes.Pages(Output(-1, code), NoCollectibleLookup, IsPage));

    [Fact]
    public void PageIsItsFixedCodeWithoutAnyLookup()
    {
        Assert.Equal(new[] { "handbook-mealrecipe-stew" },
            HandbookComponentRecipes.Pages(Page("handbook-mealrecipe-stew"), NoCollectibleLookup, NoPageLookup));
        // Not checked against the handbook's pages: a meal / pie page is added after the item pages.
        Assert.Equal(new[] { "handbook-mealrecipe-unknown" },
            HandbookComponentRecipes.Pages(Page("handbook-mealrecipe-unknown"), NoCollectibleLookup, NoPageLookup));
    }

    [Fact]
    public void NoneHasNoPagesAndNoLookup()
    {
        Assert.Empty(HandbookComponentRecipes.Pages(HandbookComponentRef.None, NoCollectibleLookup, NoPageLookup));
        Assert.Empty(HandbookComponentRecipes.Pages(new HandbookComponentRef(HandbookComponentRefKind.None, 0, "item-stick"),
            NoCollectibleLookup, NoPageLookup));
    }

    [Fact]
    public void UnknownKindHasNoPages()
        => Assert.Empty(HandbookComponentRecipes.Pages(new HandbookComponentRef((HandbookComponentRefKind)9, 0, "item-stick"),
            NoCollectibleLookup, NoPageLookup));

    [Fact]
    public void NoneReferenceIsKindNoneWithoutCollectibleOrCode()
    {
        Assert.Equal(HandbookComponentRefKind.None, HandbookComponentRef.None.Kind);
        Assert.Equal(-1, HandbookComponentRef.None.Collectible);
        Assert.Null(HandbookComponentRef.None.Code);
        Assert.Equal(HandbookComponentRefKind.None, default(HandbookComponentRefKind));
    }

    // ---- Replay ------------------------------------------------------------------------------------------------------------------

    private static HandbookComponentRecipe Recipe(HandbookComponentRef output, string? name, params (HandbookComponentRef, string?)[] ingredients)
        => new(output, name, ingredients);

    private static HandbookComponentRecipes Sample() => new(Key, Table.Length, new[]
    {
        // A grid recipe: item-a from two sticks and a log.
        Recipe(Output(0, "item-a-1"), "Alpha", (Collectible(1), "Stick"), (Collectible(3), "Oak log"), (Collectible(1), "Stick")),
        // An output whose code is no page any more: every page of its collectible.
        Recipe(Output(0, "item-a-gone"), "Alpha variant", (Collectible(1), "Stick"), (HandbookComponentRef.None, "Fire")),
        // A meal recipe page.
        Recipe(Page("handbook-mealrecipe-stew"), "Stew", (Output(1, "item-stick"), "Stick"), (Collectible(0), "Alpha"),
            (Collectible(2), "Pageless"), (Collectible(0), null)),
        // An output without pages: its ingredients are still used in it.
        Recipe(HandbookComponentRef.None, "Nameless", (Collectible(3), "Oak log")),
        // An output without a name and an ingredient without pages.
        Recipe(Output(-1, "item-stick"), null, (HandbookComponentRef.None, "Water"), (Collectible(0), "")),
    });

    /// <summary>What Replay should do: AddRecipe with the pages each reference stands for, recipe by recipe, then Freeze.</summary>
    private static HandbookComponentIndex Direct(HandbookComponentRecipes recipes, Func<int, IEnumerable<string?>> collectiblePages,
        Func<string, bool> isPage)
    {
        var index = new HandbookComponentIndex();
        foreach (HandbookComponentRecipe recipe in recipes.Recipes)
        {
            index.AddRecipe(Resolve(recipe.Output, collectiblePages, isPage), recipe.OutputName,
                recipe.Ingredients.Select(i => ((IEnumerable<string?>)Resolve(i.Ref, collectiblePages, isPage), i.Name)).ToList());
        }
        return index.Freeze();
    }

    /// <summary>The kinds' meaning written out independently of <see cref="HandbookComponentRecipes.Pages"/>.</summary>
    private static string?[] Resolve(HandbookComponentRef reference, Func<int, IEnumerable<string?>> collectiblePages, Func<string, bool> isPage)
        => reference.Kind switch
        {
            HandbookComponentRefKind.Collectible => collectiblePages(reference.Collectible).ToArray(),
            HandbookComponentRefKind.Output when reference.Code is { } code && isPage(code) => new string?[] { code },
            HandbookComponentRefKind.Output when reference.Collectible >= 0 => collectiblePages(reference.Collectible).ToArray(),
            HandbookComponentRefKind.Page => new[] { reference.Code },
            _ => Array.Empty<string?>(),
        };

    private static IEnumerable<string> Snapshot(HandbookComponentIndex index, IEnumerable<string> codes)
        => codes.Select(c => c + " | made from: " + string.Join(", ", index.MadeFrom(c)) + " | used in: " + string.Join(", ", index.UsedIn(c))
            + " | text: " + index.Text(c).Replace("\n", "/"));

    private static readonly string[] AllCodes = PageSet.Concat(new[] { "item-a-gone", "handbook-mealrecipe-unknown" }).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void ReplayIsTheIndexOfCallingAddRecipeDirectly()
    {
        HandbookComponentRecipes recipes = Sample();
        HandbookComponentIndex replayed = recipes.Replay(TablePages, IsPage);
        HandbookComponentIndex direct = Direct(recipes, TablePages, IsPage);
        Assert.Equal(Snapshot(direct, AllCodes), Snapshot(replayed, AllCodes));
        Assert.Equal(direct.PageCount, replayed.PageCount);
    }

    [Fact]
    public void ReplayLinksEveryKind()
    {
        HandbookComponentIndex index = Sample().Replay(TablePages, IsPage);
        // Output with its page: only that page; the fallback recipe: every page of collectible 0; first-seen order, de-duplicated.
        Assert.Equal(new[] { "Stick", "Oak log", "Fire" }, index.MadeFrom("item-a-1"));
        Assert.Equal(new[] { "Stick", "Fire" }, index.MadeFrom("item-a-2"));
        Assert.Empty(index.MadeFrom("item-a-gone"));
        // The meal page: made from its ingredients (named ones only), its ingredients used in it.
        Assert.Equal(new[] { "Stick", "Alpha", "Pageless" }, index.MadeFrom("handbook-mealrecipe-stew"));
        Assert.Equal(new[] { "Alpha", "Alpha variant", "Stew" }, index.UsedIn("item-stick"));
        Assert.Equal(new[] { "Stew" }, index.UsedIn("item-a-1"));
        Assert.Equal(new[] { "Stew" }, index.UsedIn("item-a-2"));
        // An output without pages still names its ingredients' uses; an unnamed output adds nothing to its ingredients.
        Assert.Equal(new[] { "Alpha", "Nameless" }, index.UsedIn("block-log-oak"));
        Assert.Equal(new[] { "Alpha", "Nameless" }, index.UsedIn("block-log-oak-ns"));
        Assert.Equal(new[] { "Water" }, index.MadeFrom("item-stick"));
        Assert.Equal("Stick\nOak log\nFire\nStew", index.Text("item-a-1"));
    }

    [Fact]
    public void ReplayReturnsAFrozenIndex()
    {
        HandbookComponentIndex index = Sample().Replay(TablePages, IsPage);
        Assert.True(index.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => index.AddMadeFrom("item-a-1", "late"));
    }

    [Fact]
    public void ReplayOfNoRecipesIsEmpty()
    {
        HandbookComponentIndex index = new HandbookComponentRecipes(Key, 0, Array.Empty<HandbookComponentRecipe>()).Replay(NoCollectibleLookup, NoPageLookup);
        Assert.True(index.IsFrozen);
        Assert.Equal(0, index.PageCount);
    }

    [Fact]
    public void ReplayRejectsNullLookups()
    {
        HandbookComponentRecipes recipes = Sample();
        Assert.Throws<ArgumentNullException>(() => recipes.Replay(null!, IsPage));
        Assert.Throws<ArgumentNullException>(() => recipes.Replay(TablePages, null!));
    }

    [Fact]
    public void ReplayResolvesThePagesOfNow()
    {
        // The same links, another load: collectible 0's stacks got other page codes (random attributes), item-a-1 is gone.
        string?[][] other = { new[] { "item-a-7" }, new[] { "item-stick" }, Array.Empty<string?>(), new[] { "block-log-oak" } };
        var otherPages = new HashSet<string>(StringComparer.Ordinal) { "item-a-7", "item-stick", "block-log-oak" };
        IEnumerable<string?> OtherTable(int i) => (uint)i < (uint)other.Length ? other[i] : Array.Empty<string?>();

        HandbookComponentRecipes recipes = Sample();
        HandbookComponentIndex index = recipes.Replay(OtherTable, otherPages.Contains);
        Assert.Empty(index.MadeFrom("item-a-1"));
        Assert.Equal(new[] { "Stick", "Oak log", "Fire" }, index.MadeFrom("item-a-7"));
        Assert.Equal(new[] { "Stew" }, index.UsedIn("item-a-7"));
        string[] codes = otherPages.Concat(new[] { "item-a-1", "item-a-2", "handbook-mealrecipe-stew" }).ToArray();
        Assert.Equal(Snapshot(Direct(recipes, OtherTable, otherPages.Contains), codes), Snapshot(index, codes));
    }

    [Fact]
    public void ReplayKeepsTheFirstSeenNameOrderAcrossRecipes()
    {
        string[] names = { "zeta", "alpha", "mid", "alpha", "Zeta", "beta" };
        var recipes = new HandbookComponentRecipes(Key, Table.Length,
            names.Select(n => Recipe(Output(1, "item-stick"), "out-" + n, (Collectible(0), n))).ToArray());
        HandbookComponentIndex index = recipes.Replay(TablePages, IsPage);
        Assert.Equal(new[] { "zeta", "alpha", "mid", "Zeta", "beta" }, index.MadeFrom("item-stick"));
        Assert.Equal(new[] { "out-zeta", "out-alpha", "out-mid", "out-Zeta", "out-beta" }, index.UsedIn("item-a-1"));
        Assert.Equal(Snapshot(Direct(recipes, TablePages, IsPage), AllCodes), Snapshot(index, AllCodes));
    }

    [Fact]
    public void ReplayKeepsTheCapPerDirectionLikeAddRecipe()
    {
        int count = HandbookComponentIndex.MaxNamesPerDirection + 150;
        var list = new List<HandbookComponentRecipe>(count);
        for (int i = 0; i < count; i++)
        {
            // Outputs collectible 0 (two pages) from collectible 1; every recipe adds a new name in both directions.
            list.Add(Recipe(Output(0, null), "out-" + i, (Collectible(1), "in-" + i)));
        }
        var recipes = new HandbookComponentRecipes(Key, Table.Length, list);
        HandbookComponentIndex index = recipes.Replay(TablePages, IsPage);

        string[] firstIns = Enumerable.Range(0, HandbookComponentIndex.MaxNamesPerDirection).Select(i => "in-" + i).ToArray();
        string[] firstOuts = Enumerable.Range(0, HandbookComponentIndex.MaxNamesPerDirection).Select(i => "out-" + i).ToArray();
        Assert.Equal(firstIns, index.MadeFrom("item-a-1"));
        Assert.Equal(firstIns, index.MadeFrom("item-a-2"));
        Assert.Equal(firstOuts, index.UsedIn("item-stick"));
        Assert.Equal(Snapshot(Direct(recipes, TablePages, IsPage), AllCodes), Snapshot(index, AllCodes));
    }

    [Fact]
    public void ReplayCanRunTwiceWithTheSameResult()
    {
        HandbookComponentRecipes recipes = Sample();
        HandbookComponentIndex first = recipes.Replay(TablePages, IsPage);
        HandbookComponentIndex second = recipes.Replay(TablePages, IsPage);
        Assert.NotSame(first, second);
        Assert.Equal(Snapshot(first, AllCodes), Snapshot(second, AllCodes));
    }
}
