using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.PageIndex;
using Xunit;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Which stacks a page gets (DES-0005 section 3): every relation, the order, and that every doubt adds stacks.</summary>
public sealed class PageIndexModelTests
{
    /// <summary>A small handbook: one stack per item, in the order they are added.</summary>
    private sealed class Handbook
    {
        public readonly List<PageItem> Items = new();
        public readonly List<int> Stacks = new();
        public readonly List<PageRecipe> Recipes = new();
        public readonly List<int[]?> Matches = new();
        public readonly List<PageFormingRecipe> Forming = new();
        public readonly HashSet<string> Smithed = new();
        public readonly List<PageAlloy> Alloys = new();
        public readonly Dictionary<string, string> IngotMetals = new();
        public readonly HashSet<string> UnreviewedEquality = new();

        public Handbook Add(string key, PageFacts? facts = null, int stacks = 1, bool grouped = false, bool always = false)
        {
            Stacks.AddRange(Enumerable.Repeat(Items.Count, stacks));
            Items.Add(new PageItem(key, facts ?? new PageFacts(), grouped, always));
            return this;
        }

        public PageIndexModel Model() => new(new PageIndexInput
        {
            Stacks = Stacks,
            Items = Items,
            Recipes = PageRecipes.Build(Recipes),
            IngredientMatches = Matches,
            Forming = Forming,
            Smithed = Smithed,
            Alloys = Alloys,
            IngotMetals = IngotMetals,
            UnreviewedEquality = UnreviewedEquality,
        });

        /// <summary>The keys on the page of <paramref name="key"/>, one per stack.</summary>
        public string[] Page(string key)
        {
            PageIndexModel model = Model();
            PageSelection selection = model.Select(model.NumberOf(key));
            Assert.Equal(PageFullListReason.None, selection.Reason);
            Assert.Equal(selection.Positions.Order(), selection.Positions);
            return selection.Positions.Select(p => Items[Stacks[p]].Key).ToArray();
        }

        public PageFullListReason Reason(string key)
        {
            PageIndexModel model = Model();
            PageSelection selection = model.Select(model.NumberOf(key));
            Assert.Empty(selection.Positions);
            return selection.Reason;
        }
    }

    private static PageFacts Makes(PageRelation relation, params string[] targets)
        => new() { Outputs = targets.Select(t => new PageOutput(relation, t)).ToArray() };

    public static TheoryData<byte> Relations => new(Enum.GetValues<PageRelation>().Select(r => (byte)r));

    [Theory]
    [MemberData(nameof(Relations))]
    public void WhateverMakesTheItemIsOnItsPageAndOnlyThere(byte relation)
    {
        Handbook book = new Handbook().Add("i:a:x").Add("b:a:maker", Makes((PageRelation)relation, "i:a:x", "i:a:absent")).Add("i:a:other");
        Assert.Equal(new[] { "i:a:x", "b:a:maker" }, book.Page("i:a:x"));
        Assert.Equal(new[] { "i:a:other" }, book.Page("i:a:other"));
        Assert.Equal(new[] { "b:a:maker" }, book.Page("b:a:maker"));
    }

    [Theory]
    [MemberData(nameof(Relations))]
    public void AnUnknownRelationIsOnEveryPage(byte relation)
    {
        Handbook book = new Handbook().Add("i:a:x").Add("i:a:doubt", new PageFacts { Unknown = (PageUnknown)(1u << relation) });
        Assert.Equal(new[] { "i:a:x", "i:a:doubt" }, book.Page("i:a:x"));
        Assert.Equal(1, book.Model().UnknownStacks);
    }

    [Theory]
    [InlineData((uint)PageUnknown.Tags)]
    [InlineData((uint)PageUnknown.Role)]
    [InlineData((uint)PageUnknown.Equality)]
    public void AnItemNobodyCanJudgeIsOnEveryPage(uint unknown)
        => Assert.Equal(new[] { "i:a:x", "i:a:doubt" }, new Handbook().Add("i:a:x").Add("i:a:doubt", new PageFacts { Unknown = (PageUnknown)unknown }).Page("i:a:x"));

    [Fact]
    public void AnItemAndABlockOfTheSameCodeAreTwoThings()
        => Assert.Equal(new[] { "i:a:x" }, new Handbook().Add("i:a:x").Add("b:a:x").Add("i:a:m", Makes(PageRelation.Drops, "b:a:x")).Page("i:a:x"));

