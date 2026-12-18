using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using EvenBetterHandbook.Search;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// The asset domain (the mod) of a handbook page, for <see cref="HandbookEntry.Domain"/> and the mod categories
/// (<see cref="HandbookModCategories"/>). First match wins:
/// <list type="number">
/// <item>A page showing a stack (vanilla's item page, its stand-in): the collectible code's domain.</item>
/// <item>A text page loaded from a <c>config/handbook</c> asset: the asset's domain (<see cref="RememberAsset"/>).</item>
/// <item>A meal / pie recipe page: the recipe code's domain when it names one (<c>domain:code</c>), else the domain of its
/// <c>CooksInto</c> stack, else <c>game</c> (cooking recipes carry no domain of their own).</item>
/// <item>A command page: <c>game</c>.</item>
/// <item>A page of a type from a mod's assembly (other mods' custom pages, e.g. pages a mod's <c>onCreatePagesAsync</c> postfix adds):
/// that mod's id. The game's own mods and EvenBetterHandbook do not count here.</item>
/// <item>The page code's domain (<see cref="HandbookModCategories.DomainFromPageCode"/>, e.g. <c>item-mymod:thing</c>).</item>
/// <item>Else <c>game</c>.</item>
/// </list>
/// Thread-safe after construction (the mod assembly map is made once, on the main thread, in the constructor).
/// </summary>
internal sealed class HandbookPageDomains
{
    private readonly ConditionalWeakTable<GuiHandbookPage, string> assetDomains = new();
    private readonly Dictionary<Assembly, string> modByAssembly = new();

    public HandbookPageDomains(ICoreClientAPI capi, ILogger logger)
    {
        try
        {
            Assembly own = typeof(HandbookPageDomains).Assembly;
            foreach (Mod mod in capi.ModLoader.Mods)
            {
                string? id = mod?.Info?.ModID;
                if (string.IsNullOrWhiteSpace(id) || HandbookModCategories.IsVanillaDomain(id) || mod!.Systems is null)
                {
                    continue;
                }
                foreach (ModSystem system in mod.Systems)
                {
                    Assembly? assembly = system?.GetType().Assembly;
                    if (assembly is not null && assembly != own && !modByAssembly.ContainsKey(assembly))
                    {
                        modByAssembly[assembly] = id;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // Without the map other mods' custom page types fall back to their page code (rule 6).
            logger.Warning("[EvenBetterHandbook] the mods' assemblies could not be listed; other mods' custom pages are attributed by page code only: {0}", ex.Message);
        }
    }

    /// <summary>Remembers the asset domain of a text page loaded from <paramref name="location"/>.</summary>
    public void RememberAsset(GuiHandbookPage page, AssetLocation? location)
    {
        if (page is not null && location?.Domain is { Length: > 0 } domain)
        {
            assetDomains.AddOrUpdate(page, domain);
        }
    }

    /// <summary>The domain of <paramref name="page"/> (rules above); <paramref name="stack"/> is the stack it shows, if any.</summary>
    public string Of(GuiHandbookPage page, ItemStack? stack)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (stack?.Collectible?.Code?.Domain is { Length: > 0 } stackDomain)
        {
            return stackDomain;
        }
        if (assetDomains.TryGetValue(page, out string? assetDomain))
        {
            return assetDomain;
        }
        switch (page)
        {
            case GuiHandbookMealRecipePage meal:
                if (HandbookModCategories.DomainFromPageCode(meal.Recipe?.Code) is { } recipeDomain)
                {
                    return recipeDomain;
                }
                return meal.Recipe?.CooksInto?.Code?.Domain is { Length: > 0 } cooks ? cooks : HandbookModCategories.DefaultDomain;
            case GuiHandbookCommandPage:
                return HandbookModCategories.DefaultDomain;
        }
        if (modByAssembly.TryGetValue(page.GetType().Assembly, out string? modId))
        {
            return modId;
        }
        return HandbookModCategories.DomainFromPageCode(page.PageCode) ?? HandbookModCategories.DefaultDomain;
    }
}
