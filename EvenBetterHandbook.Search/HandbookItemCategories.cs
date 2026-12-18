using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.Search;

/// <summary>
/// The item category filter (pure), with BetterUIX's handbook category filter semantics (<c>UixHandbookCategoryFilter</c>): a category
/// is a creative inventory tab code; it narrows the item pages to those listing it and keeps every page whose tabs are not known (guides,
/// tutorials, recipe pages, mod pages), so the filter never hides a page it cannot classify.
/// </summary>
public static class HandbookItemCategories
{
    /// <summary>The lang key prefix of a creative inventory tab name (vanilla <c>tabname-{code}</c>).</summary>
    public const string TabNameLangPrefix = "tabname-";

    /// <summary>
    /// Whether <paramref name="entry"/> stays under the item category <paramref name="category"/>: always without a category (null or
    /// empty) and for pages that are not item pages (<see cref="HandbookEntry.IsItemPage"/> false); an item page when one of its
    /// <see cref="HandbookEntry.CreativeTabs"/> is the category (ordinal).
    /// </summary>
    public static bool Keeps(HandbookEntry entry, string? category)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrEmpty(category) || !entry.IsItemPage)
        {
            return true;
        }
        foreach (string tab in entry.CreativeTabs)
        {
            if (string.Equals(tab, category, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The item categories that have pages: the distinct non-empty creative tab codes (ordinal) of the non-duplicate item pages among
    /// <paramref name="entries"/>, in first-seen order. <paramref name="exists"/> (optional) limits it to pages that exist now.
    /// </summary>
    public static List<string> Codes(IEnumerable<HandbookEntry> entries, Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var codes = new List<string>();
        foreach (HandbookEntry entry in entries)
        {
            if (entry is null || !entry.IsItemPage || entry.IsDuplicate || (exists is not null && !exists(entry.Key)))
            {
                continue;
            }
            foreach (string tab in entry.CreativeTabs)
            {
                if (!string.IsNullOrWhiteSpace(tab) && seen.Add(tab))
                {
                    codes.Add(tab);
                }
            }
        }
        return codes;
    }

    /// <summary>
    /// The categories with their labels, sorted by label with <paramref name="comparer"/> (default: current culture, ignoring case), ties
    /// by code (ordinal). <paramref name="localize"/> names a code; a null or empty name falls back to the code. Duplicate and empty codes
    /// are dropped.
    /// </summary>
    public static List<(string Code, string Label)> Sorted(IEnumerable<string?> codes, Func<string, string?> localize, IComparer<string>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(codes);
        ArgumentNullException.ThrowIfNull(localize);
        IComparer<string> byLabel = comparer ?? StringComparer.CurrentCultureIgnoreCase;
        return codes
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!)
            .Distinct(StringComparer.Ordinal)
            .Select(c => (Code: c, Label: localize(c) is { Length: > 0 } label ? label : c))
            .OrderBy(c => c.Label, byLabel)
            .ThenBy(c => c.Code, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Whether EvenBetterHandbook's own window offers the filter on the tab <paramref name="tabCode"/>: Everything (null), Blocks and
    /// Items (<see cref="HandbookTabs.Stack"/>) and Bookmarks (<see cref="HandbookTabs.Bookmarks"/>), the tabs that list item pages.
    /// </summary>
    public static bool AppliesTo(string? tabCode)
        => tabCode is null || tabCode == HandbookTabs.Stack || tabCode == HandbookTabs.Bookmarks;
}
