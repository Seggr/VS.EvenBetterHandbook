using System;
using System.Globalization;
using System.Text;

namespace EvenBetterHandbook.Core;

/// <summary>Fitting a single line of text into a width (pure; the caller measures).</summary>
public static class HandbookTextFit
{
    /// <summary>The ellipsis appended to a cut line.</summary>
    public const string Ellipsis = "…";

    /// <summary>
    /// <paramref name="text"/> as one line no wider than <paramref name="maxWidth"/>: line breaks become spaces; when it is still too wide,
    /// the longest prefix (trailing white space trimmed) followed by <see cref="Ellipsis"/> that fits, or the empty string when not even
    /// the ellipsis fits. The cut separates neither a surrogate pair nor a letter from its marks (Thai, Arabic, Vietnamese).
    /// <paramref name="measure"/> gives the width of a string (same unit as <paramref name="maxWidth"/>); it is called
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

    /// <summary>
    /// <paramref name="text"/> with a space put into every run without white space that is longer than <paramref name="maxRun"/> characters,
    /// so that it can wrap there: after punctuation where the run has some, else between two characters. Only next to Chinese characters
    /// and full-width punctuation; Latin words, paths and codes stay whole.
    /// </summary>
    public static string BreakLongRuns(string text, int maxRun)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRun, 1);
        if (text.Length <= maxRun)
        {
            return text;
        }
        var result = new StringBuilder(text.Length + 8);
        int run = 0; // where the run starts; everything before it is in the result
        int afterPunctuation = -1;
        int anywhere = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                result.Append(text, run, i + 1 - run);
                run = i + 1;
                afterPunctuation = anywhere = -1;
                continue;
            }
            if (i > run && MayBreak(text[i - 1], text[i]))
            {
                anywhere = i;
                if (Closing.Contains(text[i - 1]))
                {
                    afterPunctuation = i;
                }
            }
            int cut = afterPunctuation >= 0 ? afterPunctuation : anywhere;
            if (i + 1 - run > maxRun && cut >= 0)
            {
                result.Append(text, run, cut - run).Append(' ');
                run = cut;
                afterPunctuation = anywhere = -1;
                i = cut - 1; // look at the rest again, as a new run
            }
        }
        return result.Append(text, run, text.Length - run).ToString();
    }

    /// <summary>Punctuation that must not start a line; a break goes after it.</summary>
    private const string Closing = "，。、；：？！）】》〉」』”’…,.;:?!)]}%";

    /// <summary>Punctuation that must not end a line.</summary>
    private const string Opening = "（【《〈「『“‘([{";

    private static bool MayBreak(char before, char after)
        => (IsWide(before) || IsWide(after)) && !Closing.Contains(after) && !Opening.Contains(before);

    /// <summary>Chinese characters, full-width punctuation and forms.</summary>
    private static bool IsWide(char c)
        => c is (>= '\u3000' and <= '\u303F') or (>= '\u3400' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFF00' and <= '\uFF60');

    private static string Cut(string line, int length)
    {
        while (length > 0 && length < line.Length && (char.IsHighSurrogate(line[length - 1]) || SitsOnTheLetterBefore(line[length])))
        {
            length--;
        }
        return line.Substring(0, length).TrimEnd() + Ellipsis;
    }

    /// <summary>A combining mark, or Thai SARA AM (U+0E33), which .NET calls a letter although half of it sits on the letter before.</summary>
    private static bool SitsOnTheLetterBefore(char c)
        => c == '\u0E33' || CharUnicodeInfo.GetUnicodeCategory(c)
            is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
}
