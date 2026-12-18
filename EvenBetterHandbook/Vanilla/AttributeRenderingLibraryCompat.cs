using System;
using System.Collections.Generic;
using System.Reflection;
using EvenBetterHandbook.Core;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Built-in compatibility with Attribute Rendering Library (mod id <c>attributerenderinglibrary</c>, no compile-time dependency). Its
/// collectible behaviour implements <c>AttributeRenderingLibrary.IHandbookARL.ExcludeFromHandbookSearch(ItemStack)</c>, which its Harmony
/// prefix on vanilla's <c>GuiDialogHandbook.FilterItems</c> uses to leave item pages out of the handbook list. That prefix never runs
/// under EvenBetterHandbook (the vanilla window is bypassed); this binds the interface by reflection instead, and the item pages it
/// excludes are hidden from EvenBetterHandbook's lists, searched or browsed, like ARL's own filter did
/// (<see cref="Search.HandbookEntry.ExcludedFromSearch"/>). Bound once per
/// session (Notification when active); a failure of ARL's method is logged once and counts as "not excluded". Main thread.
/// </summary>
internal sealed class AttributeRenderingLibraryCompat
{
    public const string ModId = "attributerenderinglibrary";
    public const string InterfaceName = "AttributeRenderingLibrary.IHandbookARL";
    public const string MethodName = "ExcludeFromHandbookSearch";

    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly MethodInfo getInterface;
    private readonly MethodInfo exclude;
    private readonly Dictionary<CollectibleObject, object?> implementations = new(ReferenceEqualityComparer.Instance);

    private AttributeRenderingLibraryCompat(ILogger logger, HandbookOnceLog once, MethodInfo getInterface, MethodInfo exclude)
    {
        this.logger = logger;
        this.once = once;
        this.getInterface = getInterface;
        this.exclude = exclude;
    }

    /// <summary>The binding when ARL is loaded and its interface is found (logged), else null (silently when ARL is absent). Never throws.</summary>
    public static AttributeRenderingLibraryCompat? TryBind(ICoreClientAPI capi, ILogger logger, HandbookOnceLog once)
    {
        try
        {
            if (!capi.ModLoader.IsModEnabled(ModId))
            {
                return null;
            }
            Mod? mod = capi.ModLoader.GetMod(ModId);
            Type? type = null;
            if (mod?.Systems is { } systems)
            {
                foreach (ModSystem system in systems)
                {
                    type = system?.GetType().Assembly.GetType(InterfaceName, throwOnError: false);
                    if (type is not null)
                    {
                        break;
                    }
                }
            }
            MethodInfo? method = type?.GetMethod(MethodName, BindingFlags.Public | BindingFlags.Instance, new[] { typeof(ItemStack) });
            MethodInfo? generic = typeof(CollectibleObject).GetMethod(nameof(CollectibleObject.GetCollectibleInterface), BindingFlags.Public | BindingFlags.Instance,
                Type.EmptyTypes);
            if (type is null || method is null || method.ReturnType != typeof(bool) || generic is null || !generic.IsGenericMethodDefinition)
            {
                if (once.First("arl-missing"))
                {
                    logger.Notification("[EvenBetterHandbook] {0} is installed but {1}.{2}(ItemStack) was not found (another version?); its handbook search exclusions are not applied.",
                        mod?.Info?.Name ?? ModId, InterfaceName, MethodName);
                }
                return null;
            }
            if (once.First("arl-active"))
            {
                logger.Notification("[EvenBetterHandbook] {0} {1} is installed: its handbook search exclusions (IHandbookARL.ExcludeFromHandbookSearch) are applied to EvenBetterHandbook's search; its FilterItems patch on the vanilla window itself does not run (not an error).",
                    mod?.Info?.Name ?? ModId, mod?.Info?.Version ?? "");
            }
            return new AttributeRenderingLibraryCompat(logger, once, generic.MakeGenericMethod(type), method);
        }
        catch (Exception ex)
        {
            if (once.First("arl-failed"))
            {
                logger.Warning("[EvenBetterHandbook] binding Attribute Rendering Library's handbook search exclusions failed; they are not applied: {0}", ex.Message);
            }
            return null;
        }
    }

    /// <summary>Whether ARL excludes <paramref name="stack"/> from the handbook search. Never throws (false on a failure, logged once).</summary>
    public bool Excludes(ItemStack stack)
    {
        CollectibleObject? collectible = stack?.Collectible;
        if (collectible is null)
        {
            return false;
        }
        try
        {
            if (!implementations.TryGetValue(collectible, out object? implementation))
            {
                implementation = getInterface.Invoke(collectible, null);
                implementations[collectible] = implementation;
            }
            return implementation is not null && exclude.Invoke(implementation, new object[] { stack! }) is true;
        }
        catch (Exception ex)
        {
            if (once.First("arl-exclude-failed"))
            {
                logger.Warning("[EvenBetterHandbook] Attribute Rendering Library's ExcludeFromHandbookSearch failed for {0}; the page stays searchable (further failures are not logged): {1}",
                    collectible.Code, (ex as TargetInvocationException)?.InnerException ?? ex);
            }
            return false;
        }
    }

    /// <summary>Forgets the per-collectible lookups (a rebuild: behaviours may have changed).</summary>
    public void Reset() => implementations.Clear();
}
