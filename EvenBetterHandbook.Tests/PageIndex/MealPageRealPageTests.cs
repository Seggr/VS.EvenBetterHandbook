extern alias mod;

using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using Patches = mod::EvenBetterHandbook.PageIndex.PageBuilderPatches;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>The game's own meal and pie page shows the same with the page index as without it (<see cref="PageBuilderRealPageTests"/>).</summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class MealPageRealPageTests : HandbookTestWorld
{
    private static readonly System.Reflection.MethodInfo PageText = AccessTools.DeclaredMethod(typeof(GuiHandbookMealRecipePage), "GetPageText",
        [typeof(ICoreClientAPI), typeof(ItemStack[]), typeof(ActionConsumable<string>)]);

    private readonly Harmony foreign = new("ebh-tests-meals");

    private static FoodNutritionProperties Food(EnumFoodCategory category, float satiety, float health = 0) => new() { FoodCategory = category, Satiety = satiety, Health = health };

    private List<string> BuildMeal(CookingRecipe recipe, bool pie, ItemStack[] all)
    {
        var page = new GuiHandbookMealRecipePage(capi, recipe, pie ? 6 : 4, pie);
        List<string> content = ((RichTextComponentBase[])PageText.Invoke(page, [capi, all, (ActionConsumable<string>)(_ => true)])!).Select(Describe).ToList();
        // The test's language drops the numbers of the text.
        object facts = AccessTools.Field(typeof(GuiHandbookMealRecipePage), "cachedNutritionFacts").GetValue(page)!;
        content.Add("facts " + string.Join(" ", facts.GetType().GetFields().Select(f => f.Name + "=" + (f.GetValue(facts) is IEnumerable<EnumFoodCategory> many ? string.Join(",", many) : f.GetValue(facts)))));
        return content;
    }

    public override void Dispose()
    {
        foreign.UnpatchAll("ebh-tests-meals");
        base.Dispose();
    }

    /// <summary>Alone, and with the reviewed patches of the mods that are on these pages in a large mod list.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryMealAndPiePageShowsTheSame(bool mods)
    {
        for (int i = 0; i < 40; i++)
        {
            Add("game:filler-" + i, new Item());
        }
        AddPots();
        Add("game:meat-raw", new Item { NutritionProps = Food(EnumFoodCategory.Protein, 100) });
        Add("game:meat-cooked", new Item { NutritionProps = Food(EnumFoodCategory.Protein, 300, 1) });
        foreach (string berry in new[] { "blue", "red", "poison" })
        {
            Add("game:fruit-" + berry, new Item { NutritionProps = Food(EnumFoodCategory.Fruit, 80, berry == "poison" ? -5 : 0) }, "{\"handbook\":{\"mealRecipeGroupBy\":[\"fruit-*\"]}}");
        }
        Add("other:fruit-star", new Item { NutritionProps = Food(EnumFoodCategory.Fruit, 500) });
        Add("game:dough", new Item { NutritionProps = Food(EnumFoodCategory.Grain, 160) });
        Add("game:mushroom-field", new Block { NutritionProps = Food(EnumFoodCategory.Vegetable, 50) });
        CookingRecipe[] meals =
        [
            Meal("stew", ("meat", 1, 2, [Valid("game:meat-raw", "game:meat-cooked")]), ("fruit", 0, 2, [Valid("game:fruit-*")])),
            // The game asks a wildcard without looking at the class.
            Meal("jam", ("fruit", 2, 2, [Valid("*:fruit-*")]), ("extra", 0, 2, [Valid("game:mushroom-*"), Valid("game:filler-3")])),
            Meal("odd", ("nothing", 1, 1, [Valid("game:nosuch-*"), Valid("game:dough")])),
        ];
        CookingRecipe pie = Meal("fruitpie", ("dough", 2, 2, [Valid("game:dough")]), ("filling", 4, 4, [Valid("game:fruit-blue"), Valid("game:fruit-red"), Valid("game:fruit-poison")]),
            ("crust", 0, 1, [Valid("game:dough")]));
        ItemStack[] all = stacks.ToArray();
        cache["handbookallstacks"] = all;

        List<List<string>> plain = meals.Select(m => BuildMeal(m, false, all)).Append(BuildMeal(pie, true, all)).ToList();
        if (mods)
        {
            System.Reflection.MethodInfo matching = AccessTools.Method(typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.GetMatchingStack));
            foreign.Patch(matching, prefix: new HarmonyMethod(typeof(VindheimNutrition.WildcraftProcessing), "WholeMealPrefix"));
            foreign.Patch(matching, prefix: new HarmonyMethod(typeof(VintageStoryFoodOverhaul.DietaryIntegration.LegacyFoodRemainders), "CookingIngredientPrefix"));
            foreign.Patch(AccessTools.Method(typeof(GuiHandbookMealRecipePage), "getNutritionFacts"),
                prefix: new HarmonyMethod(typeof(RusticCookery.RoastHandbookPatch), "NutritionPrefix"));
        }
        using Game.PageIndexService service = Load(all);
        Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => service.Feed);
        Assert.True(Patches.MealsInstalled);
        for (int i = 0; i <= meals.Length; i++)
        {
            Assert.Equal(plain[i], i < meals.Length ? BuildMeal(meals[i], false, all) : BuildMeal(pie, true, all));
            Assert.Equal(Game.PageFullListReason.None, Patches.Last!.StackReason);
            Assert.InRange(Patches.Last!.Stacks, 1, 6);
        }
        Assert.Empty(log);

        // What is compared is really there.
        string stew = string.Join("\n", plain[0]);
        Assert.Contains("stacks meat-raw", stew);
        Assert.Contains("stacks meat-cooked", stew);
        Assert.Contains("stacks fruit-blue,fruit-red,fruit-poison", stew);
        Assert.Contains("Categories=Protein,Fruit", stew);
        Assert.Contains("fruit-star", string.Join("\n", plain[1]));
        Assert.Contains("mushroom-field", string.Join("\n", plain[1]));
        Assert.Matches("Categories=Grain,Fruit MinSatiety=[1-9]", plain[3][^1]);

        // Another list, a recipe changed after the index was ready, and the comparison's own full page.
        Assert.Equal(plain[0], BuildMeal(meals[0], false, all.ToArray()));
        Assert.Equal(Game.PageFullListReason.OtherList, Patches.Last!.StackReason);
        meals[2].Ingredients![0].ValidStacks = [Valid("game:filler-1*")];
        Assert.Contains("filler-12", string.Join("\n", BuildMeal(meals[2], false, all)));
        Assert.Equal(Game.PageFullListReason.None, Patches.Last!.StackReason);
        Patches.WithFullLists(() => Assert.Equal(plain[0], BuildMeal(meals[0], false, all)));
        Assert.Equal(Game.PageFullListReason.SwitchedOff, Patches.Last!.StackReason);
    }
}
