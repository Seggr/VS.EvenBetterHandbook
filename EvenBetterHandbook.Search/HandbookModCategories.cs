using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.Search;

/// <summary>
/// The mod categories of the category filter (pure): one per installed mod that has handbook pages in the world, coded
/// <c>"mod:" + modid</c> (<see cref="Prefix"/>). Unlike an item category (<see cref="HandbookItemCategories"/>), a mod category keeps
/// ONLY the pages of that mod: every page kind (item pages, guides, recipe pages, other mods' custom pages) whose
/// <see cref="HandbookEntry.Domain"/> is the mod id. The vanilla domains (<see cref="IsVanillaDomain"/>) never get a category.
/// </summary>
public static class HandbookModCategories
{
    /// <summary>The code prefix of a mod category (<c>"mod:" + modid</c>).</summary>
    public const string Prefix = "mod:";

    /// <summary>The lang key of a mod category's label (<c>"Mod: {0}"</c>, {0} = the mod's name).</summary>
    public const string LabelLangKey = "evenbetterhandbook:category-mod";

    /// <summary>The domain of a page whose own domain is not known: vanilla's asset domain.</summary>
    public const string DefaultDomain = "game";

    /// <summary>
    /// The page domains that are the base game, never a mod category: <c>game</c> (vanilla's asset domain), and the mod ids of the
    /// game's own mods <c>survival</c>, <c>creative</c> and <c>essentials</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> VanillaDomains = new[] { "game", "survival", "creative", "essentials" };

    /// <summary>The mod category code of <paramref name="modId"/> (<c>"mod:" + modid</c>).</summary>
    public static string Code(string modId)
    {
        ArgumentNullException.ThrowIfNull(modId);
        return Prefix + modId;
    }

    /// <summary>Whether <paramref name="category"/> is a mod category code (<c>"mod:"</c> followed by a mod id; ordinal).</summary>
    public static bool IsModCategory(string? category) => TryParse(category, out _);

    /// <summary>
    /// The mod id of the mod category <paramref name="category"/> (<c>"mod:" + modid</c>, prefix ordinal, a non-blank id). False for
    /// null, an item category code or <c>"mod:"</c> alone.
    /// </summary>
    public static bool TryParse(string? category, out string modId)
    {
        if (category is not null && category.StartsWith(Prefix, StringComparison.Ordinal)
            && category.Substring(Prefix.Length) is { } id && !string.IsNullOrWhiteSpace(id))
        {
            modId = id;
            return true;
        }
        modId = "";
        return false;
    }

