using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Reflection access to the vanilla survival handbook (VS 1.22.7 <c>ModSystemSurvivalHandbook</c>) that EvenBetterHandbook replaces:
/// its private LevelFinalize handler (unsubscribed), the private <c>dialog</c> field (gets the compat stand-in), the protected helpers
/// EvenBetterHandbook calls itself (<c>SetupBehaviorAndGetItemStacks</c>, <c>CreateCachedMealRecipeStacks</c>), the internal
/// <c>TriggerOnInitCustomPages</c>, the private page list builder <c>onCreatePagesAsync</c> (re-routed for other mods' patches) and
/// the private hotkey handler (only to restore vanilla after a failed start). Plus vanilla's page code / handbook attribute rules for
/// stacks. Members are resolved once; <see cref="MissingMember"/> names the first required one that was not found.
/// </summary>
internal static class VanillaHandbook
{
    /// <summary>The ObjectCache key of every stack the handbook shows.</summary>
    public const string AllStacksKey = "handbookallstacks";

    /// <summary>The ObjectCache key of the pie recipes the handbook shows.</summary>
    public const string PieRecipesKey = "handbookpierecipes";

    /// <summary>
    /// The ObjectCache key prefix of a meal / pie recipe's matched ingredient stacks (vanilla <c>CreateCachedMealRecipeStacks</c>:
    /// <c>"valstacksbying-" + recipe.Code</c>, a <c>Dictionary&lt;CookingRecipeIngredient, HashSet&lt;ItemStack&gt;&gt;</c>).
    /// </summary>
    public const string ValstacksKeyPrefix = "valstacksbying-";

    /// <summary>The config asset folder of the text pages.</summary>
    public const string TextPagesPath = "config/handbook";

    public static readonly FieldInfo? DialogField = AccessTools.Field(typeof(ModSystemSurvivalHandbook), "dialog");
    public static readonly MethodInfo? LevelFinalizeMethod = AccessTools.Method(typeof(ModSystemSurvivalHandbook), "Event_LevelFinalize");
    public static readonly MethodInfo? SetupStacksMethod = AccessTools.Method(typeof(ModSystemSurvivalHandbook), "SetupBehaviorAndGetItemStacks");
    public static readonly MethodInfo? CacheMealStacksMethod = AccessTools.Method(typeof(ModSystemSurvivalHandbook), "CreateCachedMealRecipeStacks",
        new[] { typeof(CookingRecipe) });
    public static readonly MethodInfo? TriggerCustomPagesMethod = AccessTools.Method(typeof(ModSystemSurvivalHandbook), "TriggerOnInitCustomPages",
        new[] { typeof(List<GuiHandbookPage>) });
    public static readonly MethodInfo? CreatePagesMethod = AccessTools.Method(typeof(ModSystemSurvivalHandbook), "onCreatePagesAsync");
    public static readonly MethodInfo? HotkeyMethod = AccessTools.Method(typeof(ModSystemSurvivalHandbook), "OnSurvivalHandbookHotkey");

    /// <summary>Vanilla's internal <c>CookingRecipeIngredient.Resolve(IWorldAccessor, string)</c>, or null when not found.</summary>
    public static readonly MethodInfo? IngredientResolveMethod = AccessTools.Method(typeof(CookingRecipeIngredient), "Resolve",
        new[] { typeof(IWorldAccessor), typeof(string) });

    /// <summary>A delegate of <see cref="IngredientResolveMethod"/> (patches on it still run), or null when not found.</summary>
    public static readonly Action<CookingRecipeIngredient, IWorldAccessor, string>? ResolveIngredient = IngredientResolveMethod is { } resolve
        ? (Action<CookingRecipeIngredient, IWorldAccessor, string>?)Delegate.CreateDelegate(typeof(Action<CookingRecipeIngredient, IWorldAccessor, string>), resolve, throwOnBindFailure: false)
        : null;

    /// <summary>
    /// The dialog's page list (<c>GuiDialogHandbook.allHandbookPages</c>, internal to the game assembly, so by reflection). Optional:
    /// without it the stand-in's lists stay empty.
    /// </summary>
    public static readonly FieldInfo? AllPagesField = AccessTools.Field(typeof(GuiDialogHandbook), "allHandbookPages");

    /// <summary>The first required member that was not found (EvenBetterHandbook then leaves vanilla alone), or null.</summary>
    public static string? MissingMember()
        => DialogField is null ? "ModSystemSurvivalHandbook.dialog"
            : LevelFinalizeMethod is null ? "ModSystemSurvivalHandbook.Event_LevelFinalize"
            : SetupStacksMethod is null ? "ModSystemSurvivalHandbook.SetupBehaviorAndGetItemStacks"
            : CacheMealStacksMethod is null ? "ModSystemSurvivalHandbook.CreateCachedMealRecipeStacks"
            : TriggerCustomPagesMethod is null ? "ModSystemSurvivalHandbook.TriggerOnInitCustomPages"
            : HotkeyMethod is null ? "ModSystemSurvivalHandbook.OnSurvivalHandbookHotkey"
            : null;

    /// <summary>Vanilla's LevelFinalize handler bound to <paramref name="system"/> (equal to the delegate vanilla subscribed).</summary>
    public static Action LevelFinalizeHandler(ModSystemSurvivalHandbook system)
        => (Action)Delegate.CreateDelegate(typeof(Action), system, LevelFinalizeMethod!);

