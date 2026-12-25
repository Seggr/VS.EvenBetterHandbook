extern alias mod;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Xunit;
using Xunit.Abstractions;
using ModCore = mod::EvenBetterHandbook.Core;
using Patches = mod::EvenBetterHandbook.PageIndex.PageBuilderPatches;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// "Obtained by killing and harvesting" and "Eaten by" of the game's own page builder say the same when the creatures' JSON is not read at
/// every page (DES-0005 section 16), also after it changed.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageCreaturesTests(ITestOutputHelper output) : HandbookTestWorld
{
    private void Creature(string code, string? attributes) => creatures.Add(new EntityProperties
    {
        Code = new AssetLocation(code), Drops = [], Attributes = attributes is null ? null : new JsonObject(JToken.Parse(attributes)),
    });

    private static FoodNutritionProperties Food(EnumFoodCategory category) => new() { FoodCategory = category, Satiety = 100 };

    private void MakeWorld()
    {
        Add("game:hide", new Item());
        Add("game:meat", new Item { NutritionProps = Food(EnumFoodCategory.Protein) });
        Add("game:grain", new Item { NutritionProps = Food(EnumFoodCategory.Grain) }, "{\"foodTags\":[\"grain\"]}");
        Add("game:poison", new Item { NutritionProps = Food(EnumFoodCategory.Grain) }, "{\"foodTags\":[\"grain\",\"poison\"]}");
        Add("game:lure", new Item(), "{\"foodTags\":[\"lure\"]}");
        Add("game:stone", new Item());
        Creature("game:pig", "{\"harvestableDrops\":[{\"type\":\"item\",\"code\":\"game:hide\"},{\"type\":\"item\",\"code\":\"game:meat\"}],"
            + "\"creatureDiet\":{\"foodCategories\":[\"Grain\"],\"skipFoodTags\":[\"poison\"]}}");
        Creature("game:wolf", "{\"harvestableDrops\":[{\"type\":\"item\",\"code\":\"game:hide\"}],\"creatureDiet\":{\"foodCategories\":[\"Protein\"],\"foodTags\":[\"lure\"]}}");
        Creature("other:wolf2", "{\"handbook\":{\"groupcode\":\"game:wolves\"},\"harvestableDrops\":[{\"type\":\"item\",\"code\":\"game:hide\"}],"
            + "\"creatureDiet\":{\"weightedFoodTags\":[{\"code\":\"grain\",\"weight\":0.1}]}}");
        Creature("game:rock", "{}");
        Creature("game:ghost", null);
    }

    private List<List<string>> Pages(ItemStack[] all) => all.Select(s => Build(s, all)).ToList();

    private void InstallAll() => Patches.Install(harmony, logger, new ModCore.HandbookOnceLog(), () => null);

    [Fact]
    public void TheSectionsSayTheSameAtEveryPage()
    {
        MakeWorld();
        ItemStack[] all = stacks.ToArray();
        List<List<string>> plain = Pages(all);
        InstallAll();
        Assert.True(Patches.CreaturesFed);
        Assert.Equal(plain, Pages(all));
        Assert.Equal(plain, Pages(all));
        Assert.Empty(log);

        // What is compared is really there.
        string Page(string code) => string.Join("\n", plain[stacks.FindIndex(s => s.Collectible.Code.ToString() == code)]);
        Assert.Contains("game:item-creature-pig, game:item-creature-wolf, game:wolves", Page("game:hide"));
        Assert.Contains("game:item-creature-pig, game:wolves", Page("game:grain"));
        Assert.DoesNotContain("item-creature-pig", Page("game:poison"));
        Assert.Contains("item-creature-wolf", Page("game:lure"));
        Assert.DoesNotContain("item-creature", Page("game:stone"));
    }

    [Fact]
    public void ChangedJsonIsReadAgain()
    {
        MakeWorld();
        ItemStack[] all = stacks.ToArray();
        InstallAll();
        Pages(all);
        // In place, as a mod does it.
        ((JArray)creatures[0].Attributes!.Token!["harvestableDrops"]!).Add(JObject.Parse("{\"type\":\"item\",\"code\":\"game:stone\"}"));
        creatures[1].Attributes!.Token!["creatureDiet"]!["foodTags"]![0] = "grain";
        List<List<string>> after = Pages(all);
        Assert.Contains("item-creature-pig", string.Join("\n", after[5]));
        Assert.Contains("item-creature-wolf", string.Join("\n", after[2]));
        Assert.DoesNotContain("item-creature-wolf", string.Join("\n", after[4]));
        harmony.UnpatchAll("evenbetterhandbook");
        Patches.OnUnpatched();
        Assert.Equal(Pages(all), after);
    }

    /// <summary>A mod's own idea of what is eaten.</summary>
    private static void EverythingIsEaten(ref bool __result) => __result = true;

    [Fact]
    public void AnotherModsPatchOnTheDietIsAsked()
    {
        MakeWorld();
        ItemStack[] all = stacks.ToArray();
        InstallAll();
        Pages(all);
        var foreign = new Harmony("ebh-tests-creatures");
        try
        {
            foreign.Patch(AccessTools.Method(typeof(CreatureDiet), nameof(CreatureDiet.Matches), [typeof(ItemStack), typeof(bool), typeof(float)]),
                postfix: new HarmonyMethod(typeof(PageCreaturesTests), nameof(EverythingIsEaten)));
            Assert.Contains("item-creature-wolf", string.Join("\n", Build(all[5], all)));
        }
        finally
        {
            foreign.UnpatchAll("ebh-tests-creatures");
        }
        Assert.DoesNotContain("item-creature-wolf", string.Join("\n", Build(all[5], all)));
    }

    [Fact]
    public void WhatTheItemIsIsAskedAgainAtTheNextPage()
    {
        MakeWorld();
        ItemStack[] all = stacks.ToArray();
        InstallAll();
        Assert.DoesNotContain("item-creature-wolf", string.Join("\n", Build(all[5], all)));
        all[5].Collectible.NutritionProps = Food(EnumFoodCategory.Protein);
        Assert.Contains("item-creature-wolf", string.Join("\n", Build(all[5], all)));
    }

    /// <summary>As many creature types as a large mod list has.</summary>
    [BenchmarkTheory]
    [InlineData(1051)]
    public void Creatures(int count)
    {
        MakeWorld();
        for (int i = creatures.Count; i < count; i++)
        {
            Creature("game:creature-" + i, "{\"harvestableDrops\":[" + string.Join(",", Enumerable.Repeat("{\"type\":\"item\",\"code\":\"game:hide\",\"quantity\":{\"avg\":2,\"var\":1}}", 4))
                + "],\"creatureDiet\":{\"foodCategories\":[\"Grain\"],\"foodTags\":[\"lure\"],\"skipFoodTags\":[\"poison\"]}}");
        }
        ItemStack[] all = stacks.ToArray();
        double Time()
        {
            long started = Stopwatch.GetTimestamp();
            Build(all[5], all);
            return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        string Several() => string.Join(", ", Enumerable.Range(0, 6).Select(_ => Time().ToString("0.0")));
        output.WriteLine("B: a page as the game builds it: " + Several() + " ms");
        InstallAll();
        output.WriteLine("B: with the creatures' JSON kept: " + Several() + " ms");
    }
}