    [Fact]
    public void AllStacksOfAnItemComeInTheHandbooksOrder()
    {
        // The stacks of one item need not be next to each other.
        Handbook book = new Handbook().Add("i:a:pot", new PageFacts { Traits = PageTraits.Always }, stacks: 2).Add("i:a:x").Add("i:a:other").Add("i:a:m", Makes(PageRelation.Ground, "i:a:x"));
        book.Stacks.Add(0);
        book.Stacks.Add(1);
        PageIndexModel model = book.Model();
        Assert.Equal(new[] { 0, 1, 2, 4, 5, 6 }, model.Select(1).Positions);
        Assert.Equal((7, 4, 3), (model.StackCount, model.ItemCount, model.AlwaysStacks));
    }

    [Fact]
    public void AlwaysAndTheHottestFuelAreOnEveryPage()
    {
        Handbook book = new Handbook().Add("i:a:x").Add("i:a:wood", new PageFacts { BurnTemperature = 700 }).Add("i:a:coke", new PageFacts { BurnTemperature = 1300 })
            .Add("i:a:charcoal", new PageFacts { BurnTemperature = 1300 }).Add("i:a:anvil", new PageFacts { Traits = PageTraits.Always }).Add("i:a:now", always: true);
        Assert.Equal(new[] { "i:a:x", "i:a:coke", "i:a:anvil", "i:a:now" }, book.Page("i:a:x"));
    }

    [Fact]
    public void AMoldsMetalIsTakenFromTheLastCodePart()
    {
        // As the builder does: "pickaxe-copper" shows what smelts into any ingot of copper.
        Handbook book = new Handbook().Add("i:a:pickaxe-copper").Add("i:a:nugget", Makes(PageRelation.Smelted, "i:a:ingot-copper")).Add("i:a:ore", Makes(PageRelation.Smelted, "i:a:ingot-tin"));
        book.IngotMetals["i:a:ingot-copper"] = "copper";
        book.IngotMetals["i:a:ingot-tin"] = "tin";
        Assert.Equal(new[] { "i:a:pickaxe-copper", "i:a:nugget" }, book.Page("i:a:pickaxe-copper"));
    }

    [Fact]
    public void AMetalBitShowsWhatItsAlloyIsMadeFrom()
    {
        Handbook book = new Handbook()
            .Add("i:a:metalbit-bronze", new PageFacts { Traits = PageTraits.MetalBit, Outputs = new[] { new PageOutput(PageRelation.Smelted, "i:a:ingot-bronze") } })
            .Add("i:a:nugget-copper", Makes(PageRelation.Smelted, "i:a:ingot-copper")).Add("i:a:nugget-tin", Makes(PageRelation.Smelted, "i:a:ingot-tin"))
            .Add("i:a:nugget-gold", Makes(PageRelation.Smelted, "i:a:ingot-gold"));
        book.Alloys.Add(new PageAlloy("i:a:ingot-bronze", new[] { "i:a:ingot-copper", "i:a:ingot-tin" }));
        Assert.Equal(new[] { "i:a:metalbit-bronze", "i:a:nugget-copper", "i:a:nugget-tin" }, book.Page("i:a:metalbit-bronze"));
        book.UnreviewedEquality.Add("i:a:ingot-tin");
        Assert.Equal(PageFullListReason.UnreviewedEquality, book.Reason("i:a:metalbit-bronze"));
    }

    [Theory]
    [InlineData((uint)PageTraits.IngotMoldPage, (uint)PageTraits.Ingot)]
    [InlineData((uint)PageTraits.FruitPressPage, (uint)PageTraits.Juiceable)]
    public void APageThatListsAKindGetsAllOfIt(uint page, uint kind)
        => Assert.Equal(new[] { "b:a:device", "i:a:fits" }, new Handbook().Add("b:a:device", new PageFacts { Traits = (PageTraits)page })
            .Add("i:a:fits", new PageFacts { Traits = (PageTraits)kind }).Add("i:a:other").Page("b:a:device"));

    [Fact]
    public void AQuernListsEverythingItGrinds()
        => Assert.Equal(new[] { "b:a:quern", "i:a:grain" }, new Handbook().Add("b:a:quern", new PageFacts { Traits = PageTraits.QuernPage })
            .Add("i:a:grain", Makes(PageRelation.Ground, "i:a:flour")).Add("i:a:ore", Makes(PageRelation.Crushed, "i:a:powder")).Page("b:a:quern"));

    [Fact]
    public void WhatIsSmithedNeedsEverythingAnAnvilShapes()
    {
        Handbook book = new Handbook().Add("i:a:blade").Add("i:a:ingot", new PageFacts { Traits = PageTraits.AnvilWorkable }).Add("i:a:other");
        Assert.Equal(new[] { "i:a:blade" }, book.Page("i:a:blade"));
        book.Smithed.Add("i:a:blade");
        Assert.Equal(new[] { "i:a:blade", "i:a:ingot" }, book.Page("i:a:blade"));
    }

