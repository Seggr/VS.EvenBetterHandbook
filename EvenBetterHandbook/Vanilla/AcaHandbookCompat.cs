using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// A Culinary Artillery (ACA, Harmony id <see cref="HarmonyId"/>) as its <c>onCreatePagesAsync</c> postfix
/// (<c>ACulinaryArtillery.HandbookCreatePagesPatch.Postfix</c>) uses the meal recipe ingredient ObjectCache (TODO-0025): it adds a page per
/// mixing recipe without <c>CooksInto</c>, and for those mixing recipes, then for every cooking recipe, then for every pie recipe of
/// <c>BlockPie.GetHandbookRecipes</c>, it calls its own <c>HandbookInfoExtensions.CreateCachedMealRecipeStacks(capi, recipe)</c>: unless
/// <c>handbookallstacks</c> is missing or empty or the recipe has no ingredients, that is
/// <c>lock (capi.ObjectCache) ObjectCacheUtil.GetOrCreate(capi, "valstacksbying-" + recipe.Code, ...)</c> with vanilla's matching body,
/// except that each ingredient is resolved by ACA's reverse patch of the original <c>CookingRecipeIngredient.Resolve</c>
/// (<c>CookingRecipeIngredientPatcher.Resolve</c>, which skips other mods' patches on <c>Resolve</c>). Its value type is vanilla's
/// <c>Dictionary&lt;CookingRecipeIngredient, HashSet&lt;ItemStack&gt;&gt;</c>.
/// <para>
/// <see cref="Detect"/> checks that shape (the members exist with these signatures, and the IL of the postfix, the cache method and its
/// factory calls what is described) so the recipe stage can make the entries ACA would make (same keys, same sequence, first one wins,
/// same resolve and matching calls) before the foreign pass, and ACA's <c>GetOrCreate</c> finds them. Any difference: no pre-fill
/// (logged once, Notification; ACA then matches them itself as before). Reflection only; never throws.
/// </para>
/// </summary>
internal sealed class AcaHandbookCompat
{
    /// <summary>ACA's Harmony id.</summary>
    public const string HarmonyId = "com.jakecool19.efrecipes.cookingoverhaul";

    private const string PostfixType = "ACulinaryArtillery.HandbookCreatePagesPatch";
    private const string PatcherType = "ACulinaryArtillery.CookingRecipeIngredientPatcher";
    private const string ExtensionsType = "ACulinaryArtillery.Util.HandbookInfoExtensions";
    private const string ApiAdditionsType = "Vintagestory.GameContent.ApiAdditions";
    private const string ResolveSource = "handbook meal recipes";

    private static readonly object Gate = new();
    private static MethodInfo? checkedPostfix;
    private static AcaHandbookCompat? checkedResult;
    private static string? checkedReason;

    private readonly System.Func<ICoreAPI, List<CookingRecipe>?> mixingRecipes;

    private AcaHandbookCompat(Assembly assembly, Action<CookingRecipeIngredient, IWorldAccessor, string> resolve,
        System.Func<ICoreAPI, List<CookingRecipe>?> mixingRecipes)
    {
        Assembly = assembly;
        Resolve = resolve;
        this.mixingRecipes = mixingRecipes;
    }

    /// <summary>ACA's assembly (its code identity enters the pre-fill's matching key).</summary>
    public Assembly Assembly { get; }

    /// <summary>ACA's reverse patch of the original <c>CookingRecipeIngredient.Resolve</c> (what its cache factory calls).</summary>
    public Action<CookingRecipeIngredient, IWorldAccessor, string> Resolve { get; }

    /// <summary>The source text ACA passes to <see cref="Resolve"/>.</summary>
    public static string ResolveSourceText => ResolveSource;

