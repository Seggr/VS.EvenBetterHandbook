using System;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// A stack's JSON attributes as the handbook's page builder sees them: AttributeRenderingLibrary (3.2.0) rewrites the builder so that
/// <c>ItemAttributes["x"]</c> may differ per variant; the same look-up is made here with its public helper. Main thread.
/// </summary>
internal sealed class PageAttributes
{
    private readonly System.Func<JsonObject, string, IItemStack?, JsonObject?>? redirect;

    public PageAttributes()
    {
        MethodInfo? method = AccessTools.TypeByName("AttributeRenderingLibrary.CollectibleAttributeExtensions") is { } type
            ? AccessTools.Method(type, "GetAttribute", new[] { typeof(JsonObject), typeof(string), typeof(IItemStack) })
            : null;
        redirect = method is { IsStatic: true } && method.ReturnType == typeof(JsonObject)
            ? method.CreateDelegate<System.Func<JsonObject, string, IItemStack?, JsonObject?>>()
            : null;
    }

    /// <summary>The attribute <paramref name="key"/> of <paramref name="stack"/>; null when it does not have it.</summary>
    public JsonObject? Get(ItemStack stack, string key)
    {
        if (stack.Collectible?.Attributes is not { } attributes)
        {
            return null;
        }
        JsonObject? value = redirect is null ? attributes[key] : redirect(attributes, key, stack);
        return value?.Exists == true ? value : null;
    }

    public bool IsTrue(ItemStack stack, string key) => Get(stack, key)?.AsBool() == true;
}
