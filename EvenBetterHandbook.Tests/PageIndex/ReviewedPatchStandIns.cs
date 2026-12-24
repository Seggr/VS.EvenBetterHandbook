using System.Collections.Generic;
using HarmonyLib;
using Vintagestory.API.Common;

// Stand-ins with the full names of patches of other mods that were reviewed (PagePatchReview, PageCodeReview).
namespace ACulinaryArtillery
{
    internal static class GetHandbookCreatedByPatch
    {
        /// <summary>The length of the stack list seen last; -1 when the fuels were not one.</summary>
        public static int Seen;

        public static void Postfix(ItemStack[] allStacks, List<ItemStack> fuels) => Seen = fuels.Count == 1 ? allStacks.Length : -1;
    }
}

namespace LTOCookingPlus
{
    internal static class HandbookGrindFix
    {
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => instructions;
    }
}

namespace CombatOverhaul.Integration
{
    internal static class CraftedArmorQuenchStatePatch
    {
        public static void Postfix()
        {
        }
    }
}

namespace VindheimNutrition
{
    internal static class WildcraftProcessing
    {
        public static void WholeMealPrefix()
        {
        }

        public static void SomethingNew()
        {
        }
    }

    internal static class MushroomProcessing
    {
        public static void Crafted()
        {
        }
    }
}

namespace VintageStoryFoodOverhaul.DietaryIntegration
{
    internal static class LegacyFoodRemainders
    {
        public static void CookingIngredientPrefix()
        {
        }
    }
}

namespace RusticCookery
{
    internal static class RoastHandbookPatch
    {
        public static void NutritionPrefix()
        {
        }
    }
}
