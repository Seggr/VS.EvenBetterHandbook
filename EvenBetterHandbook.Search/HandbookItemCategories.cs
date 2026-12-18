using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.Search;

/// <summary>
/// The item category filter (pure), with BetterUIX's handbook category filter semantics (<c>UixHandbookCategoryFilter</c>): a category
/// is a creative inventory tab code; it narrows the item pages to those listing it and keeps every page whose tabs are not known (guides,
/// tutorials, recipe pages, mod pages), so the filter never hides a page it cannot classify. The same filter also takes the mod
/// categories (<c>"mod:" + modid</c>, <see cref="HandbookModCategories"/>), which keep only that mod's pages, of every kind, and the
/// custom categories other mods register (<c>"custom:" + owner + ":" + code</c>, <see cref="HandbookCustomCategories"/>), which keep only
/// the pages they contain.
/// </summary>
public static class HandbookItemCategories
{
    /// <summary>The lang key prefix of a creative inventory tab name (vanilla <c>tabname-{code}</c>).</summary>
    public const string TabNameLangPrefix = "tabname-";

    /// <summary>
    /// Whether <paramref name="entry"/> stays under the category <paramref name="category"/>: always without a category (null or empty);
    /// under a mod category (<c>"mod:" + modid</c>) only when the page's <see cref="HandbookEntry.Domain"/> is that mod id
    /// (<see cref="HandbookModCategories.Keeps"/>, every page kind); under a custom category (<c>"custom:" + owner + ":" + code</c>) only
    /// when the page lists it (<see cref="HandbookCustomCategories.Keeps"/>, every page kind); under an item category always for pages
    /// that are not item pages
    /// (<see cref="HandbookEntry.IsItemPage"/> false), an item page when one of its <see cref="HandbookEntry.CreativeTabs"/> is the
    /// category (ordinal).
    /// </summary>
    public static bool Keeps(HandbookEntry entry, string? category)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (HandbookModCategories.TryParse(category, out string modId))
        {
            return HandbookModCategories.Keeps(entry, modId);
        }
        if (EvenBetterHandbook.Core.HandbookCustomCodes.IsCustom(category))
        {
            return HandbookCustomCategories.Keeps(entry, category!);
        }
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
    /// <paramref name="entries"/> that are not hidden (<see cref="HandbookEntry.ExcludedFromSearch"/>), in first-seen order. <paramref name="exists"/> (optional) limits it to pages that exist now.
    /// </summary>
    public static List<string> Codes(IEnumerable<HandbookEntry> entries, Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var codes = new List<string>();
        foreach (HandbookEntry entry in entries)
        {
            if (entry is null || !entry.IsItemPage || entry.IsDuplicate || entry.ExcludedFromSearch || (exists is not null && !exists(entry.Key)))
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
    /// Whether the category filter (item and mod categories) applies on the tab <paramref name="tabCode"/>: Everything (null), Blocks and
    /// Items (<see cref="HandbookTabs.Stack"/>), Guides (<see cref="HandbookTabs.Guide"/>) and Bookmarks (<see cref="HandbookTabs.Bookmarks"/>).
    /// Not on Tutorials nor on the other custom page category tabs. On Guides an item category keeps every page (no item pages there),
    /// a mod category that mod's guides. Ordinal.
    /// </summary>
    public static bool AppliesTo(string? tabCode)
        => tabCode is null || tabCode == HandbookTabs.Stack || tabCode == HandbookTabs.Guide || tabCode == HandbookTabs.Bookmarks;

    /// <summary>
    /// Whether a category filter UI shows the entry <paramref name="code"/> on the tab <paramref name="tabCode"/>: "all" (null or empty),
    /// the mod categories and the custom categories always; an item category everywhere but on Guides (<see cref="HandbookTabs.Guide"/>, ordinal), where it
    /// would keep every page. A UI rule only: <see cref="Keeps"/> and the category list (<c>GetCategories</c>) do not change per tab, and
    /// on the tabs the filter does not apply to (<see cref="AppliesTo"/> false) everything stays listed (the control is disabled there).
    /// </summary>
    public static bool ShowsOn(string? tabCode, string? code)
        => string.IsNullOrEmpty(code) || HandbookModCategories.IsModCategory(code) || EvenBetterHandbook.Core.HandbookCustomCodes.IsCustom(code)
            || !string.Equals(tabCode, HandbookTabs.Guide, StringComparison.Ordinal);

    /// <summary>
    /// The entries of <paramref name="codes"/> a category filter UI shows on the tab <paramref name="tabCode"/> (<see cref="ShowsOn"/>),
    /// in their order; null and empty entries ("all") stay as they are.
    /// </summary>
    public static List<string?> VisibleFor(string? tabCode, IEnumerable<string?> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        return codes.Where(code => ShowsOn(tabCode, code)).ToList();
    }
}
