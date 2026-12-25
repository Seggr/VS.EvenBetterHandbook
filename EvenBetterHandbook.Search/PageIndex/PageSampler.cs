using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Core;

namespace EvenBetterHandbook.PageIndex;

/// <summary>An item page that can be compared (pure).</summary>
/// <param name="Index">The caller's index of the page.</param>
/// <param name="Code">The page code.</param>
/// <param name="Facets">What the page is an example of (its class, mod, group ...): a small sample takes one of each first.</param>
/// <param name="Always">Whether every full sample has it (tools, molds, containers, grouped weapons).</param>
internal sealed record PageSampleItem(int Index, string Code, IReadOnlyList<string> Facets, bool Always);

/// <summary>Picks the pages to compare: the same ones every time for the same pages, whatever order they come in (pure).</summary>
internal static class PageSampler
{
    /// <summary>
    /// <paramref name="spread"/> pages that show as many different facets as possible, plus, with <paramref name="withAlways"/>, every page
    /// marked <see cref="PageSampleItem.Always"/> (they do not count towards <paramref name="spread"/>). The result is in a stable shuffled
    /// order, so a run that is stopped early has seen a mix too. Of several items with one code the last counts, as in the page lookup.
    /// </summary>
    public static List<PageSampleItem> Select(IEnumerable<PageSampleItem> items, int spread, bool withAlways)
    {
        ArgumentNullException.ThrowIfNull(items);
        var byCode = new Dictionary<string, PageSampleItem>(StringComparer.Ordinal);
        foreach (PageSampleItem item in items)
        {
            byCode[item.Code] = item;
        }
        List<PageSampleItem> shuffled = byCode.Values.OrderBy(i => HandbookFingerprint.Of(i.Code)).ThenBy(i => i.Code, StringComparer.Ordinal).ToList();
        HashSet<string> picked = withAlways
            ? shuffled.Where(i => i.Always).Select(i => i.Code).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        int left = Math.Max(0, spread);
        var queues = new SortedDictionary<string, Queue<PageSampleItem>>(StringComparer.Ordinal);
        foreach (PageSampleItem item in shuffled.Where(i => !picked.Contains(i.Code)))
        {
            // An item without a facet still gets its turn.
            foreach (string facet in item.Facets.DefaultIfEmpty("").Distinct(StringComparer.Ordinal))
            {
                if (!queues.TryGetValue(facet, out Queue<PageSampleItem>? queue))
                {
                    queues[facet] = queue = new Queue<PageSampleItem>();
                }
                queue.Enqueue(item);
            }
        }
        // Round by round, one more page of every facet; the first round skips facets an earlier pick showed already.
        var shown = new HashSet<string>(StringComparer.Ordinal);
        for (bool first = true, more = true; more && left > 0; first = false)
        {
            more = first;
            foreach ((string facet, Queue<PageSampleItem> queue) in queues)
            {
                if (left == 0)
                {
                    break;
                }
                if (first && shown.Contains(facet))
                {
                    continue;
                }
                while (queue.TryDequeue(out PageSampleItem? next))
                {
                    if (picked.Add(next.Code))
                    {
                        shown.UnionWith(next.Facets);
                        left--;
                        more = true;
                        break;
                    }
                }
            }
        }
        return shuffled.Where(i => picked.Contains(i.Code)).ToList();
    }
}
