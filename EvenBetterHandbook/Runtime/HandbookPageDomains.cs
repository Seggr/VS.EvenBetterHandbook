using System;
using System.Collections.Generic;
using System.Linq;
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
/// <item>A page of a type from a mod's assembly that does NOT derive from <c>GuiHandbookItemStackPage</c> (other mods' custom pages,
/// e.g. pages a mod's <c>onCreatePagesAsync</c> postfix adds): that mod's id. Checked FIRST so a mod's own page is credited to the mod
/// that made it, not to whatever its page code names. The game's assemblies (API, lib, essentials, survival, creative) and
/// EvenBetterHandbook never count here, so vanilla's own page types (the text page, the meal / pie recipe page, the command page) and
/// EvenBetterHandbook's stand-ins always fall through to the rules below.</item>
/// <item>A page showing a stack (vanilla's item page, its stand-in, and every <c>GuiHandbookItemStackPage</c> subclass, a mod's
/// included): the collectible code's domain. For item stack pages the item's own mod wins over the mod whose assembly holds the page
/// type, so a library mod's item page subclass does not pull every mod's items into the library's category.</item>
/// <item>A <c>GuiHandbookItemStackPage</c> subclass from a mod's assembly that shows no stack: that mod's id.</item>
/// <item>A text page loaded from a <c>config/handbook</c> asset: the asset's domain (<see cref="RememberAsset"/>).</item>
/// <item>A meal / pie recipe page: the recipe code's domain when it names one (<c>domain:code</c>), else the domain of its
/// <c>CooksInto</c> stack, else <c>game</c> (cooking recipes carry no domain of their own; known gap: a mod's meal and pie recipes
/// usually count as <c>game</c>).</item>
/// <item>A command page: <c>game</c>.</item>
/// <item>The page code's domain (<see cref="HandbookModCategories.DomainFromPageCode(string?, Func{string, bool}?)"/>, matched against
/// the installed mod ids, e.g. <c>item-mymod:thing</c>).</item>
/// <item>Else <c>game</c>.</item>
/// </list>
/// Thread-safe after construction (the mod assembly map and the known domains are made once, on the main thread, in the constructor).
/// </summary>
internal sealed class HandbookPageDomains
{
    /// <summary>The simple names of the game's own assemblies: never a mod's page types.</summary>
    private static readonly string[] GameAssemblyNames =
        { "VintagestoryAPI", "VintagestoryLib", "Vintagestory", "VSEssentials", "VSSurvivalMod", "VSCreativeMod" };

    private readonly ConditionalWeakTable<GuiHandbookPage, string> assetDomains = new();
    private readonly Dictionary<Assembly, string> modByAssembly = new();
    private readonly HashSet<string> knownDomains = new(HandbookModCategories.VanillaDomains, StringComparer.OrdinalIgnoreCase);

    public HandbookPageDomains(ICoreClientAPI capi, ILogger logger)
    {
        try
        {
            var excluded = new HashSet<Assembly>
            {
                typeof(HandbookPageDomains).Assembly,
                typeof(GuiHandbookPage).Assembly,
                typeof(ICoreAPI).Assembly,
            };
            foreach (Mod mod in capi.ModLoader.Mods)
            {
                string? id = mod?.Info?.ModID;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }
                knownDomains.Add(id);
                if (HandbookModCategories.IsVanillaDomain(id) || mod!.Systems is null)
                {
                    continue;
                }
                foreach (ModSystem system in mod.Systems)
                {
                    Assembly? assembly = system?.GetType().Assembly;
                    if (assembly is not null && !excluded.Contains(assembly) && !IsGameAssembly(assembly) && !modByAssembly.ContainsKey(assembly))
                    {
                        modByAssembly[assembly] = id;
                    }
                }
            }
            List<string> mapped = modByAssembly.Values.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.Ordinal).ToList();
            logger.Notification("[EvenBetterHandbook] mod categories: page types of {0} mod assemblies are credited to their mod: {1}",
                mapped.Count, mapped.Count == 0 ? "(none)" : string.Join(", ", mapped));
        }
        catch (Exception ex)
        {
            // Without the map other mods' custom page types fall back to their stack or page code (rules 2 and 7).
            logger.Warning("[EvenBetterHandbook] the mods' assemblies could not be listed; other mods' custom pages are attributed by stack or page code only: {0}", ex.Message);
        }
    }

    /// <summary>Whether <paramref name="assembly"/> is one of the game's own (<see cref="GameAssemblyNames"/>, ignoring case).</summary>
    private static bool IsGameAssembly(Assembly assembly)
    {
        string? name = assembly.GetName().Name;
        foreach (string game in GameAssemblyNames)
        {
            if (string.Equals(name, game, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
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
        string? modId = modByAssembly.TryGetValue(page.GetType().Assembly, out string? owner) ? owner : null;
        bool stackPage = page is GuiHandbookItemStackPage;
        if (modId is not null && !stackPage)
        {
            return modId;
        }
        if (stack?.Collectible?.Code?.Domain is { Length: > 0 } stackDomain)
        {
            return stackDomain;
        }
        if (modId is not null)
        {
            return modId;
        }
        if (assetDomains.TryGetValue(page, out string? assetDomain))
        {
            return assetDomain;
        }
        switch (page)
        {
            case GuiHandbookMealRecipePage meal:
                if (HandbookModCategories.DomainFromPageCode(meal.Recipe?.Code, knownDomains.Contains) is { } recipeDomain)
                {
                    return recipeDomain;
                }
                return meal.Recipe?.CooksInto?.Code?.Domain is { Length: > 0 } cooks ? cooks : HandbookModCategories.DefaultDomain;
            case GuiHandbookCommandPage:
                return HandbookModCategories.DefaultDomain;
        }
        return HandbookModCategories.DomainFromPageCode(page.PageCode, knownDomains.Contains) ?? HandbookModCategories.DefaultDomain;
    }
}
