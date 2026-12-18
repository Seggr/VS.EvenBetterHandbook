using System;

namespace EvenBetterHandbook.Core;

/// <summary>Fitting a single line of text into a width (pure; the caller measures).</summary>
public static class HandbookTextFit
{
    /// <summary>The ellipsis appended to a cut line.</summary>
    public const string Ellipsis = "…";

    /// <summary>
    /// <paramref name="text"/> as one line no wider than <paramref name="maxWidth"/>: line breaks become spaces; when it is still too wide,
    /// the longest prefix (trailing white space trimmed) followed by <see cref="Ellipsis"/> that fits, or the empty string when not even
    /// the ellipsis fits. <paramref name="measure"/> gives the width of a string (same unit as <paramref name="maxWidth"/>); it is called
    /// O(log length) times. Null text is empty; NaN or a negative width fits nothing.
    /// </summary>
    public static string Ellipsize(string? text, double maxWidth, Func<string, double> measure)
    {
        ArgumentNullException.ThrowIfNull(measure);
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        string line = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        if (!(maxWidth >= 0))
        {
            return "";
        }
        if (measure(line) <= maxWidth)
        {
            return line;
        }
        if (measure(Ellipsis) > maxWidth)
        {
            return "";
        }
        // Largest prefix length whose cut fits (0 always fits: the ellipsis alone).
        int lo = 0;
        int hi = line.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (measure(Cut(line, mid)) <= maxWidth)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return Cut(line, lo);
    }

    private static string Cut(string line, int length)
    {
        // Never split a surrogate pair.
        if (length > 0 && length < line.Length && char.IsHighSurrogate(line[length - 1]))
        {
            length--;
        }
        return line.Substring(0, length).TrimEnd() + Ellipsis;
    }
}
