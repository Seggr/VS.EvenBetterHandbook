using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookTextFit.Ellipsize"/> with a fake measure (10 per UTF-16 char, so "…" is 10 wide): fitting, cutting with the
/// ellipsis, line breaks, bad widths and surrogate pairs.
/// </summary>
public sealed class HandbookTextFitTests
{
    private static double Measure(string s) => s.Length * 10.0;

    [Fact]
    public void EllipsisIsTheSingleCharacter() => Assert.Equal("…", HandbookTextFit.Ellipsis);

    [Theory]
    [InlineData("hello", 50.0)] // exactly fits
    [InlineData("hello", 51.0)]
    [InlineData("hello", 1000.0)]
    [InlineData("a", 10.0)]
    public void TextThatFitsIsUnchanged(string text, double width) => Assert.Equal(text, HandbookTextFit.Ellipsize(text, width, Measure));

    [Theory]
    [InlineData("hello world", 109.0, "hello wor…")] // the longest prefix that fits: "hello worl…" would be 110
    [InlineData("hello world", 100.0, "hello wor…")] // exactly 100
    [InlineData("hello world", 60.0, "hello…")]
    [InlineData("hello world", 49.0, "hel…")]
    [InlineData("hello world", 20.0, "h…")]
    [InlineData("hello world", 10.0, "…")] // only the ellipsis fits
    [InlineData("hello world", 19.9, "…")]
    public void TooWideTextIsCutWithTheEllipsis(string text, double width, string expected)
    {
        string fitted = HandbookTextFit.Ellipsize(text, width, Measure);
        Assert.Equal(expected, fitted);
        Assert.True(Measure(fitted) <= width, fitted);
    }

    [Theory]
    [InlineData("hello world", 70.0, "hello…")] // "hello " + "…" -> the trailing space is trimmed
    [InlineData("ab   cdefgh", 60.0, "ab…")] // "ab   " -> "ab"
    public void TrailingWhiteSpaceBeforeTheEllipsisIsTrimmed(string text, double width, string expected)
        => Assert.Equal(expected, HandbookTextFit.Ellipsize(text, width, Measure));

    // The scoped search placeholder ("Search in {tab}…") already ends with an ellipsis; 21 chars = 210 wide.
    private const string ScopedPlaceholder = "Search in Components…";