    [Theory]
    [InlineData((uint)PageStorage.ToolRack, (uint)PageUnknown.Tool)]
    [InlineData((uint)PageStorage.Shelf, (uint)PageUnknown.Shelf)]
    [InlineData((uint)PageStorage.Liquid, (uint)PageUnknown.Liquid)]
    [InlineData((uint)PageStorage.Crock, (uint)PageUnknown.None)]
    [InlineData((uint)PageStorage.OmokTable, (uint)PageUnknown.None)]
    public void AContainerListsWhatFitsAndWhatMight(uint place, uint doubt)
    {
        Handbook book = new Handbook().Add("b:a:store", new PageFacts { Stores = (PageStorage)place }).Add("i:a:fits", new PageFacts { Fits = (PageStorage)place })
            .Add("i:a:doubt", new PageFacts { Unknown = (PageUnknown)doubt }).Add("i:a:other", new PageFacts { Fits = PageStorage.MoldRack });
        Assert.Equal(doubt == 0 ? new[] { "b:a:store", "i:a:fits" } : new[] { "b:a:store", "i:a:fits", "i:a:doubt" }, book.Page("b:a:store"));
        // Not knowing where something fits does not put it on other pages.
        Assert.Equal(new[] { "i:a:other" }, book.Page("i:a:other"));
    }

    [Fact]
    public void ADisplayListsItsCategoriesAndAStandItsClothes()
    {
        Handbook book = new Handbook().Add("b:a:table", new PageFacts { Surfaces = new[] { "table" } }).Add("b:a:stand", new PageFacts { HoldsDress = new[] { "head" } })
            .Add("i:a:cup", new PageFacts { Displays = new[] { "table", "wall" } }).Add("i:a:any", new PageFacts { Displays = new[] { PageFacts.AnyDisplay } })
            .Add("i:a:sign", new PageFacts { Displays = new[] { "wall" } }).Add("i:a:hat", new PageFacts { DressTypes = new[] { "head" } })
            .Add("i:a:boot", new PageFacts { DressTypes = new[] { "foot" } }).Add("i:a:doubt", new PageFacts { Unknown = PageUnknown.Display | PageUnknown.Dress });
        Assert.Equal(new[] { "b:a:table", "i:a:cup", "i:a:any", "i:a:doubt" }, book.Page("b:a:table"));
        Assert.Equal(new[] { "b:a:stand", "i:a:hat", "i:a:doubt" }, book.Page("b:a:stand"));
    }

    [Theory]
    [InlineData((uint)PageTraits.AsksEveryStack, (uint)PageUnknown.None, (int)PageFullListReason.AsksEveryStack)]
    [InlineData((uint)PageTraits.None, (uint)PageUnknown.Role, (int)PageFullListReason.UnknownRole)]
    [InlineData((uint)PageTraits.None, (uint)PageUnknown.Equality, (int)PageFullListReason.UnreviewedEquality)]
    [InlineData((uint)PageTraits.MetalBit, (uint)PageUnknown.Smelted, (int)PageFullListReason.UnknownSmelting)]
    public void SomePagesNeedEverything(uint traits, uint unknown, int reason)
        => Assert.Equal((PageFullListReason)reason, new Handbook().Add("i:a:x", new PageFacts { Traits = (PageTraits)traits, Unknown = (PageUnknown)unknown }).Reason("i:a:x"));

    [Fact]
    public void AnItemWithoutStacksIsNotListed()
    {
        PageIndexModel model = new Handbook().Add("i:a:x").Model();
        Assert.Equal(PageFullListReason.NotListed, model.Select(model.NumberOf("i:a:nothere")).Reason);
        Assert.Equal(-1, model.NumberOf(null));
    }

    // ---------- recipes ----------

    [Fact]
    public void ARecipesWildcardsBringWhatFitsThem()
    {
        Handbook book = new Handbook().Add("i:a:knife").Add("i:a:stone-1").Add("i:a:stone-2").Add("i:a:rope");
        book.Matches.Add(new[] { 1, 2 });
        book.Recipes.Add(new PageRecipe("i:a:knife", new[] { "i:a:rope" }, new[] { 0 }));
        Assert.Equal(new[] { "i:a:knife", "i:a:stone-1", "i:a:stone-2" }, book.Page("i:a:knife"));
        Assert.Equal(new[] { "i:a:stone-1", "i:a:stone-2", "i:a:rope" }, book.Page("i:a:rope"));
        Assert.Equal(new[] { "i:a:stone-1" }, book.Page("i:a:stone-1"));
    }

