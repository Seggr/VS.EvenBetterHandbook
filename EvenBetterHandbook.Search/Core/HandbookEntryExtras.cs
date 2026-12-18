using System;
using System.Collections.Generic;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The values of one index entry that come from the public API's registrations and the data attributes (contract 3), computed per page
/// when it is indexed: the search keywords, the search exclusion, the page domain (with a domain override applied), the custom categories,
/// the custom scope texts and the ranking boost. Pure: <see cref="ApplyTo"/> puts them on an entry, <see cref="SameAs"/> tells whether an
/// entry holds them already (so a registration change patches only the entries whose values changed).
/// </summary>
/// <param name="Keywords">The joined search keywords (<see cref="HandbookEntry.Keywords"/>).</param>
/// <param name="Excluded">Whether the page is hidden from the lists (<see cref="HandbookEntry.ExcludedFromSearch"/>).</param>
/// <param name="Domain">The page's domain (<see cref="HandbookEntry.Domain"/>): the override when a registration gives one, else the
/// resolved domain.</param>
/// <param name="CustomCategories">The joined custom category codes (<see cref="HandbookEntry.CustomCategories"/>).</param>
/// <param name="ScopeTexts">The custom scope texts (<see cref="HandbookEntry.ScopeTexts"/>; null counts as none).</param>
/// <param name="Boost">The ranking boost (<see cref="HandbookEntry.Boost"/>).</param>
public readonly record struct HandbookEntryExtras(string Keywords, bool Excluded, string Domain, string CustomCategories,
    HandbookScopeTexts? ScopeTexts, float Boost)
{
    /// <summary><paramref name="entry"/> with these values (the entry itself when it holds them already).</summary>
    public HandbookEntry ApplyTo(HandbookEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return SameAs(entry)
            ? entry
            : entry with
            {
                Keywords = Keywords ?? "",
                ExcludedFromSearch = Excluded,
                Domain = Domain ?? "",
                CustomCategories = CustomCategories ?? "",
                ScopeTexts = ScopeTexts ?? HandbookScopeTexts.Empty,
                Boost = Boost,
            };
    }

    /// <summary>Whether <paramref name="entry"/> holds exactly these values (ordinal strings; the boost compared exactly).</summary>
    public bool SameAs(HandbookEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return string.Equals(entry.Keywords ?? "", Keywords ?? "", StringComparison.Ordinal)
            && entry.ExcludedFromSearch == Excluded
            && string.Equals(entry.Domain ?? "", Domain ?? "", StringComparison.Ordinal)
            && string.Equals(entry.CustomCategories ?? "", CustomCategories ?? "", StringComparison.Ordinal)
            && (entry.ScopeTexts ?? HandbookScopeTexts.Empty).Equals(ScopeTexts ?? HandbookScopeTexts.Empty)
            && entry.Boost.Equals(Boost);
    }
}

/// <summary>The ranking boosts of the public API (contract 3, <c>HandbookApi.RegisterRankingBoost</c>), pure.</summary>
public static class HandbookRankingBoosts
{
    /// <summary>The lowest total boost of a page.</summary>
    public const float Min = -10f;

    /// <summary>The highest total boost of a page.</summary>
    public const float Max = 10f;

    /// <summary>
    /// The total boost of a page: the sum of <paramref name="boosts"/> (NaN and infinite values count as 0), clamped to
    /// [<see cref="Min"/>, <see cref="Max"/>]. Null or none: 0.
    /// </summary>
    public static float Sum(IEnumerable<float>? boosts)
    {
        if (boosts is null)
        {
            return 0f;
        }
        double sum = 0;
        foreach (float boost in boosts)
        {
            if (float.IsFinite(boost))
            {
                sum += boost;
            }
        }
        return (float)Math.Clamp(sum, Min, Max);
    }
}

/// <summary>The page domain overrides of the public API (contract 3, <c>HandbookApi.RegisterPageDomain</c> / <c>SetPageDomain</c>), pure.</summary>
public static class HandbookDomainOverrides
{
    /// <summary>
    /// A domain an override gives, normalised: trimmed and lower-cased (asset domains and mod ids are compared ignoring case); null for a
    /// null / blank value or one holding whitespace or <c>':'</c> (no opinion).
    /// </summary>
    public static string? Normalize(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return null;
        }
        string trimmed = domain.Trim();
        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c) || c == ':')
            {
                return null;
            }
        }
        return trimmed.ToLowerInvariant();
    }
}
