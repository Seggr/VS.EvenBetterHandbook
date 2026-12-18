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
    /// among <paramref name="entries"/>, in first-seen order. <paramref name="exists"/> (optional) limits it to pages that exist now.
    /// </summary>
    public static List<string> Domains(IEnumerable<HandbookEntry> entries, Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var domains = new List<string>();
        foreach (HandbookEntry entry in entries)
        {
            if (entry is null || entry.IsDuplicate || string.IsNullOrWhiteSpace(entry.Domain) || IsVanillaDomain(entry.Domain)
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
    /// The asset domain a page code names, or null: the text before the first <c>':'</c>, after its last <c>'-'</c> (vanilla's item page
    /// codes are <c>{item|block}-{domain}:{path}</c>, other codes often <c>{domain}:{path}</c>); lower-cased. Null when the code has no
    /// <c>':'</c> or the part is blank or not a plausible domain (letters, digits, <c>_</c>, <c>.</c> only).
    /// </summary>
    public static string? DomainFromPageCode(string? pageCode)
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
        string head = pageCode.Substring(0, colon);
        int dash = head.LastIndexOf('-');
        string domain = (dash >= 0 ? head.Substring(dash + 1) : head).Trim();
        if (domain.Length == 0)
        {
            return null;
        }
        foreach (char c in domain)
        {
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '.')
            {
                return null;
            }
        }
        return domain.ToLowerInvariant();
    }
}
