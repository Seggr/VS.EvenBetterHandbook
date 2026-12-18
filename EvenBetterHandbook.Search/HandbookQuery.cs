using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Search;

/// <summary>
/// A handbook search or browse request. The default query is vanilla's "all categories" view: every page except duplicates.
/// </summary>
public sealed record HandbookQuery
{
    /// <summary>The search box text, as typed. Empty: browse in <see cref="HandbookEntry.Order"/> (vanilla does not sort then).</summary>
    public string Text { get; init; } = "";

    /// <summary>Vanilla category filter: only pages whose <see cref="HandbookEntry.CategoryCode"/> equals this (ordinal). Null: all.</summary>
    public string? CategoryCode { get; init; }

    /// <summary>Only pages of these kinds. Null: every kind. (EvenBetterHandbook extension; vanilla filters by category code only.)</summary>
    public IReadOnlySet<HandbookKind>? IncludeKinds { get; init; }

    /// <summary>Only pages listing this creative tab code (ordinal). Null: any. (EvenBetterHandbook extension.)</summary>
    public string? CreativeTab { get; init; }

    /// <summary>Include pages marked <see cref="HandbookEntry.IsDuplicate"/>. Vanilla never does.</summary>
    public bool IncludeDuplicates { get; init; }

    /// <summary>
    /// Only pages whose <see cref="HandbookEntry.Key"/> is in this set (e.g. the bookmarked pages). Null: any. Checked on the stored
    /// entries after the Lucene candidates (EvenBetterHandbook extension).
    /// </summary>
    public IReadOnlySet<string>? Keys { get; init; }

    /// <summary>
    /// The category filter (EvenBetterHandbook extension, BetterUIX's category filter semantics, <see cref="HandbookItemCategories.Keeps"/>):
    /// an item category keeps item pages (<see cref="HandbookEntry.IsItemPage"/>) only when they list this creative tab code (ordinal) and
    /// every other page; a mod category (<c>"mod:" + modid</c>) keeps only the pages whose <see cref="HandbookEntry.Domain"/> is that mod;
    /// a custom category (<c>"custom:" + owner + ":" + code</c>) only the pages listing it (<see cref="HandbookEntry.CustomCategories"/>).
    /// Null or empty: no filter. Checked on the stored entries after the Lucene candidates.
    /// </summary>
    public string? ItemCategory { get; init; }

    /// <summary>
    /// Whether <paramref name="entry"/> passes the filters of this query (category, kinds, tab, item category, duplicates, keys); ignores
    /// the text.
    /// </summary>
    public bool Matches(HandbookEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!IncludeDuplicates && entry.IsDuplicate)
        {
            return false;
        }
        if (Keys is not null && !Keys.Contains(entry.Key))
        {
            return false;
        }
        if (CategoryCode is not null && !string.Equals(entry.CategoryCode, CategoryCode, StringComparison.Ordinal))
        {
            return false;
        }
        if (IncludeKinds is not null && !IncludeKinds.Contains(entry.Kind))
        {
            return false;
        }
        if (!HandbookItemCategories.Keeps(entry, ItemCategory))
        {
            return false;
        }
        if (CreativeTab is not null)
        {
            bool found = false;
            foreach (string tab in entry.CreativeTabs)
            {
                if (string.Equals(tab, CreativeTab, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                return false;
            }
        }
        return true;
    }
}
