using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using EvenBetterHandbook.Core;

namespace EvenBetterHandbook.PageIndex;

/// <summary>One side of a compared page: what building it took (pure).</summary>
/// <param name="Ms">The whole build of the page.</param>
/// <param name="Stacks">The length of the stack list the page was built from.</param>
/// <param name="SectionMs">Of <paramref name="Ms"/>, the time per section (<see cref="PageComponent.Section"/>).</param>
internal sealed record PageSideCost(double Ms, int Stacks, IReadOnlyDictionary<string, double> SectionMs)
{
    /// <summary>Why <see cref="Stacks"/> was the full list.</summary>
    public PageFullListReason StackReason { get; init; }

    /// <summary>How many grid recipes "Created by" looked through; null: it did not say.</summary>
    public int? Recipes { get; init; }

    /// <summary>Why those were all.</summary>
    public PageFullListReason RecipeReason { get; init; }

    /// <summary>How many sections got the full stack list although the page did not.</summary>
    public int FullSections { get; init; }
}

/// <summary>One compared page (pure).</summary>
/// <param name="Code">The page code.</param>
/// <param name="Groups">Why the page is in the sample: tool, mold, container, grouped, named, or nothing for the mixed part.</param>
/// <param name="Full">What the full list took.</param>
/// <param name="Candidate">What the build under test took.</param>
/// <param name="Components">Its components with the full list.</param>
/// <param name="Comparison">What differs.</param>
/// <param name="Error">What the page builder threw on both sides, else null.</param>
internal sealed record PageCompareResult(string Code, IReadOnlyList<string> Groups, PageSideCost Full, PageSideCost Candidate, int Components,
    PageComparison Comparison, string? Error)
{
    /// <summary>One word for the page's outcome: <c>different</c>, <c>random</c>, <c>failed</c> or <c>same</c>.</summary>
    public string Outcome => Comparison.Different.Count > 0 ? "different" : Comparison.Unstable.Count > 0 ? "random" : Error is not null ? "failed" : "same";
}

/// <summary>The results of a page comparison and its report file (pure): <c>key=value</c> lines, invariant numbers, times in ms.</summary>
internal sealed class PageCompareReport
{
    private readonly List<PageCompareResult> results = new();

    /// <summary>Facts about the run for the top of the file (name, value), in order.</summary>
    public List<(string Name, string Value)> Header { get; } = new();

    /// <summary>Pages that were not compared: code and reason.</summary>
    public List<(string Code, string Reason)> Skipped { get; } = new();

    public IReadOnlyList<PageCompareResult> Results => results;

    /// <summary>Pages with lost or wrong content.</summary>
    public int Different => results.Count(r => r.Comparison.Different.Count > 0);

    /// <summary>Pages that only differ where the full list is random too.</summary>
    public int Random => results.Count(r => r.Outcome == "random");

    /// <summary>Pages neither side could build, for the same reason.</summary>
    public int Failed => results.Count(r => r.Outcome == "failed");

    public void Add(PageCompareResult result) => results.Add(result ?? throw new ArgumentNullException(nameof(result)));

    /// <summary>The median (nearest rank) build time of both sides; 0 without results.</summary>
    public (double Full, double Candidate) MedianMs
        => (Percentile(results.Select(r => r.Full.Ms), 50), Percentile(results.Select(r => r.Candidate.Ms), 50));

    /// <summary>The report file's text.</summary>
    public string Format()
    {
        var sb = new StringBuilder();
        sb.Append("EvenBetterHandbook page comparison\n");
        foreach ((string name, string value) in Header)
        {
            sb.Append(name).Append('=').Append(OneLine(value)).Append('\n');
        }
        sb.Append("compared=").Append(N(results.Count)).Append(" same=").Append(N(results.Count - Different - Random - Failed))
            .Append(" different=").Append(N(Different)).Append(" random=").Append(N(Random)).Append(" failed=").Append(N(Failed))
            .Append(" skipped=").Append(N(Skipped.Count)).Append('\n');
        FormatTimes(sb);
        FormatLists(sb);
        FormatDifferences(sb, "Differences: content the candidate list loses or changes", r => r.Comparison.Different);
        FormatDifferences(sb, "Random content: differs, but so does the page when the full list builds it again", r => r.Comparison.Unstable);
        Heading(sb, "Pages neither list could build (the same error on both sides)");
        foreach (PageCompareResult result in results.Where(r => r.Error is not null && r.Comparison.Same))
        {
            sb.Append("page=").Append(result.Code).Append(" error=").Append(OneLine(result.Error!)).Append('\n');
        }
        Heading(sb, "Skipped pages");
        foreach ((string code, string reason) in Skipped)
        {
            sb.Append("page=").Append(code).Append(" reason=").Append(OneLine(reason)).Append('\n');
        }
        Heading(sb, "Pages, slowest first");
        foreach (PageCompareResult r in results.OrderByDescending(r => r.Full.Ms).ThenBy(r => r.Code, StringComparer.Ordinal))
        {
            sb.Append("page=").Append(r.Code).Append(" outcome=").Append(r.Outcome).Append(" fullMs=").Append(Ms(r.Full.Ms))
                .Append(" candidateMs=").Append(Ms(r.Candidate.Ms)).Append(" fullStacks=").Append(N(r.Full.Stacks)).Append(" candidateStacks=")
                .Append(N(r.Candidate.Stacks)).Append(" fullRecipes=").Append(N(r.Full.Recipes)).Append(" candidateRecipes=").Append(N(r.Candidate.Recipes))
                .Append(" stackReason=").Append(r.Candidate.StackReason).Append(" recipeReason=").Append(r.Candidate.RecipeReason).Append(" components=").Append(N(r.Components)).Append(" groups=")
                .Append(r.Groups.Count == 0 ? "-" : string.Join(",", r.Groups)).Append('\n');
        }
        return sb.ToString();
    }