    [Fact]
    public void AnIngredientWithUnknownMatchesNeedsTheFullList()
    {
        Handbook book = new Handbook().Add("i:a:knife").Add("i:a:axe").Add("i:a:other");
        book.Matches.Add(null);
        book.Recipes.Add(new PageRecipe("i:a:knife", null, new[] { 0 }));
        book.Recipes.Add(new PageRecipe("i:a:axe", null, new[] { PageRecipes.UnknownIngredient }));
        Assert.Equal(PageFullListReason.UnknownIngredient, book.Reason("i:a:knife"));
        Assert.Equal(PageFullListReason.UnknownIngredient, book.Reason("i:a:axe"));
        Assert.Equal(new[] { "i:a:other" }, book.Page("i:a:other"));
    }

    [Fact]
    public void AKnappedOrFormedItemBringsItsMaterial()
    {
        Handbook book = new Handbook().Add("i:a:bowl").Add("i:a:clay").Add("i:a:clay-blue").Add("i:a:clay-red").Add("i:a:blade");
        book.Matches.Add(new[] { 2, 3 });
        book.Forming.Add(new PageFormingRecipe("i:a:bowl", "i:a:clay", 0));
        book.Forming.Add(new PageFormingRecipe("i:a:bowl", null, 0));
        book.Forming.Add(new PageFormingRecipe("i:a:blade", null, PageRecipes.UnknownIngredient));
        Assert.Equal(new[] { "i:a:bowl", "i:a:clay", "i:a:clay-blue", "i:a:clay-red" }, book.Page("i:a:bowl"));
        Assert.Equal(PageFullListReason.UnknownIngredient, book.Reason("i:a:blade"));
    }

    [Fact]
    public void WhatMakesAnItemThatComparesItselfIsOnEveryPage()
    {
        // The odd item may call itself equal to any page's item, whether it is in the handbook or not.
        Handbook book = new Handbook().Add("i:a:x").Add("i:a:maker", Makes(PageRelation.Drops, "i:a:odd")).Add("i:a:clay").Add("i:a:ingot", new PageFacts { Traits = PageTraits.AnvilWorkable });
        book.Forming.Add(new PageFormingRecipe("i:a:odd", "i:a:clay", 0));
        book.Smithed.Add("i:a:odd");
        Assert.Equal(new[] { "i:a:x" }, book.Page("i:a:x"));
        book.UnreviewedEquality.Add("i:a:odd");
        Assert.Equal(new[] { "i:a:x", "i:a:maker", "i:a:clay", "i:a:ingot" }, book.Page("i:a:x"));
    }

    [Fact]
    public void AGroupedPageGetsTheRecipesOfEveryGroupedItem()
    {
        Handbook book = new Handbook().Add("i:a:sword-iron", grouped: true).Add("i:a:sword-tin", grouped: true).Add("i:a:cup").Add("i:a:wood");
        book.Matches.Add(new[] { 3 });
        book.Recipes.Add(new PageRecipe("i:a:sword-iron", null, new[] { 0 }, Grouped: true));
        book.Recipes.Add(new PageRecipe("i:a:cup", null, null));
        PageIndexModel model = book.Model();
        Assert.Equal(new[] { 0 }, model.RecipesOf(1));
        Assert.Equal(new[] { 1 }, model.RecipesOf(2));
        Assert.Equal(new[] { "i:a:sword-tin", "i:a:wood" }, book.Page("i:a:sword-tin"));
    }
}

/// <summary>Recipes by what they make and give back.</summary>
public sealed class PageRecipesTests
{
    [Fact]
    public void RecipesComeInTheGamesOrderEachOnce()
    {
        PageRecipes recipes = PageRecipes.Build(new[]
        {
            new PageRecipe("i:a:x", null, null), new PageRecipe("i:a:y", new[] { "i:a:x", "i:a:x" }, null), new PageRecipe(null, null, null),
            new PageRecipe("i:a:x", new[] { "i:a:x" }, new[] { 4, 5 }),
        });
        Assert.Equal(new[] { 0, 1, 3 }, recipes.For("i:a:x"));
        Assert.Equal(new[] { 1 }, recipes.For("i:a:y"));
        Assert.Empty(recipes.For("i:a:z"));
        Assert.Equal(new[] { 4, 5 }, recipes.IngredientsOf(3));
        Assert.Null(recipes.IngredientsOf(0));
        Assert.Equal((4, 2), (recipes.Count, recipes.Keys));
    }

    [Fact]
    public void ARecipeNobodyReviewedIsOnEveryPage()
    {
        PageRecipes recipes = PageRecipes.Build(new[]
        {
            new PageRecipe("i:a:y", null, null, Anywhere: true), new PageRecipe("i:a:g", null, null, Grouped: true), new PageRecipe("i:a:x", null, null),
        });
        Assert.Equal(new[] { 0, 2 }, recipes.For("i:a:x"));
        Assert.Equal(new[] { 0, 1, 2 }, recipes.For("i:a:x", groupedPage: true));
        Assert.Equal(new[] { 0 }, recipes.For("i:a:nothing"));
    }
}
