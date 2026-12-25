using System;
using System.Globalization;
using System.Text;

namespace EvenBetterHandbook.Core;

/// <summary>What one load of the page index did (<see cref="HandbookTimingFormat.PageIndex"/>).</summary>
/// <param name="Items">Items and blocks with handbook stacks.</param>
/// <param name="Stacks">Handbook stacks.</param>
/// <param name="Restored">Items whose facts came from disk.</param>
/// <param name="Recomputed">Items whose facts were read from the game.</param>
/// <param name="UnknownStacks">Stacks on every page because something about them is not known.</param>
/// <param name="AlwaysStacks">Stacks on every page, those included.</param>
/// <param name="Ingredients">Wildcard and tag ingredients.</param>
/// <param name="Matched">Of those, the ones matched against every item (the others came from disk).</param>
/// <param name="Tests">How often an item was asked whether it fits an ingredient.</param>
/// <param name="Recipes">Grid recipes.</param>
public sealed record HandbookPageIndexCounts(int Items, int Stacks, int Restored, int Recomputed, int UnknownStacks, int AlwaysStacks,
    int Ingredients, int Matched, int Tests, int Recipes);

/// <summary>What a build took over from disk and what it made itself (<see cref="HandbookTimingFormat.Resume"/>).</summary>
/// <param name="State">What the context directory said of the build before: <c>unfinished</c>, <c>complete</c> or <c>unknown</c>.</param>
/// <param name="Pages">Item pages taken over from an unfinished build.</param>
/// <param name="PagesCached">Item pages from the finished cache.</param>
/// <param name="PagesBuilt">Item pages built.</param>
/// <param name="Names">Names taken over from an unfinished build.</param>
/// <param name="NamesBuilt">Names read from the game.</param>
/// <param name="Ingredients">Recipe ingredients whose matches an unfinished build had.</param>
/// <param name="IngredientsCached">Recipe ingredients whose matches the finished cache had.</param>
/// <param name="IngredientsBuilt">Recipe ingredients matched against every stack.</param>
public sealed record HandbookResumeCounts(string State, int Pages, int PagesCached, int PagesBuilt, int Names, int NamesBuilt, int Ingredients,
    int IngredientsCached, int IngredientsBuilt);

/// <summary>
/// The structured load-timing log lines (config <c>LogLoadTimings</c>), one metric per line, stable and grep-able, parsed by
/// <c>tools/Get-LoadTimings.ps1</c>. Format version <see cref="Version"/>; every value is a single token (no spaces, no <c>=</c>),
/// numbers use the invariant culture, a missing value is <c>-</c>. Pure.
/// <code>
/// [EBH-Timing] v=1 mode=vanilla|ebh ebh=&lt;version&gt; cache=cold|warm|resumed|off|pending metric=&lt;name&gt; ms=&lt;n&gt; sinceBuildMs=&lt;n|-&gt; pages=&lt;n|-&gt; [durMs=&lt;n&gt;] [src=&lt;token&gt;]
/// [EBH-Timing] v=1 mode=.. ebh=.. cache=.. metric=pageIndex ms=.. sinceBuildMs=.. pages=&lt;items&gt; stacks=.. restored=.. recomputed=.. unknown=.. always=.. ingredients=.. matched=.. tests=.. recipes=..
/// [EBH-Timing] v=1 mode=.. ebh=.. cache=.. metric=resume ms=.. sinceBuildMs=.. pages=&lt;from an unfinished build&gt; state=unfinished|complete|unknown pagesCached=.. pagesBuilt=.. names=.. namesBuilt=.. ingredients=.. ingredientsCached=.. ingredientsBuilt=..
/// [EBH-Timing] v=1 mode=.. ebh=.. cache=.. metric=frames ms=&lt;window&gt; count=.. p50=.. p95=.. p99=.. max=.. over33=.. over50=.. first=.. end=ready|incomplete|cap|left
/// </code>
/// The page-open lines (config <c>LogPageTimings</c>, <see cref="PageOpen"/>) have a tag of their own, so the load-timing tool skips them:
/// <code>
/// [EBH-Page] v=1 mode=vanilla|ebh ebh=&lt;version&gt; page=&lt;code&gt; class=&lt;type&gt; ms=&lt;n&gt; build=&lt;n&gt; layout=&lt;n&gt; draw=&lt;n&gt; other=&lt;n&gt; components=&lt;n|-&gt; stacks=&lt;n|-&gt;
/// </code>
/// </summary>
public static class HandbookTimingFormat
{
    /// <summary>The tag every load-timing line starts with.</summary>
    public const string Tag = "[EBH-Timing]";