    /// <summary>
    /// The recipes ACA's postfix makes ObjectCache entries for that EvenBetterHandbook may pre-fill, in its order: the mixing recipes without
    /// <c>CooksInto</c>, then every cooking recipe (the pie recipes come from vanilla's <c>handbookpierecipes</c> codes, which the recipe stage
    /// fills already). Main thread. Throws what ACA's registry access throws.
    /// </summary>
    public List<CookingRecipe> Sequence(ICoreClientAPI capi)
    {
        var list = new List<CookingRecipe>();
        foreach (CookingRecipe recipe in mixingRecipes(capi) ?? new List<CookingRecipe>())
        {
            if (recipe is not null && recipe.CooksInto == null)
            {
                list.Add(recipe);
            }
        }
        foreach (CookingRecipe recipe in capi.GetCookingRecipes() ?? new List<CookingRecipe>())
        {
            if (recipe is not null)
            {
                list.Add(recipe);
            }
        }
        return list;
    }

    /// <summary>
    /// ACA as described above, or null: ACA's postfix is not on <c>onCreatePagesAsync</c> (<paramref name="reason"/> null), or its shape
    /// differs from the expected one (<paramref name="reason"/> says what). The shape check runs once per postfix method. Any thread.
    /// </summary>
    public static AcaHandbookCompat? Detect(out string? reason)
    {
        reason = null;
        try
        {
            if (VanillaHandbook.CreatePagesMethod is not { } createPages || Harmony.GetPatchInfo(createPages) is not { } info)
            {
                return null;
            }
            Patch? postfix = info.Postfixes.FirstOrDefault(p => p?.PatchMethod?.DeclaringType?.FullName == PostfixType);
            if (postfix?.PatchMethod is not { } method)
            {
                return null;
            }
            lock (Gate)
            {
                if (!ReferenceEquals(checkedPostfix, method))
                {
                    checkedResult = Check(method, postfix.owner, out checkedReason);
                    checkedPostfix = method;
                }
                reason = checkedReason;
                return checkedResult;
            }
        }
        catch (Exception ex)
        {
            reason = "the check failed: " + ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    private static AcaHandbookCompat? Check(MethodInfo postfix, string? owner, out string? reason)
    {
        if (!string.Equals(owner, HarmonyId, StringComparison.Ordinal))
        {
            reason = "its postfix is registered under the Harmony id " + owner + ", not " + HarmonyId;
            return null;
        }
        Assembly assembly = postfix.DeclaringType!.Assembly;
        Type? patcher = assembly.GetType(PatcherType);
        Type? extensions = assembly.GetType(ExtensionsType);
        Type? additions = assembly.GetType(ApiAdditionsType);
        MethodInfo? resolve = patcher?.GetMethod("Resolve", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(object), typeof(IWorldAccessor), typeof(string) }, null);
        MethodInfo? cache = extensions?.GetMethod("CreateCachedMealRecipeStacks", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(ICoreClientAPI), typeof(CookingRecipe) }, null);
        MethodInfo? mixing = additions?.GetMethod("GetMixingRecipes", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(ICoreAPI) }, null);
        if (resolve is null || resolve.ReturnType != typeof(void))
        {
            reason = PatcherType + ".Resolve(object, IWorldAccessor, string) was not found";
            return null;
        }
        if (cache is null || extensions is null)
        {
            reason = ExtensionsType + ".CreateCachedMealRecipeStacks(ICoreClientAPI, CookingRecipe) was not found";
            return null;
        }
        if (mixing is null || mixing.ReturnType != typeof(List<CookingRecipe>))
        {
            reason = ApiAdditionsType + ".GetMixingRecipes(ICoreAPI) returning List<CookingRecipe> was not found";
            return null;
        }
        // The postfix: mixing recipes, cooking recipes, pie recipes, three calls of ACA's cache method (nothing else of ours it touches).
        List<KeyValuePair<OpCode, object>> body = Body(postfix);
        if (CallCount(body, mixing) != 1 || CallCount(body, cache) != 3 || !Calls(body, typeof(ApiAdditions), nameof(ApiAdditions.GetCookingRecipes))
            || !Calls(body, typeof(BlockPie), nameof(BlockPie.GetHandbookRecipes)) || !ReadsField(body, typeof(CookingRecipe), nameof(CookingRecipe.CooksInto)))
        {
            reason = "its onCreatePagesAsync postfix does not make the expected calls";
            return null;
        }
        // The cache method: GetOrCreate("valstacksbying-" + code) of vanilla's value type over handbookallstacks.
        List<KeyValuePair<OpCode, object>> cacheBody = Body(cache);
        bool getOrCreate = cacheBody.Any(i => i.Value is MethodInfo m && m.Name == nameof(Vintagestory.API.Util.ObjectCacheUtil.GetOrCreate)
            && m.DeclaringType == typeof(Vintagestory.API.Util.ObjectCacheUtil)
            && m.ReturnType == typeof(Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>));
        if (!getOrCreate || !Loads(cacheBody, VanillaHandbook.ValstacksKeyPrefix) || !Loads(cacheBody, VanillaHandbook.AllStacksKey))
        {
            reason = "its CreateCachedMealRecipeStacks does not GetOrCreate \"" + VanillaHandbook.ValstacksKeyPrefix + "<code>\" of vanilla's value type";
            return null;
        }
        // The factory (a compiler-made method of the extensions class): ACA's Resolve, then vanilla's matching body.
        bool factory = false;
        foreach (MethodInfo candidate in Methods(extensions))
        {
            List<KeyValuePair<OpCode, object>> code = Body(candidate);
            if (Loads(code, ResolveSource) && CallCount(code, resolve) == 1
                && Calls(code, typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.GetMatchingStack))
                && Calls(code, typeof(ItemStack), nameof(ItemStack.Clone))
                && Calls(code, typeof(BlockLiquidContainerBase), nameof(BlockLiquidContainerBase.GetContainableProps))
                && Calls(code, typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.Clone))
                && ReadsField(code, typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.MinQuantity))
                && ReadsField(code, typeof(CookingRecipeIngredient), nameof(CookingRecipeIngredient.PortionSizeLitres)))
            {
                factory = true;
                break;
            }
        }
        if (!factory)
        {
            reason = "its ingredient matching (the GetOrCreate factory) does not make the expected calls";
            return null;
        }
        Action<CookingRecipeIngredient, IWorldAccessor, string> resolveDelegate;
        System.Func<ICoreAPI, List<CookingRecipe>?> mixingDelegate;
        try
        {
            var raw = (Action<object, IWorldAccessor, string>)Delegate.CreateDelegate(typeof(Action<object, IWorldAccessor, string>), resolve);
            resolveDelegate = (ingredient, world, source) => raw(ingredient, world, source);
            mixingDelegate = (System.Func<ICoreAPI, List<CookingRecipe>?>)Delegate.CreateDelegate(typeof(System.Func<ICoreAPI, List<CookingRecipe>?>), mixing);
        }
        catch (Exception ex)
        {
            reason = "its methods could not be bound: " + ex.Message;
            return null;
        }
        reason = null;
        return new AcaHandbookCompat(assembly, resolveDelegate, mixingDelegate);
    }

    /// <summary>The methods of <paramref name="type"/> and its nested (compiler-made) types.</summary>
    private static IEnumerable<MethodInfo> Methods(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (MethodInfo method in type.GetMethods(all))
        {
            yield return method;
        }
        foreach (Type nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            foreach (MethodInfo method in Methods(nested))
            {
                yield return method;
            }
        }
    }

    private static List<KeyValuePair<OpCode, object>> Body(MethodBase method)
    {
        try
        {
            return PatchProcessor.ReadMethodBody(method).ToList();
        }
        catch (Exception)
        {
            return new List<KeyValuePair<OpCode, object>>();
        }
    }

    private static int CallCount(List<KeyValuePair<OpCode, object>> body, MethodInfo target)
        => body.Count(i => i.Value is MethodInfo m && (m == target || (m.IsGenericMethod && m.GetGenericMethodDefinition() == target)));

    private static bool Calls(List<KeyValuePair<OpCode, object>> body, Type declaring, string name)
        => body.Any(i => i.Value is MethodInfo m && m.Name == name && m.DeclaringType == declaring);

    private static bool ReadsField(List<KeyValuePair<OpCode, object>> body, Type declaring, string name)
        => body.Any(i => (i.Key == OpCodes.Ldfld || i.Key == OpCodes.Ldflda) && i.Value is FieldInfo f && f.Name == name && f.DeclaringType == declaring);

    private static bool Loads(List<KeyValuePair<OpCode, object>> body, string text)
        => body.Any(i => i.Key == OpCodes.Ldstr && i.Value is string s && s == text);
}