    /// <summary>Whether <paramref name="domain"/> is one of the <see cref="VanillaDomains"/> (ignoring case).</summary>
    public static bool IsVanillaDomain(string? domain)
    {
        if (string.IsNullOrEmpty(domain))
        {
            return false;
        }
        foreach (string vanilla in VanillaDomains)
        {
            if (string.Equals(domain, vanilla, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether <paramref name="entry"/> stays under the mod category of <paramref name="modId"/>: its <see cref="HandbookEntry.Domain"/>
    /// is the mod id (ignoring case, like asset domains). Every page kind is filtered.
    /// </summary>
    public static bool Keeps(HandbookEntry entry, string modId)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(modId);
        return modId.Length > 0 && string.Equals(entry.Domain, modId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The mods that have pages: the distinct (ignoring case, first spelling kept) non-blank, non-vanilla domains of the non-duplicate pages
    /// among <paramref name="entries"/> that are not hidden (<see cref="HandbookEntry.ExcludedFromSearch"/>), in first-seen order. <paramref name="exists"/> (optional) limits it to pages that exist now.
    /// </summary>
    public static List<string> Domains(IEnumerable<HandbookEntry> entries, Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var domains = new List<string>();
        foreach (HandbookEntry entry in entries)
        {
            if (entry is null || entry.IsDuplicate || entry.ExcludedFromSearch || string.IsNullOrWhiteSpace(entry.Domain) || IsVanillaDomain(entry.Domain)
                || (exists is not null && !exists(entry.Key)))
            {
                continue;
            }
            if (seen.Add(entry.Domain))
            {
                domains.Add(entry.Domain);
            }
        }
        return domains;
    }

    /// <summary>
    /// The mod categories with their labels: <c>("mod:" + id, label(name))</c> per distinct (ignoring case) non-blank, non-vanilla mod id,
    /// sorted by the mod's name with <paramref name="comparer"/> (default: current culture, ignoring case), ties by id (ordinal).
    /// <paramref name="modName"/> names a mod id; a null or blank name falls back to the id. <paramref name="label"/> makes the label from
    /// the name (e.g. <c>"Mod: {0}"</c>); a null or empty label falls back to the name.
    /// </summary>
    public static List<(string Code, string Label)> Sorted(IEnumerable<string?> modIds, Func<string, string?> modName, Func<string, string?> label,
        IComparer<string>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(modIds);
        ArgumentNullException.ThrowIfNull(modName);
        ArgumentNullException.ThrowIfNull(label);
        IComparer<string> byName = comparer ?? StringComparer.CurrentCultureIgnoreCase;
        return modIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && !IsVanillaDomain(id))
            .Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => (Id: id, Name: modName(id) is { } name && !string.IsNullOrWhiteSpace(name) ? name : id))
            .OrderBy(m => m.Name, byName)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .Select(m => (Code(m.Id), label(m.Name) is { Length: > 0 } text ? text : m.Name))
            .ToList();
    }

    /// <summary>
    /// The asset domain a page code names, or null, without knowing the installed mods (rule 2 of
    /// <see cref="DomainFromPageCode(string?, Func{string, bool}?)"/>: the head without its leading type token).
    /// </summary>
    public static string? DomainFromPageCode(string? pageCode) => DomainFromPageCode(pageCode, null);

    /// <summary>
    /// The asset domain a page code names, or null. The head is the text before the first <c>':'</c> (vanilla's item page codes are
    /// <c>{item|block}-{domain}:{path}</c>, other codes often <c>{domain}:{path}</c>); null when the code has no <c>':'</c> or the head
    /// is blank. The game validates only <c>[ModInfo]</c> attribute ids (<c>ModInfo.IsValidModID</c>: a lowercase letter, then lowercase
    /// letters and digits); ids from a <c>modinfo.json</c> and asset domains (folder names) are not checked, so a domain may contain
    /// <c>'-'</c>:
    /// <list type="number">
    /// <item>With <paramref name="isKnownDomain"/> (e.g. the installed mod ids, asked lower-cased): the longest candidate it knows,
    /// trying the whole head, then the text after each <c>'-'</c> from left to right (<c>item-my-mod</c>: <c>item-my-mod</c>,
    /// <c>my-mod</c>, <c>mod</c>).</item>
    /// <item>Else the head without its leading type token: the text after its FIRST <c>'-'</c>, or the whole head without one
    /// (<c>item-my-mod</c> gives <c>my-mod</c>; a dashed domain without a type token, <c>my-mod:x</c>, needs rule 1).</item>
    /// </list>
    /// Lower-cased and trimmed. A candidate that is not a plausible domain (letters, digits, <c>_</c>, <c>.</c> and <c>-</c>, neither first nor
    /// last) is skipped (rule 1) or gives null (rule 2).
    /// </summary>
    public static string? DomainFromPageCode(string? pageCode, Func<string, bool>? isKnownDomain)
    {
        if (string.IsNullOrEmpty(pageCode))
        {
            return null;
        }
        int colon = pageCode.IndexOf(':');
        if (colon <= 0)
        {
            return null;
        }
        string head = pageCode.Substring(0, colon).Trim().ToLowerInvariant();
        if (head.Length == 0)
        {
            return null;
        }
        if (isKnownDomain is not null)
        {
            for (int from = 0; from < head.Length; from++)
            {
                if (from > 0 && head[from - 1] != '-')
                {
                    continue;
                }
                string candidate = head.Substring(from).Trim();
                if (IsPlausibleDomain(candidate) && isKnownDomain(candidate))
                {
                    return candidate;
                }
            }
        }
        int dash = head.IndexOf('-');
        string domain = (dash >= 0 ? head.Substring(dash + 1) : head).Trim();
        return IsPlausibleDomain(domain) ? domain : null;
    }

    /// <summary>
    /// The domain (the mod) of a handbook page from what the game side knows about it (<paramref name="page"/>). First match wins:
    /// <list type="number">
    /// <item>A page of a type from a mod's assembly (<see cref="HandbookPageDomainFacts.AssemblyModId"/>) that is NOT an item stack
    /// page: the domain its page code names (<see cref="DomainFromPageCode(string?, Func{string, bool}?)"/> with
    /// <paramref name="isKnownDomain"/>) when that is an installed (<paramref name="isKnownDomain"/>), non-vanilla mod, so a library mod's
    /// page type that builds pages for another mod's items (e.g. grouped weapon pages) counts for that mod; else the assembly's mod id.
    /// Without <paramref name="isKnownDomain"/> nothing counts as installed and the assembly's mod id is used.</item>
    /// <item>A page showing a stack (<see cref="HandbookPageDomainFacts.StackDomain"/>): the stack's domain, so a library mod's item page
    /// subclass does not pull every mod's items into the library's category.</item>
    /// <item>An item stack page from a mod's assembly that shows no stack: the assembly's mod id.</item>
    /// <item>A text page loaded from a <c>config/handbook</c> asset: the asset's domain.</item>
    /// <item>A meal / pie recipe page: the recipe code's domain when it names one, else the domain of its <c>CooksInto</c> stack, else
    /// <see cref="DefaultDomain"/>.</item>
    /// <item>A command page: <see cref="DefaultDomain"/>.</item>
    /// <item>The page code's domain (<see cref="DomainFromPageCode(string?, Func{string, bool}?)"/> with
    /// <paramref name="isKnownDomain"/>).</item>
    /// <item>Else <see cref="DefaultDomain"/>.</item>
    /// </list>
    /// Blank (null or empty) domains in <paramref name="page"/> count as absent. <paramref name="isKnownDomain"/> is asked lower-cased
    /// domains (e.g. the installed mod ids with the vanilla domains, ignoring case).
    /// </summary>
    public static string ResolveDomain(HandbookPageDomainFacts page, Func<string, bool>? isKnownDomain)
    {
        bool hasAssemblyMod = !string.IsNullOrEmpty(page.AssemblyModId);
        if (hasAssemblyMod && !page.IsItemStackPage)
        {
            if (isKnownDomain is not null && DomainFromPageCode(page.PageCode, isKnownDomain) is { } codeDomain
                && !IsVanillaDomain(codeDomain) && isKnownDomain(codeDomain))
            {
                return codeDomain;
            }
            return page.AssemblyModId!;
        }
        if (!string.IsNullOrEmpty(page.StackDomain))
        {
            return page.StackDomain;
        }
        if (hasAssemblyMod)
        {
            return page.AssemblyModId!;
        }
        if (!string.IsNullOrEmpty(page.AssetDomain))
        {
            return page.AssetDomain;
        }
        if (page.IsMealPage)
        {
            if (DomainFromPageCode(page.MealRecipeCode, isKnownDomain) is { } recipeDomain)
            {
                return recipeDomain;
            }
            return string.IsNullOrEmpty(page.MealCooksIntoDomain) ? DefaultDomain : page.MealCooksIntoDomain;
        }
        if (page.IsCommandPage)
        {
            return DefaultDomain;
        }
        return DomainFromPageCode(page.PageCode, isKnownDomain) ?? DefaultDomain;
    }

    /// <summary>Not empty; letters, digits, <c>_</c>, <c>.</c> and <c>-</c> only, <c>-</c> neither first nor last.</summary>
    private static bool IsPlausibleDomain(string domain)
    {
        if (domain.Length == 0 || domain[0] == '-' || domain[domain.Length - 1] == '-')
        {
            return false;
        }
        foreach (char c in domain)
        {
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '.' && c != '-')
            {
                return false;
            }
        }
        return true;
    }
}
