using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EvenBetterHandbook.Core;

namespace EvenBetterHandbook.Search;

/// <summary>
/// The custom categories of the category filter (pure): categories other mods register through the public API (contract 3,
/// <c>HandbookApi.RegisterCategory</c>), coded <c>"custom:" + owner + ":" + code</c> (<see cref="HandbookCustomCodes"/>). Like a mod
/// category, a custom category keeps ONLY the pages it contains, of every kind: the pages whose
/// <see cref="HandbookEntry.CustomCategories"/> list its code (decided per page when it is indexed).
/// </summary>
public static class HandbookCustomCategories
{
    /// <summary>
    /// The stored form of a page's custom categories (<see cref="HandbookEntry.CustomCategories"/>): the distinct (ordinal) non-blank
    /// codes, one per line (<c>\n</c>), in order; "" for none. A plain string so entries compare by value.
    /// </summary>
    public static string Join(IEnumerable<string?>? codes)
    {
        if (codes is null)
        {
            return "";
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (string? code in codes)
        {
            if (string.IsNullOrWhiteSpace(code) || code.IndexOf('\n') >= 0 || !seen.Add(code))
            {
                continue;
            }
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }
            sb.Append(code);
        }
        return sb.ToString();
    }

    /// <summary>The codes of a stored list (<see cref="Join"/>), in order; empty for "" / null.</summary>
    public static IReadOnlyList<string> Split(string? joined)
        => string.IsNullOrEmpty(joined) ? Array.Empty<string>() : joined.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether the stored list <paramref name="joined"/> holds <paramref name="code"/> (ordinal, whole lines).</summary>
    public static bool Contains(string? joined, string? code)
    {
        if (string.IsNullOrEmpty(joined) || string.IsNullOrEmpty(code))
        {
            return false;
        }
        int at = 0;
        while ((at = joined.IndexOf(code, at, StringComparison.Ordinal)) >= 0)
        {
            int end = at + code.Length;
            if ((at == 0 || joined[at - 1] == '\n') && (end == joined.Length || joined[end] == '\n'))
            {
                return true;
            }
            at = end;
        }
        return false;
    }

    /// <summary>Whether <paramref name="entry"/> stays under the custom category <paramref name="code"/> (it lists the code).</summary>
    public static bool Keeps(HandbookEntry entry, string code)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Contains(entry.CustomCategories, code);
    }

    /// <summary>
    /// The custom categories that have pages: the codes among <paramref name="registered"/> (order kept, duplicates dropped) that at least
    /// one non-duplicate page of <paramref name="entries"/> not excluded from search (<see cref="HandbookEntry.ExcludedFromSearch"/>)
    /// lists. <paramref name="exists"/> (optional) limits it to pages that exist now.
    /// </summary>
    public static List<string> WithPages(IEnumerable<string?> registered, IEnumerable<HandbookEntry> entries, Func<string, bool>? exists = null)
    {
        ArgumentNullException.ThrowIfNull(registered);
        ArgumentNullException.ThrowIfNull(entries);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (HandbookEntry entry in entries)
        {
            if (entry is null || entry.IsDuplicate || entry.ExcludedFromSearch || string.IsNullOrEmpty(entry.CustomCategories)
                || (exists is not null && !exists(entry.Key)))
            {
                continue;
            }
            foreach (string code in Split(entry.CustomCategories))
            {
                used.Add(code);
            }
        }
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? code in registered)
        {
            if (!string.IsNullOrEmpty(code) && seen.Add(code) && used.Contains(code))
            {
                result.Add(code);
            }
        }
        return result;
    }

    /// <summary>
    /// The custom categories with their labels, sorted by label with <paramref name="comparer"/> (default: current culture, ignoring
    /// case), ties by code (ordinal). Blank and duplicate codes are dropped; a blank label falls back to the code.
    /// </summary>
    public static List<(string Code, string Label)> Sorted(IEnumerable<(string Code, string Label)> categories, IComparer<string>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(categories);
        IComparer<string> byLabel = comparer ?? StringComparer.CurrentCultureIgnoreCase;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return categories
            .Where(c => !string.IsNullOrWhiteSpace(c.Code) && seen.Add(c.Code))
            .Select(c => (c.Code, Label: string.IsNullOrWhiteSpace(c.Label) ? c.Code : c.Label))
            .OrderBy(c => c.Label, byLabel)
            .ThenBy(c => c.Code, StringComparer.Ordinal)
            .ToList();
    }
}