    private void FormatTimes(StringBuilder sb)
    {
        Heading(sb, "Page build times (ms)");
        Times(sb, "side=full", results.Select(r => r.Full.Ms));
        Times(sb, "side=candidate", results.Select(r => r.Candidate.Ms));
        foreach (IGrouping<string, PageCompareResult> group in results.SelectMany(r => r.Groups.DefaultIfEmpty("mixed").Select(g => (g, r)))
                     .GroupBy(p => p.g, p => p.r, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            Times(sb, "side=full group=" + group.Key, group.Select(r => r.Full.Ms));
            Times(sb, "side=candidate group=" + group.Key, group.Select(r => r.Candidate.Ms));
        }
        Heading(sb, "Build time per section (ms), largest first");
        foreach (string section in results.SelectMany(r => r.Full.SectionMs.Keys.Concat(r.Candidate.SectionMs.Keys)).Distinct(StringComparer.Ordinal)
                     .OrderByDescending(s => results.Sum(r => r.Full.SectionMs.GetValueOrDefault(s))).ThenBy(s => s, StringComparer.Ordinal))
        {
            Times(sb, "section=" + section + " side=full", results.Select(r => r.Full.SectionMs.GetValueOrDefault(section)));
            Times(sb, "section=" + section + " side=candidate", results.Select(r => r.Candidate.SectionMs.GetValueOrDefault(section)));
        }
    }

    private void FormatLists(StringBuilder sb)
    {
        Heading(sb, "Stack list lengths");
        Lengths(sb, results.Select(r => r.Full.Stacks), results.Select(r => r.Candidate.Stacks));
        sb.Append("pagesWithFullList=").Append(N(results.Count(r => r.Candidate.Stacks >= r.Full.Stacks))).Append('\n');
        sb.Append("pagesWithFullSections=").Append(N(results.Count(r => r.Candidate.FullSections > 0))).Append('\n');
        Heading(sb, "Grid recipes \"Created by\" looked through");
        Lengths(sb, results.Select(r => r.Full.Recipes).OfType<int>(), results.Select(r => r.Candidate.Recipes).OfType<int>());
        Heading(sb, "Why pages of the candidate got a full list (None: they did not)");
        Reasons(sb, "stacks", results.Select(r => r.Candidate.StackReason));
        Reasons(sb, "recipes", results.Where(r => r.Candidate.Recipes is not null).Select(r => r.Candidate.RecipeReason));
    }

    private static void Lengths(StringBuilder sb, IEnumerable<int> full, IEnumerable<int> candidate)
    {
        foreach ((string side, IEnumerable<int> sizes) in new[] { ("full", full), ("candidate", candidate) })
        {
            List<double> values = sizes.Select(s => (double)s).ToList();
            sb.Append("side=").Append(side).Append(" median=").Append(N((int)Percentile(values, 50))).Append(" p95=")
                .Append(N((int)Percentile(values, 95))).Append(" max=").Append(N((int)Percentile(values, 100))).Append('\n');
        }
    }

    private static void Reasons(StringBuilder sb, string list, IEnumerable<PageFullListReason> reasons)
    {
        foreach (IGrouping<PageFullListReason, PageFullListReason> group in reasons.GroupBy(r => r).OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
        {
            sb.Append("list=").Append(list).Append(" reason=").Append(group.Key).Append(" pages=").Append(N(group.Count())).Append('\n');
        }
    }

    private void FormatDifferences(StringBuilder sb, string title, Func<PageCompareResult, IReadOnlyList<PageSectionDifference>> pick)
    {
        Heading(sb, title);
        foreach (PageCompareResult result in results)
        {
            foreach (PageSectionDifference d in pick(result))
            {
                sb.Append("page=").Append(result.Code).Append(" section=").Append(d.Section).Append(" fullComponents=").Append(N(d.FullCount))
                    .Append(" candidateComponents=").Append(N(d.CandidateCount)).Append(" orderOnly=").Append(d.OrderOnly ? "true" : "false")
                    .Append('\n');
                foreach (string detail in d.Details)
                {
                    sb.Append("    ").Append(OneLine(detail)).Append('\n');
                }
            }
        }
    }

    private static void Heading(StringBuilder sb, string title) => sb.Append("\n== ").Append(title).Append(" ==\n");

    private static void Times(StringBuilder sb, string what, IEnumerable<double> times)
    {
        List<double> values = times.ToList();
        sb.Append(what).Append(" pages=").Append(N(values.Count)).Append(" median=").Append(Ms(Percentile(values, 50))).Append(" p95=")
            .Append(Ms(Percentile(values, 95))).Append(" max=").Append(Ms(Percentile(values, 100))).Append(" total=").Append(Ms(values.Sum()))
            .Append('\n');
    }

    private static double Percentile(IEnumerable<double> values, double percentile)
    {
        List<float> sorted = values.Select(v => (float)v).Order().ToList();
        return HandbookFrameStats.Percentile(CollectionsMarshal.AsSpan(sorted), percentile);
    }

    private static string OneLine(string text)
        => text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string N(int? value) => value is { } known ? N(known) : "-";

    private static string Ms(double value) => HandbookTimingFormat.Ms(value);
}
