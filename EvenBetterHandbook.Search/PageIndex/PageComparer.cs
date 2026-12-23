using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EvenBetterHandbook.PageIndex;

/// <summary>What differs in one section of a page (pure).</summary>
/// <param name="Section">The section (<see cref="PageComponent.Section"/>).</param>
/// <param name="FullCount">Its components with the full stack list.</param>
/// <param name="CandidateCount">Its components with the candidate list.</param>
/// <param name="OrderOnly">The same components in another order.</param>
/// <param name="Details">What differs, one line each (<see cref="PageComparer.MaxDetails"/> at most, then a count).</param>
internal sealed record PageSectionDifference(string Section, int FullCount, int CandidateCount, bool OrderOnly, IReadOnlyList<string> Details);

/// <summary>The outcome of comparing one page (pure).</summary>
/// <param name="Different">Sections that differ although the full list gives the same content every time: lost or wrong content.</param>
/// <param name="Unstable">Sections that differ, but the full list does not give the same content every time either (random drops).</param>
internal sealed record PageComparison(IReadOnlyList<PageSectionDifference> Different, IReadOnlyList<PageSectionDifference> Unstable)
{
    public bool Same => Different.Count == 0 && Unstable.Count == 0;
}

/// <summary>
/// Compares a page built from the full handbook stack list with the same page built from a candidate list: texts, stacks, recipes and
/// their order, section by section. Pure.
/// </summary>
internal static class PageComparer
{
    /// <summary>Most detail lines per section.</summary>
    public const int MaxDetails = 12;

    /// <summary>Most stacks or recipes named in one detail line.</summary>
    public const int MaxNamed = 6;

    /// <summary>
    /// The differences between <paramref name="full"/> and <paramref name="candidate"/>, in page order; empty when they show the same. A
    /// page that could be composed on one side only, or failed differently, has the one difference <see cref="PageSections.Error"/>.
    /// </summary>
    public static List<PageSectionDifference> Compare(PageContent full, PageContent candidate)
    {
        ArgumentNullException.ThrowIfNull(full);
        ArgumentNullException.ThrowIfNull(candidate);
        var result = new List<PageSectionDifference>();
        if (full.Error is not null || candidate.Error is not null)
        {
            if (!string.Equals(full.Error, candidate.Error, StringComparison.Ordinal))
            {
                result.Add(new PageSectionDifference(PageSections.Error, full.Components.Count, candidate.Components.Count, false,
                    ["full: " + (full.Error ?? "composed"), "candidate: " + (candidate.Error ?? "composed")]));
            }
            return result;
        }
        if (full.Components.SequenceEqual(candidate.Components))
        {
            return result;
        }
        foreach (string section in full.Components.Concat(candidate.Components).Select(c => c.Section).Distinct(StringComparer.Ordinal))
        {
            List<PageComponent> a = Section(full, section), b = Section(candidate, section);
            if (!a.SequenceEqual(b))
            {
                result.Add(Difference(section, a, b));
            }
        }
        if (result.Count == 0)
        {
            // Every section is the same on its own, so they are interleaved differently.
            result.Add(new PageSectionDifference(PageSections.Order, full.Components.Count, candidate.Components.Count, true,
                [FirstMoved(full.Components, candidate.Components)]));
        }
        return result;
    }

    /// <summary>
    /// Compares, and sorts out what is random: a differing section counts as unstable when one of <paramref name="rereads"/> (the page
    /// built again from the full list) shows what the candidate list showed, or differs from what the full list showed before.
    /// </summary>
    public static PageComparison Classify(PageContent full, PageContent candidate, IReadOnlyList<PageContent> rereads)
    {
        ArgumentNullException.ThrowIfNull(rereads);
        List<PageSectionDifference> differences = Compare(full, candidate);
        if (differences.Count == 0 || rereads.Count == 0)
        {
            return new PageComparison(differences, []);
        }
        List<HashSet<string>> toCandidate = rereads.Select(r => Names(Compare(r, candidate))).ToList();
        List<HashSet<string>> toFull = rereads.Select(r => Names(Compare(r, full))).ToList();
        bool IsRandom(PageSectionDifference d)
            // A reread that failed says nothing about the sections it does not have.
            => toCandidate.Exists(names => !names.Contains(d.Section) && !names.Contains(PageSections.Error))
                || toFull.Exists(names => names.Contains(d.Section));
        return new PageComparison(differences.Where(d => !IsRandom(d)).ToList(), differences.Where(IsRandom).ToList());
    }

