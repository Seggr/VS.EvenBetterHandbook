using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Builder = Vintagestory.GameContent.CollectibleBehaviorHandbookTextAndExtraInfo;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// The part of <see cref="PageBuilderPatches"/> for the creatures (DES-0005 section 16). Every item page reads two pieces of JSON of every
/// creature type of the game into objects, to see whether it drops the item or eats it: with a thousand creature types that is most of a small
/// page. A transpiler makes the two sections call these instead, with the same outcome:
/// <list type="bullet">
/// <item><see cref="DropsOf"/> and <see cref="DietOf"/> keep the objects as long as the JSON says the same.</item>
/// <item><see cref="Eats"/> asks the item for its food category and tags once per page instead of once per creature.</item>
/// </list>
/// </summary>
internal static partial class PageBuilderPatches
{
    private const string ObtainedThrough = "addObtainedThroughInfo";
    private const string EatenBy = "addEatenByInfo";

    private static readonly MethodInfo? ReadDrops = GenericOf(nameof(JsonObject.AsArray), typeof(BlockDropItemStack), typeof(BlockDropItemStack[]), typeof(string));

    private static readonly MethodInfo? ReadDiet = GenericOf(nameof(JsonObject.AsObject), typeof(CreatureDiet), typeof(CreatureDiet));

    private static readonly MethodInfo? DietMatches = AccessTools.DeclaredMethod(typeof(CreatureDiet), nameof(CreatureDiet.Matches),
        new[] { typeof(ItemStack), typeof(bool), typeof(float) });

    /// <summary>What was made of a piece of JSON, and what it said then.</summary>
    private sealed record Parsed(JToken Copy, object? Value);

    private static readonly ConditionalWeakTable<JToken, Parsed> Drops = new();
    private static readonly ConditionalWeakTable<JToken, Parsed> Diets = new();

    private sealed record Food(ItemStack Stack, bool CheckCategory, EnumFoodCategory Category, string[]? Tags);

    private static Food? food;

    /// <summary>Whether the two sections use the quicker ways.</summary>
    public static bool CreaturesFed { get; private set; }

    private static void InstallCreatures(Harmony harmony)
    {
        int before = applied.Count;
        try
        {
            CreaturesFed = true;
            foreach (string name in new[] { ObtainedThrough, EatenBy })
            {
                Patch(harmony, AccessTools.DeclaredMethod(typeof(Builder), name) ?? throw new InvalidOperationException(name + " was not found"),
                    transpiler: Of(nameof(CreatureTranspiler)));
            }
        }
        catch (Exception ex)
        {
            logger?.Warning("Item pages: Patching the sections about creatures failed; they read every creature's JSON at every page, as without EvenBetterHandbook: {0}", ex);
            Unpatch(harmony, before);
            CreaturesFed = false;
        }
    }

    /// <summary>Replaces the calls in place, so that labels and blocks stay. Harmony runs it again whenever someone patches the method.</summary>
    private static IEnumerable<CodeInstruction> CreatureTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        List<CodeInstruction> code = instructions.ToList();
        bool Replace(MethodInfo? method, string with)
        {
            List<CodeInstruction> calls = code.Where(c => method is not null && c.operand is MethodInfo called && called == method).ToList();
            foreach (CodeInstruction call in calls)
            {
                call.opcode = OpCodes.Call;
                call.operand = Of(with);
            }
            return calls.Count == 1;
        }
        bool known;
        if (original.Name == EatenBy)
        {
            known = Replace(ReadDiet, nameof(DietOf)) & Replace(DietMatches, nameof(Eats));
            code.Insert(0, new CodeInstruction(OpCodes.Call, Of(nameof(EatenByStarts))));
        }
        else
        {
            known = Replace(ReadDrops, nameof(DropsOf));
        }
        if (!known)
        {
            CreaturesFed = false;
            if (once?.First("page-builder-creatures") == true)
            {
                logger?.Notification("Item pages: {0}.{1} is not the known one (another mod or another game version changed it); item pages may open slower.",
                    original.DeclaringType?.Name, original.Name);
            }
        }
        return code;
    }

    /// <summary>The drops a creature leaves when it is cut up. The builder looks their items up again at every page, in these same objects.</summary>
    private static BlockDropItemStack?[]? DropsOf(JsonObject json, BlockDropItemStack[]? none, string domain)
        => domain == "game" ? Read(Drops, json, () => json.AsArray(none, domain)) : json.AsArray(none, domain);

    /// <summary>What a creature eats.</summary>
    private static CreatureDiet? DietOf(JsonObject json, CreatureDiet? none) => Read(Diets, json, () => json.AsObject(none));

    private static T? Read<T>(ConditionalWeakTable<JToken, Parsed> known, JsonObject json, System.Func<T?> read) where T : class
    {
        if (json.Token is not { } token || switchedOff > 0 || Environment.CurrentManagedThreadId != thread)
        {
            return read();
        }
        if (known.TryGetValue(token, out Parsed? parsed) && JToken.DeepEquals(parsed.Copy, token))
        {
            return (T?)parsed.Value;
        }
        JToken copy = token.DeepClone();
        T? value = read();
        known.AddOrUpdate(token, new Parsed(copy, value));
        return value;
    }

    /// <summary>"Eaten by" starts: what the item was may have changed since the last page.</summary>
    private static void EatenByStarts()
    {
        if (Environment.CurrentManagedThreadId == thread)
        {
            food = null;
        }
    }

    /// <summary>The game's <c>CreatureDiet.Matches</c> (VS 1.22.7), whose questions to the item do not depend on the creature.</summary>
    private static bool Eats(CreatureDiet diet, ItemStack stack, bool checkCategory, float minWeight)
    {
        if (switchedOff > 0 || Environment.CurrentManagedThreadId != thread || DietMatches is null || PagePatchInfo.Of(DietMatches) is not null)
        {
            return diet.Matches(stack, checkCategory, minWeight);
        }
        if (food is not { } known || !ReferenceEquals(known.Stack, stack) || known.CheckCategory != checkCategory)
        {
            EnumFoodCategory category = checkCategory ? stack.Collectible.GetNutritionProperties(null, stack, null)?.FoodCategory ?? EnumFoodCategory.NoNutrition
                : EnumFoodCategory.NoNutrition;
            string[]? tags = (stack.Collectible.GetCollectibleInterface<ICreatureDietFoodTags>()?.GetFoodTags(stack)
                ?? stack.Collectible.Attributes?["foodTags"].AsArray<string>())!;
            food = known = new Food(stack, checkCategory, category, tags);
        }
        return diet.Matches(known.Category, known.Tags, minWeight);
    }

    private static MethodInfo? GenericOf(string name, Type of, params Type[] parameters)
        => AccessTools.GetDeclaredMethods(typeof(JsonObject)).Where(m => m.Name == name && m.IsGenericMethodDefinition).Select(m => m.MakeGenericMethod(of))
            .FirstOrDefault(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters));
}
