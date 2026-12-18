using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Search;

/// <summary>One category tab of the handbook navigation.</summary>
/// <param name="CategoryCode">The page category the tab filters on; null = every category ("Everything").</param>
/// <param name="LangKey">The vanilla lang key of the tab name.</param>
/// <param name="GapBefore">Vanilla <c>PaddingTop</c> (the "Everything" tab starts a new group).</param>
public readonly record struct HandbookTab(string? CategoryCode, string LangKey, float GapBefore = 0f);

/// <summary>
/// Vanilla's survival handbook tabs (VS 1.22.7 <c>GuiDialogSurvivalHandbook.genTabs</c> with <c>loadEntries</c>' category list), pure:
/// Tutorials (<c>"tutorial"</c>), Everything (null, 20 above), then every other category code of the custom pages in first-seen order
/// (vanilla collects them in a <c>HashSet</c> filled in page order, which enumerates in insertion order) followed by <c>"stack"</c>,
/// named <c>handbook-category-{code}</c>. EvenBetterHandbook adds its Bookmarks tab (<see cref="Bookmarks"/>) right after Everything
/// when asked to.
/// </summary>
public static class HandbookTabs
{
    /// <summary>The tutorial category code.</summary>
    public const string Tutorial = "tutorial";

    /// <summary>The guide (vanilla text page) category code: the Guides tab.</summary>
    public const string Guide = "guide";

    /// <summary>The item / block page category code (always present).</summary>
    public const string Stack = "stack";

    /// <summary>Vanilla's <c>PaddingTop</c> of the Everything tab.</summary>
    public const float EverythingGap = 20f;

    /// <summary>EvenBetterHandbook's Bookmarks tab code (not a page category: the tab lists the bookmarked pages).</summary>
    public const string Bookmarks = "bookmarks";

    /// <summary>The lang key of the Bookmarks tab name.</summary>
    public const string BookmarksLangKey = "evenbetterhandbook:tab-bookmarks";

    /// <summary>
    /// The tabs for the category codes of the custom pages (guides, tutorials, mod pages), in page order. Null codes are skipped. With
    /// <paramref name="bookmarks"/> the Bookmarks tab (<see cref="Bookmarks"/>) follows Everything, and a custom page category of that
    /// code gets no tab of its own.
    /// </summary>
    public static IReadOnlyList<HandbookTab> For(IEnumerable<string?> customPageCategories, bool bookmarks = false)
    {
        ArgumentNullException.ThrowIfNull(customPageCategories);
        var codes = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? code in customPageCategories)
        {
            if (code is not null && seen.Add(code))
            {
                codes.Add(code);
            }
        }
        if (seen.Add(Stack))
        {
            codes.Add(Stack);
        }

        var tabs = new List<HandbookTab>(codes.Count + 3)
        {
            new(Tutorial, "handbook-category-tutorials"),
            new(null, "handbook-category-everything", EverythingGap),
        };
        if (bookmarks)
        {
            tabs.Add(new HandbookTab(Bookmarks, BookmarksLangKey));
        }
        foreach (string code in codes)
        {
            if (bookmarks && string.Equals(code, Bookmarks, StringComparison.Ordinal))
            {
                continue;
            }
            if (!string.Equals(code, Tutorial, StringComparison.Ordinal))
            {
                tabs.Add(new HandbookTab(code, "handbook-category-" + code));
            }
        }
        return tabs;
    }

    /// <summary>
    /// The tab vanilla selects for a remembered category: the tab with that code; else Tutorials for <c>"tutorial"</c>, otherwise
    /// Everything (index 1).
    /// </summary>
    public static int IndexOf(IReadOnlyList<HandbookTab> tabs, string? categoryCode)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        for (int i = 0; i < tabs.Count; i++)
        {
            if (string.Equals(tabs[i].CategoryCode, categoryCode, StringComparison.Ordinal))
            {
                return i;
            }
        }
        return tabs.Count > 1 ? 1 : 0;
    }
}