    private static HashSet<string> Names(List<PageSectionDifference> differences)
        => differences.Select(d => d.Section).ToHashSet(StringComparer.Ordinal);

    private static List<PageComponent> Section(PageContent page, string section)
        => page.Components.Where(c => string.Equals(c.Section, section, StringComparison.Ordinal)).ToList();

    private static PageSectionDifference Difference(string section, List<PageComponent> full, List<PageComponent> candidate)
    {
        List<PageComponent> missing = Without(full, candidate), extra = Without(candidate, full);
        if (missing.Count == 0 && extra.Count == 0)
        {
            return new PageSectionDifference(section, full.Count, candidate.Count, true, [FirstMoved(full, candidate)]);
        }
        var details = new List<string>();
        foreach (PageComponent lost in missing)
        {
            // A slideshow that shows other stacks is one changed component, not a lost one and a new one.
            int twin = lost.Parts.Count == 0 ? -1 : extra.FindIndex(e => e.Kind == lost.Kind && e.Text == lost.Text && e.Parts.Count > 0);
            if (twin < 0)
            {
                details.Add("missing " + Describe(lost));
                continue;
            }
            details.Add("changed " + lost.Kind + Quoted(lost.Text) + ": " + PartsChange(lost.Parts, extra[twin].Parts));
            extra.RemoveAt(twin);
        }
        details.AddRange(extra.Select(e => "extra " + Describe(e)));
        return new PageSectionDifference(section, full.Count, candidate.Count, false, Capped(details, MaxDetails));
    }

    private static string FirstMoved(IReadOnlyList<PageComponent> full, IReadOnlyList<PageComponent> candidate)
    {
        int at = 0;
        while (at < full.Count && at < candidate.Count && full[at].Equals(candidate[at]))
        {
            at++;
        }
        return "another order from component " + Number(at + 1) + ": full has " + (at < full.Count ? Describe(full[at]) : "nothing")
            + ", candidate has " + (at < candidate.Count ? Describe(candidate[at]) : "nothing");
    }

    private static string PartsChange(IReadOnlyList<string> full, IReadOnlyList<string> candidate)
    {
        List<string> missing = Without(full, candidate), extra = Without(candidate, full);
        if (missing.Count == 0 && extra.Count == 0)
        {
            return "the same " + Number(full.Count) + " in another order";
        }
        return Number(full.Count) + " with the full list, " + Number(candidate.Count) + " with the candidate list"
            + (missing.Count > 0 ? "; missing " + Named(missing) : "") + (extra.Count > 0 ? "; extra " + Named(extra) : "");
    }

    /// <summary>What <paramref name="items"/> has more of than <paramref name="others"/>, in its order.</summary>
    private static List<T> Without<T>(IReadOnlyList<T> items, IReadOnlyList<T> others) where T : notnull
    {
        var left = new Dictionary<T, int>();
        foreach (T other in others)
        {
            left[other] = left.GetValueOrDefault(other) + 1;
        }
        var result = new List<T>();
        foreach (T item in items)
        {
            int n = left.GetValueOrDefault(item);
            if (n > 0)
            {
                left[item] = n - 1;
            }
            else
            {
                result.Add(item);
            }
        }
        return result;
    }

    private static string Describe(PageComponent component)
        => component.Kind + Quoted(component.Text)
            + (component.Parts.Count > 0 ? " of " + Number(component.Parts.Count) + ": " + Named(component.Parts) : "");

    private static string Named(IReadOnlyList<string> parts) => string.Join(", ", Capped(parts, MaxNamed));

    private static List<string> Capped(IReadOnlyList<string> lines, int max)
        => lines.Count <= max ? lines.ToList() : [.. lines.Take(max), "and " + Number(lines.Count - max) + " more"];

    private static string Quoted(string text) => text.Length == 0
        ? ""
        : " \"" + text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