    /// <summary>The line format version (<c>v=</c>); bump on any incompatible change.</summary>
    public const int Version = 1;

    /// <summary>A metric line: <paramref name="ms"/> since the world's LevelFinalize, <paramref name="sinceBuildMs"/> since
    /// EvenBetterHandbook's build started (null: <c>-</c>), <paramref name="pages"/> (null: <c>-</c>), an optional duration
    /// <paramref name="durationMs"/> (<c>durMs=</c>: the time the measured work itself took, e.g. a stage's work or a worker's time; left
    /// out when null; an optional field of format 1, readers ignore fields they do not know) and an optional <paramref name="source"/> field
    /// (<c>src=</c>, left out when null).</summary>
    public static string Metric(string mode, string ebhVersion, string cache, string metric, long ms, long? sinceBuildMs, int? pages,
        string? source = null, long? durationMs = null)
    {
        StringBuilder sb = Head(mode, ebhVersion, cache, metric);
        sb.Append(" ms=").Append(ms.ToString(CultureInfo.InvariantCulture));
        sb.Append(" sinceBuildMs=").Append(sinceBuildMs is { } b ? b.ToString(CultureInfo.InvariantCulture) : "-");
        sb.Append(" pages=").Append(pages is { } p ? p.ToString(CultureInfo.InvariantCulture) : "-");
        if (durationMs is { } d)
        {
            sb.Append(" durMs=").Append(d.ToString(CultureInfo.InvariantCulture));
        }
        if (source is not null)
        {
            sb.Append(" src=").Append(Token(source));
        }
        return sb.ToString();
    }