    [Theory]
    [InlineData(210.0, ScopedPlaceholder)] // fits exactly: unchanged, its own ellipsis kept
    [InlineData(209.0, "Search in Component…")] // the cut drops the placeholder's own ellipsis: never "……"
    [InlineData(150.0, "Search in Comp…")] // 14 chars + "…"
    [InlineData(110.0, "Search in…")] // "Search in " trimmed
    [InlineData(100.0, "Search in…")]
    [InlineData(70.0, "Search…")]
    [InlineData(10.0, "…")]
    public void LongScopedPlaceholderIsCutOnce(double width, string expected)
    {
        Assert.Equal(21, ScopedPlaceholder.Length);
        string fitted = HandbookTextFit.Ellipsize(ScopedPlaceholder, width, Measure);
        Assert.Equal(expected, fitted);
        Assert.True(Measure(fitted) <= width, fitted);
        Assert.DoesNotContain("……", fitted, StringComparison.Ordinal);
        Assert.EndsWith(HandbookTextFit.Ellipsis, fitted, StringComparison.Ordinal);
        Assert.StartsWith(fitted.Substring(0, fitted.Length - 1), ScopedPlaceholder, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(9.99)]
    [InlineData(5.0)]
    [InlineData(0.0)]
    public void TooNarrowEvenForTheEllipsisIsEmpty(double width) => Assert.Equal("", HandbookTextFit.Ellipsize("hello", width, Measure));

    [Fact]
    public void ZeroWidthStillFitsAnEmptyMeasure()
    {
        // A measure that says everything is 0 wide: the text fits even in 0.
        Assert.Equal("hello", HandbookTextFit.Ellipsize("hello", 0.0, _ => 0.0));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NullOrEmptyTextIsEmpty(string? text)
    {
        bool called = false;
        Assert.Equal("", HandbookTextFit.Ellipsize(text, 100.0, s => { called = true; return Measure(s); }));
        Assert.False(called);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1.0)]
    [InlineData(double.NegativeInfinity)]
    public void NaNOrNegativeWidthFitsNothing(double width)
    {
        Assert.Equal("", HandbookTextFit.Ellipsize("hello", width, Measure));
        Assert.Equal("", HandbookTextFit.Ellipsize("hello", width, _ => 0.0));
    }

    [Fact]
    public void PositiveInfinityFitsEverything()
        => Assert.Equal("hello world", HandbookTextFit.Ellipsize("hello world", double.PositiveInfinity, Measure));

    [Theory]
    [InlineData("a\nb", "a b")]
    [InlineData("a\r\nb", "a b")]
    [InlineData("a\rb", "a b")]
    [InlineData("a\n\nb", "a  b")]
    [InlineData("\na\r\n", " a ")]
    public void LineBreaksBecomeSpaces(string text, string expected)
        => Assert.Equal(expected, HandbookTextFit.Ellipsize(text, 1000.0, Measure));

    [Fact]
    public void LineBreaksBecomeSpacesBeforeCutting()
    {
        // "line one\r\nline two" -> "line one line two" (17 chars); at 100 the cut "line one " is trimmed: "line one…".
        string fitted = HandbookTextFit.Ellipsize("line one\r\nline two", 100.0, Measure);
        Assert.DoesNotContain('\n', fitted);
        Assert.DoesNotContain('\r', fitted);
        Assert.Equal("line one…", fitted);
    }

    [Fact]
    public void NeverSplitsASurrogatePair()
    {
        // "ab" + U+1F600 (two UTF-16 chars) + "cd": cutting after 3 chars would split the pair.
        string text = "ab\U0001F600cd";
        Assert.Equal(6, text.Length);
        for (double width = 10.0; width < Measure(text); width += 10.0)
        {
            string fitted = HandbookTextFit.Ellipsize(text, width, Measure);
            Assert.True(Measure(fitted) <= width, fitted);
            for (int i = 0; i < fitted.Length; i++)
            {
                if (char.IsHighSurrogate(fitted[i]))
                {
                    Assert.True(i + 1 < fitted.Length && char.IsLowSurrogate(fitted[i + 1]), "split pair at width " + width + ": " + fitted);
                }
                if (char.IsLowSurrogate(fitted[i]))
                {
                    Assert.True(i > 0 && char.IsHighSurrogate(fitted[i - 1]), "orphan low surrogate at width " + width + ": " + fitted);
                }
            }
        }
        // 40 fits 3 chars + "…": "ab" + high surrogate would split, so the cut steps back to "ab…".
        Assert.Equal("ab…", HandbookTextFit.Ellipsize(text, 40.0, Measure));
        // 50 fits 4 chars + "…": "ab" + the whole pair.
        Assert.Equal("ab\U0001F600…", HandbookTextFit.Ellipsize(text, 50.0, Measure));
    }

    [Fact]
    public void MeasureIsCalledLogarithmically()
    {
        string text = new string('x', 10000);
        int calls = 0;
        string fitted = HandbookTextFit.Ellipsize(text, 500.0, s => { calls++; return Measure(s); });
        Assert.Equal(new string('x', 49) + "…", fitted);
        Assert.InRange(calls, 1, 2 + 20); // whole line, ellipsis, ~log2(10000) = 14 probes
    }

    [Fact]
    public void NullMeasureThrows()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookTextFit.Ellipsize("hello", 100.0, null!));
        Assert.Throws<ArgumentNullException>(() => HandbookTextFit.Ellipsize(null, 100.0, null!));
    }

    [Fact]
    public void ResultNeverExceedsTheWidth()
    {
        var texts = new List<string> { "a", "hello world", "  spaced  out  ", "x y z w v u", "ab\U0001F600cd\U0001F600ef" };
        foreach (string text in texts)
        {
            for (double width = 0.0; width <= 200.0; width += 5.0)
            {
                string fitted = HandbookTextFit.Ellipsize(text, width, Measure);
                Assert.True(Measure(fitted) <= width, $"'{text}' at {width}: '{fitted}'");
                Assert.True(fitted == text || fitted.Length == 0 || fitted.EndsWith(HandbookTextFit.Ellipsis, StringComparison.Ordinal),
                    $"'{text}' at {width}: '{fitted}'");
            }
        }
    }
}
