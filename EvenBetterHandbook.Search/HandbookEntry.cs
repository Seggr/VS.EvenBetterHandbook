using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Search;

/// <summary>The handbook navigation group of a page, derived from the vanilla <c>CategoryCode</c>.</summary>
public enum HandbookKind
{
    /// <summary>Any category code other than the three below.</summary>
    Other = 0,

    /// <summary>Vanilla category code <c>"tutorial"</c>.</summary>
    Tutorial,

    /// <summary>Vanilla category code <c>"guide"</c>.</summary>
    Guide,

    /// <summary>Vanilla category code <c>"stack"</c> (item and block pages).</summary>
    Stack,
}

/// <summary>Maps vanilla handbook category codes to <see cref="HandbookKind"/>.</summary>
public static class HandbookKinds
{
    /// <summary>
    /// <c>"tutorial"</c> → <see cref="HandbookKind.Tutorial"/>, <c>"guide"</c> → <see cref="HandbookKind.Guide"/>,
    /// <c>"stack"</c> → <see cref="HandbookKind.Stack"/>, anything else (including null) → <see cref="HandbookKind.Other"/>.
    /// Ordinal and case-sensitive, like vanilla's own category comparison.
    /// </summary>
    public static HandbookKind FromCategoryCode(string? categoryCode) => categoryCode switch
    {
        "tutorial" => HandbookKind.Tutorial,
        "guide" => HandbookKind.Guide,
        "stack" => HandbookKind.Stack,
        _ => HandbookKind.Other,
    };
}

/// <summary>
/// One handbook page as the search sees it. Immutable; the index keeps these objects (not Lucene stored fields) for rendering.
/// <para>
/// <see cref="Title"/> and <see cref="Body"/> must already be what vanilla matches against: the page's <c>PageText</c> title and
/// text, made search friendly (<c>ToSearchFriendly</c>, see <see cref="HandbookSearchText.ToSearchFriendly"/>) by the caller.
/// </para>
/// </summary>
public sealed record HandbookEntry
{
    /// <summary>Unique page code (vanilla <c>GuiHandbookPage.PageCode</c>). Upserts replace by this key.</summary>
    public required string Key { get; init; }

    /// <summary>Alias of <see cref="Key"/> (vanilla naming).</summary>
    public string PageCode => Key;

    /// <summary>Search-friendly title (vanilla <c>PageText.Title</c>).</summary>
    public required string Title { get; init; }

    /// <summary>Search-friendly full text (vanilla <c>PageText.Text</c>); empty until the full-text phase delivers it.</summary>
    public string Body { get; init; } = "";

    /// <summary>Navigation group derived from <see cref="CategoryCode"/>.</summary>
    public HandbookKind Kind { get; init; }

    /// <summary>Raw vanilla category code (<c>"stack"</c>, <c>"guide"</c>, <c>"tutorial"</c>, ...). Null or empty: none.</summary>
    public string? CategoryCode { get; init; }

    /// <summary>
    /// Asset domain of the page (<c>"game"</c>, a mod id, ...): the mod the page belongs to, for the mod categories
    /// (<see cref="HandbookModCategories"/>). Empty: not known (no mod category keeps it).
    /// </summary>
    public string Domain { get; init; } = "";

    /// <summary>Creative inventory tab codes of the page's stack (empty for text pages).</summary>
    public IReadOnlyList<string> CreativeTabs { get; init; } = Array.Empty<string>();

    /// <summary>Vanilla <c>IsDuplicate</c>: skipped by search and browse unless the query includes duplicates.</summary>
    public bool IsDuplicate { get; init; }

    /// <summary>Position in vanilla's page list: the browse order and the final tie-break of a search.</summary>
    public int Order { get; init; }

    /// <summary>Vanilla <c>1 + SearchWeightOffset</c> (text, meal and tutorial pages 2; item pages from their attributes, default 1).</summary>
    public float SearchWeight { get; init; } = 1f;

    /// <summary>Vanilla <c>Visible</c>: for list rendering only. Search ignores it, like vanilla.</summary>
    public bool Visible { get; init; } = true;

    /// <summary>
    /// Whether the page shows one handbook stack (vanilla's item / block page or its stand-in): its <see cref="CreativeTabs"/> are known,
    /// so the item category filter (<see cref="HandbookQuery.ItemCategory"/>) applies to it. Other pages (guides, tutorials, recipe
    /// pages, mod pages) are never filtered out by it.
    /// </summary>
    public bool IsItemPage { get; init; }

    /// <summary>
    /// Search-friendly component names (EvenBetterHandbook extension, see <see cref="HandbookComponentIndex"/>): the names of the
    /// ingredients and tools of every recipe that makes the page's item ("made from"), then the names of every recipe output that uses
    /// it ("used in"), one per line. Empty until the component index of the build exists. Never part of vanilla's matching.
    /// </summary>
    public string Components { get; init; } = "";
}
