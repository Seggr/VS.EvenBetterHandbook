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

namespace AttributeRenderingLibrary
{
    /// <summary>Gives a shape and textures only.</summary>
    public interface IShapeTexturesFromAttributes
    {
    }

    /// <summary>Gives the properties the facts come from.</summary>
    public interface IPropertiesSupplier
    {
    }
}

namespace AttributeRenderingLibrary.HarmonyPatches.Properties
{
    internal static class CollectibleObject_GetGrindingProperties_Patch
    {
        public static void Postfix()
        {
        }
    }
}

namespace Pisciculture
{
    /// <summary>Overrides what the mod's class of this name does.</summary>
    public class ItemPiscicultureCreature : Item
    {
        protected override CollectibleBehavior GetBehavior(CollectibleBehavior[] fromList, System.Type type, bool withInheritance)
            => base.GetBehavior(fromList, type, withInheritance);
    }

    /// <inheritdoc cref="ItemPiscicultureCreature"/>
    public class ItemPiscicultureFemale : Item
    {
        protected override CollectibleBehavior GetBehavior(CollectibleBehavior[] fromList, System.Type type, bool withInheritance)
            => base.GetBehavior(fromList, type, withInheritance);
    }

    /// <summary>A class of the mod nobody read.</summary>
    public class ItemPiscicultureNew : Item
    {
        protected override CollectibleBehavior GetBehavior(CollectibleBehavior[] fromList, System.Type type, bool withInheritance)
            => base.GetBehavior(fromList, type, withInheritance);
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
