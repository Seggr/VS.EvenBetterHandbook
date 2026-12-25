using System;
using System.Globalization;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookTimingFormat"/>: the exact metric and frames lines (nulls as <c>-</c>, optional <c>src=</c>, one decimal,
/// invariant culture also under de-DE), <see cref="HandbookTimingFormat.Token"/> and <see cref="HandbookTimingFormat.Ms"/>.
/// </summary>
public sealed class HandbookTimingFormatTests
{
    private static void UnderCulture(string name, Action action)
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        CultureInfo savedUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(name);
            CultureInfo.CurrentUICulture = new CultureInfo(name);
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
            CultureInfo.CurrentUICulture = savedUi;
        }
    }

    [Fact]
    public void TagAndVersionAreTheDocumentedOnes()
    {
        Assert.Equal("[EBH-Timing]", HandbookTimingFormat.Tag);
        Assert.Equal(1, HandbookTimingFormat.Version);
    }

    [Fact]
    public void MetricLineIsExact()
        => Assert.Equal(
            "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=cold metric=ready ms=1234 sinceBuildMs=567 pages=890",
            HandbookTimingFormat.Metric("ebh", "0.3.0", "cold", "ready", 1234, 567, 890));

    [Fact]
    public void MetricNullsRenderAsDash()
        => Assert.Equal(
            "[EBH-Timing] v=1 mode=vanilla ebh=0.3.0 cache=off metric=open ms=42 sinceBuildMs=- pages=-",
            HandbookTimingFormat.Metric("vanilla", "0.3.0", "off", "open", 42, null, null));

    [Fact]
    public void MetricSourceIsAppendedOnlyWhenGiven()
    {
        Assert.Equal(
            "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=warm metric=page ms=0 sinceBuildMs=0 pages=1 src=survival",
            HandbookTimingFormat.Metric("ebh", "0.3.0", "warm", "page", 0, 0, 1, "survival"));
        Assert.Equal(
            "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=warm metric=page ms=0 sinceBuildMs=0 pages=1",
            HandbookTimingFormat.Metric("ebh", "0.3.0", "warm", "page", 0, 0, 1, null));
        Assert.DoesNotContain("src=", HandbookTimingFormat.Metric("ebh", "0.3.0", "warm", "page", 0, 0, 1));
    }

    [Fact]
    public void MetricSourceIsTokenized()
    {
        Assert.EndsWith(" src=my_mod_x_y_", HandbookTimingFormat.Metric("ebh", "1", "cold", "m", 1, 2, 3, " my mod=x{y} "));
        // Non-null but blank: the field is still there, as "-".
        Assert.EndsWith(" pages=3 src=-", HandbookTimingFormat.Metric("ebh", "1", "cold", "m", 1, 2, 3, "   "));
        Assert.EndsWith(" pages=3 src=-", HandbookTimingFormat.Metric("ebh", "1", "cold", "m", 1, 2, 3, ""));
    }

    [Fact]
    public void MetricHeadFieldsAreTokenized()
        => Assert.Equal(
            "[EBH-Timing] v=1 mode=a_b ebh=- cache=x_y metric=m_n_ ms=-5 sinceBuildMs=-6 pages=-7",
            HandbookTimingFormat.Metric(" a b ", "  ", "x=y", "m{n}", -5, -6, -7));

    [Fact]
    public void MetricUsesTheInvariantCultureUnderGerman()
        => UnderCulture("de-DE", () => Assert.Equal(
            "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=cold metric=ready ms=1234567 sinceBuildMs=7654321 pages=12345",
            HandbookTimingFormat.Metric("ebh", "0.3.0", "cold", "ready", 1234567, 7654321, 12345)));

    private const string ExpectedFrames =
        "[EBH-Timing] v=1 mode=vanilla ebh=0.3.0 cache=warm metric=frames ms=15000 count=1200 p50=16.7 p95=33.3 p99=50.0 max=120.5"
        + " over33=3 over50=1 first=250.3 end=ready";

    private static string SampleFrames()
        => HandbookTimingFormat.Frames("vanilla", "0.3.0", "warm", 15000, new HandbookFrameSummary(1200, 16.66, 33.34, 50.04, 120.5, 3, 1),
            250.26, "ready");

    [Fact]
    public void FramesLineIsExact() => Assert.Equal(ExpectedFrames, SampleFrames());

    [Fact]
    public void FramesUsesTheInvariantCultureUnderGerman()
    {
        UnderCulture("de-DE", () =>
        {
            Assert.Equal(ExpectedFrames, SampleFrames());
            // Large values: no group separators, a dot as the decimal separator.
            Assert.Equal(
                "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=cold metric=frames ms=1234567 count=123456 p50=1234.5 p95=2345.6 p99=3456.7"
                + " max=12345.7 over33=10000 over50=2000 first=99999.9 end=cap",
                HandbookTimingFormat.Frames("ebh", "0.3.0", "cold", 1234567,
                    new HandbookFrameSummary(123456, 1234.5, 2345.6, 3456.7, 12345.67, 10000, 2000), 99999.91, "cap"));
        });
    }

    [Fact]
    public void FramesOfAnEmptySummary()
        => Assert.Equal(
            "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=pending metric=frames ms=0 count=0 p50=0.0 p95=0.0 p99=0.0 max=0.0 over33=0"
            + " over50=0 first=- end=incomplete",
            HandbookTimingFormat.Frames("ebh", "0.3.0", "pending", 0, default, double.NaN, "incomplete"));

    [Fact]
    public void FramesNonFiniteValuesAndBlankEndRenderAsDash()
        => Assert.Equal(
            "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=off metric=frames ms=10 count=1 p50=- p95=- p99=- max=- over33=0 over50=0"
            + " first=- end=-",
            HandbookTimingFormat.Frames("ebh", "0.3.0", "off", 10,
                new HandbookFrameSummary(1, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.NaN, 0, 0),
                double.PositiveInfinity, "  "));

    [Fact]
    public void FramesEndIsTokenized()
        => Assert.EndsWith(" end=left_early", HandbookTimingFormat.Frames("ebh", "1", "off", 1, default, 0, " left early "));

    [Theory]
    [InlineData(null, "-")]
    [InlineData("", "-")]
    [InlineData(" ", "-")]
    [InlineData("   ", "-")]
    [InlineData("\t\r\n", "-")]
    [InlineData("ok", "ok")]
    [InlineData("1.22.7-rc.1", "1.22.7-rc.1")]
    [InlineData("  trimmed  ", "trimmed")]
    [InlineData("a b", "a_b")]
    [InlineData("a=b", "a_b")]
    [InlineData("{x}", "_x_")]
    [InlineData("a\tb\nc", "a_b_c")]
    [InlineData("a b", "a_b")] // non-breaking space is whitespace
    [InlineData(" a = b ", "a___b")]
    [InlineData("k={v w}", "k__v_w_")]
    public void TokenReplacesSeparatorsAndTrims(string? value, string expected)
        => Assert.Equal(expected, HandbookTimingFormat.Token(value));

    [Theory]
    [InlineData(0.0, "0.0")]
    [InlineData(1.0, "1.0")]
    [InlineData(16.66, "16.7")]
    [InlineData(16.64, "16.6")]
    [InlineData(33.34, "33.3")]
    [InlineData(0.04, "0.0")]
    [InlineData(1234567.89, "1234567.9")]
    [InlineData(-2.04, "-2.0")]
    [InlineData(double.NaN, "-")]
    [InlineData(double.PositiveInfinity, "-")]
    [InlineData(double.NegativeInfinity, "-")]
    public void MsHasOneDecimalAndDashForNonFinite(double ms, string expected)
    {
        Assert.Equal(expected, HandbookTimingFormat.Ms(ms));
        UnderCulture("de-DE", () => Assert.Equal(expected, HandbookTimingFormat.Ms(ms)));
    }

    // ---- durMs ----

    [Fact]
    public void MetricDurationComesAfterPagesAndBeforeSource()
    {
        Assert.Equal(
            "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=warm metric=stage ms=10 sinceBuildMs=5 pages=3 durMs=7 src=survival",
            HandbookTimingFormat.Metric("ebh", "0.3.0", "warm", "stage", 10, 5, 3, "survival", 7));
        Assert.Equal(
            "[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=warm metric=stage ms=10 sinceBuildMs=- pages=- durMs=0",
            HandbookTimingFormat.Metric("ebh", "0.3.0", "warm", "stage", 10, null, null, durationMs: 0));
        Assert.EndsWith(" pages=3 durMs=-12", HandbookTimingFormat.Metric("ebh", "1", "cold", "m", 1, 2, 3, null, -12));
    }

    [Fact]
    public void MetricDurationIsOmittedWhenNull()
    {
        Assert.DoesNotContain("durMs=", HandbookTimingFormat.Metric("ebh", "0.3.0", "warm", "stage", 10, 5, 3, "survival", null));
        Assert.DoesNotContain("durMs=", HandbookTimingFormat.Metric("ebh", "0.3.0", "warm", "stage", 10, 5, 3));
        Assert.EndsWith(" pages=3 src=x", HandbookTimingFormat.Metric("ebh", "1", "cold", "m", 1, 2, 3, "x"));
    }

    [Fact]
    public void MetricDurationUsesTheInvariantCultureUnderGerman()
        => UnderCulture("de-DE", () => Assert.EndsWith(" durMs=1234567",
            HandbookTimingFormat.Metric("ebh", "1", "cold", "m", 1, 2, 3, null, 1234567)));

    // ---- PageOpen ----

    [Fact]
    public void PageOpenListsEveryPart()
        => Assert.Equal("[EBH-Page] v=1 mode=ebh ebh=0.3.1 page=item-hammer-copper class=GuiHandbookItemStackPage ms=200.0 build=150.0 layout=20.0 draw=25.0"
            + " other=5.0 components=42 stacks=16700",
            HandbookTimingFormat.PageOpen("ebh", "0.3.1", "item-hammer-copper", "GuiHandbookItemStackPage", 150, 50, 20, 25, 42, 16700));

    [Fact]
    public void PageOpenWithUnknownsStaysParsable()
    {
        string line = HandbookTimingFormat.PageOpen("ebh", "1", "odd code=x", null, 1, 2, 3, 4, null, null);
        Assert.Contains(" page=odd_code_x class=- ", line);
        Assert.Contains(" other=0.0 ", line);
        Assert.EndsWith(" components=- stacks=-", line);
    }

    [Fact]
    public void PageOpenLinesAreNotLoadTimingLines()
        // tools/Get-LoadTimings.ps1 takes every line with the load tag.
        => Assert.DoesNotContain(HandbookTimingFormat.Tag, HandbookTimingFormat.PageOpen("ebh", "1", "p", "c", 1, 2, 3, 4, 5, 6));

    [Fact]
    public void PageOpenUsesTheInvariantCultureUnderGerman()
        => UnderCulture("de-DE", () => Assert.Contains(" build=1.5 ", HandbookTimingFormat.PageOpen("ebh", "1", "p", "c", 1.5, 2, 0, 0, 1, 1)));

    // ---- MetricName ----

    [Theory]
    [InlineData("foreignPass", "mymod", "foreignPass.mymod")]
    [InlineData("foreignPass", "Com.Example:Mod-2_x.y", "foreignPass.Com.Example:Mod-2_x.y")]
    [InlineData("foreignPass", "my mod", "foreignPass.my_mod")]
    [InlineData("foreignPass", "a=b{c}/d\\e,f;g", "foreignPass.a_b_c__d_e_f_g")]
    [InlineData("foreignPass", "épée", "foreignPass._p_e")]
    [InlineData("foreignPass", "  trimmed  ", "foreignPass.trimmed")]
    [InlineData("foreignPass", "a\tb", "foreignPass.a_b")]
    [InlineData("foreignPass", null, "foreignPass.-")]
    [InlineData("foreignPass", "", "foreignPass.-")]
    [InlineData("foreignPass", "   ", "foreignPass.-")]
    [InlineData("foreignPass", "\t\r\n", "foreignPass.-")]
    [InlineData("", "x", ".x")]
    public void MetricNameKeepsOnlySafeCharacters(string prefix, string? id, string expected)
        => Assert.Equal(expected, HandbookTimingFormat.MetricName(prefix, id));

    [Fact]
    public void MetricNameIsOneTokenInAMetricLine()
    {
        string name = HandbookTimingFormat.MetricName("foreignPass", "odd id=x {y}");
        Assert.Equal(name, HandbookTimingFormat.Token(name));
        Assert.Contains(" metric=foreignPass.odd_id_x__y_ ms=", HandbookTimingFormat.Metric("ebh", "1", "cold", name, 1, 2, 3));
    }

    [Fact]
    public void ThePageIndexLineIsAMetricLineWithItsCounts()
        => Assert.Equal("[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=warm metric=pageIndex ms=1500 sinceBuildMs=1200 pages=2 stacks=3 restored=4 recomputed=5"
            + " unknown=6 always=7 ingredients=8 matched=9 tests=10 recipes=11",
            HandbookTimingFormat.PageIndex("ebh", "0.3.0", "warm", 1500, 1200, new HandbookPageIndexCounts(2, 3, 4, 5, 6, 7, 8, 9, 10, 11)));

    [Fact]
    public void TheResumeLineIsAMetricLineWithItsCounts()
        => Assert.Equal("[EBH-Timing] v=1 mode=ebh ebh=0.3.0 cache=warm metric=resume ms=1500 sinceBuildMs=1200 pages=2 state=unfinished pagesCached=3 pagesBuilt=4"
            + " names=5 namesBuilt=6 ingredients=7 ingredientsCached=8 ingredientsBuilt=9",
            HandbookTimingFormat.Resume("ebh", "0.3.0", "warm", 1500, 1200, new HandbookResumeCounts("unfinished", 2, 3, 4, 5, 6, 7, 8, 9)));
}
