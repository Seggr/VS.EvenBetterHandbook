using System;
using System.Collections.Generic;
using System.Text;
using EvenBetterHandbook.Search;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Search keywords / aliases of a page (API contract 3, <see cref="HandbookEntry.Keywords"/>), pure: the raw keywords of every source
/// (registered providers, <c>AddSearchKeywords</c>, the collectible attribute <c>handbook.searchKeywords</c>) are resolved
/// (<see cref="Resolve"/>: lang keys) and joined into the one indexed string (<see cref="Join"/>).
/// </summary>
public static class HandbookKeywords
{
    /// <summary>A keyword starting with this is a lang key (the rest), translated with the client's language: <c>"@mymod:keywords-copper"</c>.</summary>
    public const char LangKeyPrefix = '@';

    /// <summary>
    /// Resolves one raw keyword: <c>"@@text"</c> is the literal <c>"@text"</c>; <c>"@key"</c> is the translation of the lang key
    /// <c>key</c> (<paramref name="translate"/> returns null when there is none: the keyword is dropped), split at newlines and <c>;</c>
    /// so one translation can hold several keywords; anything else is the keyword itself. Null, empty and whitespace give nothing.
    /// Without <paramref name="translate"/>, lang keys are dropped. Never throws for a throwing <paramref name="translate"/> (dropped).
    /// </summary>
    public static IEnumerable<string> Resolve(string? raw, Func<string, string?>? translate)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            yield break;
        }
        string text = raw.Trim();
        if (text[0] != LangKeyPrefix)
        {
            yield return text;
            yield break;
        }
        if (text.Length > 1 && text[1] == LangKeyPrefix)
        {
            yield return text.Substring(1);
            yield break;
        }
        string key = text.Substring(1).Trim();
        if (key.Length == 0 || translate is null)
        {
            yield break;
        }
        string? translated;
        try
        {
            translated = translate(key);
        }
        catch (Exception)
        {
            translated = null;
        }
        if (string.IsNullOrWhiteSpace(translated))
        {
            yield break;
        }
        foreach (string part in translated.Split(new[] { '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                yield return part.Trim();
            }
        }
    }

    /// <summary>
    /// The indexed keyword string: every keyword made search friendly like vanilla's page text
    /// (<see cref="HandbookSearchText.ToSearchFriendly"/>), whitespace runs (newlines included) collapsed to one space, trimmed; empty ones
    /// dropped, duplicates (case-insensitive, ordinal) dropped keeping the first; one per line (<c>\n</c>), in order. Null or nothing
    /// left gives "".
    /// </summary>
    public static string Join(IEnumerable<string?>? keywords)
    {
        if (keywords is null)
        {
            return "";
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        foreach (string? keyword in keywords)
        {
            if (string.IsNullOrWhiteSpace(keyword))
            {
                continue;
            }
            string clean = Collapse(HandbookSearchText.ToSearchFriendly(keyword));
            if (clean.Length == 0 || !seen.Add(clean))
            {
                continue;
            }
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }
            sb.Append(clean);
        }
        return sb.ToString();
    }

    private static string Collapse(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space)
            {
                sb.Append(' ');
                space = false;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }
}
