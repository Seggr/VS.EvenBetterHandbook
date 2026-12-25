using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace EvenBetterHandbook.Core;

/// <summary>What a page was built from, for its log line. Null: not asked, or not known.</summary>
/// <param name="Stacks">The stacks its sections got.</param>
/// <param name="AllStacks">The handbook's stacks.</param>
/// <param name="StacksWhy">Why it got all of them.</param>
/// <param name="FullSections">The sections that got all of them although the page did not.</param>
/// <param name="Recipes">The grid recipes "Created by" asked.</param>
/// <param name="RecipesWhy">Why it asked all of them.</param>
/// <param name="Outputs">Where the outputs of "Ingredient for" came from.</param>
/// <param name="Pies">The pie recipes "Ingredient for" asked.</param>
public sealed record HandbookPageSources(int? Stacks, int? AllStacks, string? StacksWhy = null, IReadOnlyCollection<string>? FullSections = null, int? Recipes = null,
    string? RecipesWhy = null, string? Outputs = null, int? Pies = null);

/// <summary>
/// The second log line of an opened page (config <c>LogPageTimings</c>): where the build time went and what the page was built from. Tokens
/// like those of <see cref="HandbookTimingFormat"/>. Pure.
/// <code>
/// [EBH-PageParts] v=1 page=&lt;code&gt; build=&lt;n&gt; link=&lt;n|-&gt; stacks=&lt;n|-&gt;/&lt;n|-&gt; stacksWhy=&lt;reason&gt; fullSections=&lt;names|-&gt; recipes=&lt;n|-&gt; recipesWhy=&lt;reason|-&gt;
///     outputs=&lt;token|-&gt; pies=&lt;n|-&gt; parts=&lt;section&gt;:&lt;ms&gt;,.. mods=&lt;owner&gt;@&lt;section&gt;:&lt;ms&gt;/&lt;calls&gt;,..
///     notTimed=&lt;owner&gt;,..|-
/// </code>
/// <c>mods</c> has other mods' patches on the page builder only. <c>notTimed</c> names the mods that also patch items, recipes or page codes:
/// their time there is in the section's time and in no entry of <c>mods</c>.
/// </summary>
public static class HandbookPagePartsLine
{
    /// <summary>The tag of the line.</summary>
    public const string Tag = "[EBH-PageParts]";

    /// <summary>The format version (<c>v=</c>); bump on any incompatible change.</summary>
    public const int Version = 1;

    /// <summary>Shorter work is not listed by name but in <c>rest</c>.</summary>
    private const double LeastMs = 0.1;

    /// <summary>The most entries of one list.</summary>
    private const int MostEntries = 16;

    /// <summary>The line of <paramref name="page"/>.</summary>
    /// <param name="page">The page's code.</param>
    /// <param name="buildMs">How long the page took to make its components.</param>
    /// <param name="linkMs">How long finding the page of the clicked stack took before that; null: no link was clicked.</param>
    /// <param name="sources">What it was built from.</param>
    /// <param name="times">Where the time went.</param>
    /// <param name="ticksPerMs">How many ticks of <paramref name="times"/> a millisecond has.</param>
    /// <param name="notTimed">Mods with patches whose time is not measured.</param>
    public static string Format(string? page, double buildMs, double? linkMs, HandbookPageSources sources, IReadOnlyList<PageTimeEntry> times, double ticksPerMs,
        IReadOnlyCollection<string>? notTimed = null)
    {
        var sb = new StringBuilder(400);
        sb.Append(Tag).Append(" v=").Append(Version.ToString(CultureInfo.InvariantCulture));
        sb.Append(" page=").Append(HandbookTimingFormat.Token(page));
        sb.Append(" build=").Append(Ms(buildMs));
        sb.Append(" link=").Append(linkMs is { } link ? Ms(link) : "-");
        sb.Append(" stacks=").Append(Number(sources.Stacks)).Append('/').Append(Number(sources.AllStacks));
        sb.Append(" stacksWhy=").Append(HandbookTimingFormat.Token(sources.StacksWhy));
        sb.Append(" fullSections=").Append(sources.FullSections is { Count: > 0 } full ? string.Join(",", full.OrderBy(s => s, StringComparer.Ordinal).Select(Name)) : "-");
        sb.Append(" recipes=").Append(Number(sources.Recipes));
        sb.Append(" recipesWhy=").Append(HandbookTimingFormat.Token(sources.RecipesWhy));
        sb.Append(" outputs=").Append(HandbookTimingFormat.Token(sources.Outputs));
        sb.Append(" pies=").Append(Number(sources.Pies));
        sb.Append(" parts=").Append(List(times.Where(t => t.Owner.Length == 0).Select(t => (Name(t.Part), t.Ticks / ticksPerMs, (int?)null))));
        sb.Append(" mods=").Append(List(times.Where(t => t.Owner.Length > 0).Select(t => (Name(t.Owner) + "@" + Name(t.Part), t.Ticks / ticksPerMs, (int?)t.Calls))));
        sb.Append(" notTimed=").Append(notTimed is { Count: > 0 } ? string.Join(",", notTimed.Select(Name)) : "-");
        return sb.ToString();
    }

    private static string List(IEnumerable<(string Name, double Ms, int? Calls)> entries)
    {
        List<(string Name, double Ms, int? Calls)> all = entries.OrderByDescending(e => e.Ms).ToList();
        int named = Math.Min(MostEntries, all.Count(e => e.Ms >= LeastMs));
        List<string> parts = all.Take(named).Select(e => e.Name + ":" + Ms(e.Ms) + (e.Calls is { } calls ? "/" + Number(calls) : "")).ToList();
        if (all.Count > named)
        {
            parts.Add("rest:" + Ms(all.Skip(named).Sum(e => e.Ms)));
        }
        return parts.Count > 0 ? string.Join(",", parts) : "-";
    }

    /// <summary>A name inside a list: one token without the list's own signs.</summary>
    private static string Name(string name)
    {
        var sb = new StringBuilder(HandbookTimingFormat.Token(name));
        foreach (char sign in ",:@/")
        {
            sb.Replace(sign, '_');
        }
        return sb.ToString();
    }

    private static string Number(int? number) => number?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private static string Ms(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);
}