    /// <summary>Vanilla's hotkey handler bound to <paramref name="system"/> (to restore vanilla after a failed start).</summary>
    public static ActionConsumable<KeyCombination> HotkeyHandler(ModSystemSurvivalHandbook system)
        => (ActionConsumable<KeyCombination>)Delegate.CreateDelegate(typeof(ActionConsumable<KeyCombination>), system, HotkeyMethod!);

    /// <summary>
    /// Vanilla's <c>SetupBehaviorAndGetItemStacks</c>: attaches the handbook behaviour to every collectible that lacks it (item pages
    /// and other mods' patches need it) and returns every handbook stack. Main thread.
    /// </summary>
    public static List<ItemStack> SetupBehaviorAndGetItemStacks(ModSystemSurvivalHandbook system)
        => Invoke<List<ItemStack>>(SetupStacksMethod!, system) ?? new List<ItemStack>();

    /// <summary>Vanilla's <c>CreateCachedMealRecipeStacks</c> (fills the meal page's ingredient cache). Main thread here.</summary>
    public static void CreateCachedMealRecipeStacks(ModSystemSurvivalHandbook system, CookingRecipe recipe)
        => Invoke<object>(CacheMealStacksMethod!, system, recipe);

    /// <summary>Raises vanilla's <c>OnInitCustomPages</c> (tutorials, other mods' pages add themselves to <paramref name="pages"/>).</summary>
    public static void TriggerOnInitCustomPages(ModSystemSurvivalHandbook system, List<GuiHandbookPage> pages)
        => Invoke<object>(TriggerCustomPagesMethod!, system, pages);

    /// <summary>The game's handbook dialog field value (EvenBetterHandbook's stand-in once installed).</summary>
    public static GuiDialogHandbook? Dialog(ModSystemSurvivalHandbook system) => DialogField?.GetValue(system) as GuiDialogHandbook;

    /// <summary>The page list object of <paramref name="dialog"/> (<see cref="AllPagesField"/>), or null.</summary>
    public static List<GuiHandbookPage>? AllPages(GuiDialogHandbook dialog) => AllPagesField?.GetValue(dialog) as List<GuiHandbookPage>;

    /// <summary>Sets the private <c>dialog</c> field.</summary>
    public static void SetDialog(ModSystemSurvivalHandbook system, GuiDialogHandbook? dialog) => DialogField!.SetValue(system, dialog);

    /// <summary>Every stack the handbook shows (ObjectCache), or null before it was built.</summary>
    public static ItemStack[]? AllStacks(ICoreClientAPI capi) => ObjectCacheUtil.TryGet<ItemStack[]>(capi, AllStacksKey);

    /// <summary>The page code vanilla's item page uses for a stack.</summary>
    public static string PageCodeForStack(ItemStack stack) => GuiHandbookItemStackPage.PageCodeForStack(stack);

    /// <summary>
    /// The page code to open for a stack (vanilla <c>OnSurvivalHandbookHotkey</c>): the collectible's
    /// <see cref="IHandBookPageCodeProvider"/>, else <see cref="PageCodeForStack"/>.
    /// </summary>
    public static string PageCodeToOpen(ICoreClientAPI capi, ItemStack stack)
        => (capi.World is { } world
                ? stack.Collectible.GetCollectibleInterface<IHandBookPageCodeProvider>()?.HandbookPageCodeForStack(world, stack)
                : null)
            ?? PageCodeForStack(stack);

    /// <summary>Vanilla's item page <c>isDuplicate</c> from <c>attributes.handbook.isDuplicate</c>.</summary>
    public static bool IsDuplicate(ItemStack stack)
    {
        JsonObject? handbook = stack.Collectible?.Attributes?["handbook"];
        return handbook is not null && handbook.Exists && handbook["isDuplicate"].AsBool(false);
    }

    /// <summary>Vanilla's item page <c>searchWeightOffset</c> from <c>attributes.handbook.searchWeightOffset</c> (default 0).</summary>
    public static float SearchWeightOffset(ItemStack stack)
    {
        JsonObject? handbook = stack.Collectible?.Attributes?["handbook"];
        return handbook is not null && handbook.Exists ? handbook["searchWeightOffset"].AsFloat(0f) : 0f;
    }

    /// <summary>The creative inventory tabs of a collectible (its tab list and its tab-specific stack lists), distinct, in order.</summary>
    public static IReadOnlyList<string> CreativeTabs(CollectibleObject? collectible)
    {
        if (collectible is null)
        {
            return Array.Empty<string>();
        }
        List<string>? tabs = null;
        void Add(string? tab)
        {
            if (string.IsNullOrEmpty(tab))
            {
                return;
            }
            tabs ??= new List<string>();
            if (!tabs.Contains(tab))
            {
                tabs.Add(tab);
            }
        }
        if (collectible.CreativeInventoryTabs is { } list)
        {
            foreach (string tab in list)
            {
                Add(tab);
            }
        }
        if (collectible.CreativeInventoryStacks is { } lists)
        {
            foreach (CreativeTabAndStackList entry in lists)
            {
                if (entry?.Tabs is { } stackTabs)
                {
                    foreach (string tab in stackTabs)
                    {
                        Add(tab);
                    }
                }
            }
        }
        return (IReadOnlyList<string>?)tabs ?? Array.Empty<string>();
    }

    /// <summary>Invokes <paramref name="method"/>, unwrapping the reflection wrapper so callers see the original exception.</summary>
    private static T? Invoke<T>(MethodInfo method, object target, params object?[] args) where T : class
    {
        try
        {
            return method.Invoke(target, args) as T;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
