using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EvenBetterHandbook.Search;

/// <summary>
/// Vanilla's handbook search text handling, ported exactly (VS 1.22.7: <c>StringUtil.ToSearchFriendly</c> and
/// <c>GuiDialog.RegexFromSearchText</c>): split on <c>\s+</c>, drop empty words, <c>ToSearchFriendly().Trim()</c> each, then
/// <c>Regex.Escape</c>; the words are OR-ed into one case-insensitive, culture-invariant alternation. Strict mode wraps each
/// alternative in <c>\b...\b</c>.
/// </summary>
public static class HandbookSearchText
{
    /// <summary>The options vanilla builds its search regex with (Compiled is a speed choice only, it changes no match).</summary>
    public const RegexOptions VanillaOptions =
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex WhitespaceSplit = new("\\s+", RegexOptions.Multiline);

    /// <summary>
    /// Vanilla <c>ToSearchFriendly</c>: FormD, drop non-spacing marks, replace « » " ( ) by a space, back to FormC. No trimming
    /// and no lower-casing.
    /// </summary>
    public static string ToSearchFriendly(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (c is '«' or '»' or '"' or '(' or ')')
            {
                sb.Append(' ');
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// The search words as vanilla uses them, before escaping: <c>Regex.Split(text, "\s+")</c>, empty words dropped, then
    /// <c>ToSearchFriendly().Trim()</c>. A word can come out empty (e.g. <c>"("</c>), which makes vanilla's alternation match
    /// everywhere, or contain a space (e.g. <c>"a(b"</c> → <c>"a b"</c>).
    /// </summary>
    public static IReadOnlyList<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WhitespaceSplit.Split(text)
            .Where(w => w != "")
            .Select(w => ToSearchFriendly(w).Trim())
            .ToArray();
    }

    /// <summary>The exact pattern vanilla builds: <c>(w1|w2|...)</c>, or <c>(\bw1\b|\bw2\b|...)</c> when strict.</summary>
    public static string Pattern(string text, bool strict)
    {
        return "(" + string.Join("|", Words(text).Select(w =>
        {
            string escaped = Regex.Escape(w);
            return strict ? "\\b" + escaped + "\\b" : escaped;
        })) + ")";
    }

    /// <summary>Vanilla's search regex for <paramref name="text"/>.</summary>
    public static Regex CreateRegex(string text, bool strict) => new(Pattern(text, strict), VanillaOptions);
}