    /// <summary>
    /// The page index's line, once it is ready: the metric fields (<c>pages=</c>: the items and blocks it knows), then
    /// <paramref name="counts"/>. An optional line of format 1: readers ignore fields they do not know.
    /// </summary>
    public static string PageIndex(string mode, string ebhVersion, string cache, long ms, long? sinceBuildMs, HandbookPageIndexCounts counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        var sb = new StringBuilder(Metric(mode, ebhVersion, cache, "pageIndex", ms, sinceBuildMs, counts.Items), 320);
        foreach ((string name, int value) in new[]
        {
            ("stacks", counts.Stacks), ("restored", counts.Restored), ("recomputed", counts.Recomputed), ("unknown", counts.UnknownStacks),
            ("always", counts.AlwaysStacks), ("ingredients", counts.Ingredients), ("matched", counts.Matched), ("tests", counts.Tests),
            ("recipes", counts.Recipes),
        })
        {
            sb.Append(' ').Append(name).Append('=').Append(value.ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>
    /// The line that says how much of a build came from disk, once the build ended: the metric fields (<c>pages=</c>: the item pages an
    /// unfinished build had saved), then the rest of <paramref name="counts"/>. An optional line of format 1.
    /// </summary>
    public static string Resume(string mode, string ebhVersion, string cache, long ms, long? sinceBuildMs, HandbookResumeCounts counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        var sb = new StringBuilder(Metric(mode, ebhVersion, cache, "resume", ms, sinceBuildMs, counts.Pages), 320);
        sb.Append(" state=").Append(Token(counts.State));
        foreach ((string name, int value) in new[]
        {
            ("pagesCached", counts.PagesCached), ("pagesBuilt", counts.PagesBuilt), ("names", counts.Names), ("namesBuilt", counts.NamesBuilt),
            ("ingredients", counts.Ingredients), ("ingredientsCached", counts.IngredientsCached), ("ingredientsBuilt", counts.IngredientsBuilt),
        })
        {
            sb.Append(' ').Append(name).Append('=').Append(value.ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>The frame-time line: <paramref name="windowMs"/> (sampling window from LevelFinalize), the summary, the first frame after
    /// LevelFinalize (<paramref name="firstMs"/>) and why sampling ended (<paramref name="end"/>).</summary>
    public static string Frames(string mode, string ebhVersion, string cache, long windowMs, HandbookFrameSummary summary, double firstMs,
        string end)
    {
        StringBuilder sb = Head(mode, ebhVersion, cache, "frames");
        sb.Append(" ms=").Append(windowMs.ToString(CultureInfo.InvariantCulture));
        sb.Append(" count=").Append(summary.Count.ToString(CultureInfo.InvariantCulture));
        sb.Append(" p50=").Append(Ms(summary.P50));
        sb.Append(" p95=").Append(Ms(summary.P95));
        sb.Append(" p99=").Append(Ms(summary.P99));
        sb.Append(" max=").Append(Ms(summary.Max));
        sb.Append(" over33=").Append(summary.Over33.ToString(CultureInfo.InvariantCulture));
        sb.Append(" over50=").Append(summary.Over50.ToString(CultureInfo.InvariantCulture));
        sb.Append(" first=").Append(Ms(firstMs));
        sb.Append(" end=").Append(Token(end));
        return sb.ToString();
    }

    /// <summary>The tag every page-open line starts with.</summary>
    public const string PageTag = "[EBH-Page]";

    /// <summary>The page-open line format version (<c>v=</c>); bump on any incompatible change.</summary>
    public const int PageVersion = 1;

    /// <summary>
    /// The line of one opened handbook page (times in ms, one decimal): <paramref name="buildMs"/> the page making its components
    /// (<c>ComposePage</c>), then the window's compose, <paramref name="composeMs"/>, of which <paramref name="layoutMs"/> placing the
    /// page's text (<c>layout=</c>) and <paramref name="drawMs"/> drawing it and uploading the texture (<c>draw=</c>); <c>other=</c> is
    /// the rest of the compose (the window's own frame, buttons and tabs) and <c>ms=</c> the sum of build and compose.
    /// <paramref name="components"/> and <paramref name="stacks"/> (the length of the stack list the page was built from, which the page index shortens): null gives <c>-</c>.
    /// </summary>
    public static string PageOpen(string mode, string ebhVersion, string? page, string? pageClass, double buildMs, double composeMs, double layoutMs,
        double drawMs, int? components, int? stacks)
    {
        var sb = new StringBuilder(200);
        sb.Append(PageTag).Append(" v=").Append(PageVersion.ToString(CultureInfo.InvariantCulture));
        sb.Append(" mode=").Append(Token(mode));
        sb.Append(" ebh=").Append(Token(ebhVersion));
        sb.Append(" page=").Append(Token(page));
        sb.Append(" class=").Append(Token(pageClass));
        sb.Append(" ms=").Append(Ms(buildMs + composeMs));
        sb.Append(" build=").Append(Ms(buildMs));
        sb.Append(" layout=").Append(Ms(layoutMs));
        sb.Append(" draw=").Append(Ms(drawMs));
        sb.Append(" other=").Append(Ms(Math.Max(0, composeMs - layoutMs - drawMs)));
        sb.Append(" components=").Append(components is { } c ? c.ToString(CultureInfo.InvariantCulture) : "-");
        sb.Append(" stacks=").Append(stacks is { } s ? s.ToString(CultureInfo.InvariantCulture) : "-");
        return sb.ToString();
    }

    /// <summary>
    /// <paramref name="value"/> as one token: whitespace, <c>=</c>, <c>{</c> and <c>}</c> become <c>_</c>; null, empty or blank gives
    /// <c>-</c>.
    /// </summary>
    public static string Token(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "-";
        }
        var sb = new StringBuilder(value.Length);
        foreach (char c in value.Trim())
        {
            sb.Append(char.IsWhiteSpace(c) || c is '=' or '{' or '}' ? '_' : c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// A metric name made of <paramref name="prefix"/>, a dot and <paramref name="id"/> (e.g. a Harmony owner id) reduced to the characters
    /// <c>[A-Za-z0-9._:-]</c> (any other becomes <c>_</c>; null or blank gives <c>-</c>), so it stays one token and a usable CSV column.
    /// </summary>
    public static string MetricName(string prefix, string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return prefix + ".-";
        }
        var sb = new StringBuilder(prefix.Length + 1 + id.Length).Append(prefix).Append('.');
        foreach (char c in id.Trim())
        {
            sb.Append(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or ':' or '-' ? c : '_');
        }
        return sb.ToString();
    }

    /// <summary>A duration in ms with one decimal (invariant); non-finite gives <c>-</c>.</summary>
    public static string Ms(double ms) => double.IsFinite(ms) ? ms.ToString("0.0", CultureInfo.InvariantCulture) : "-";

    private static StringBuilder Head(string mode, string ebhVersion, string cache, string metric)
    {
        var sb = new StringBuilder(160);
        sb.Append(Tag).Append(" v=").Append(Version.ToString(CultureInfo.InvariantCulture));
        sb.Append(" mode=").Append(Token(mode));
        sb.Append(" ebh=").Append(Token(ebhVersion));
        sb.Append(" cache=").Append(Token(cache));
        sb.Append(" metric=").Append(Token(metric));
        return sb;
    }
}
