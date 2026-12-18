using System;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The codes and labels of the categories and search scopes other mods register through the public API (contract 3:
/// <c>HandbookApi.RegisterCategory</c> / <c>RegisterSearchScope</c>), pure. A registered code is namespaced so it can never collide with a
/// creative tab code, a mod category (<c>"mod:" + modid</c>), a built-in scope (<c>all</c>, <c>title</c>, <c>components</c>, <c>body</c>)
/// or another mod's code: <c>"custom:" + ownerModId + ":" + code</c> (<see cref="Make"/>).
/// </summary>
public static class HandbookCustomCodes
{
    /// <summary>The prefix of every registered category and scope code.</summary>
    public const string Prefix = "custom:";

    /// <summary>
    /// The full code of the category / scope <paramref name="code"/> registered by <paramref name="ownerModId"/>:
    /// <c>"custom:" + owner + ":" + code</c>, both trimmed. A <paramref name="code"/> that already is that full code (same owner) is
    /// returned as it is, so passing a code read back from <c>GetCategories</c> / <c>GetSearchScopes</c> does not nest the prefix.
    /// Ordinal, case kept.
    /// </summary>
    /// <exception cref="ArgumentException">The owner is null / blank or holds <c>':'</c> or whitespace; the code is null / blank, holds
    /// whitespace, or is the owner's prefix alone (<c>"custom:" + owner + ":"</c>, nothing after it).</exception>
    public static string Make(string? ownerModId, string? code)
    {
        string owner = (ownerModId ?? "").Trim();
        if (owner.Length == 0 || owner.Contains(':') || HasWhitespace(owner))
        {
            throw new ArgumentException("A registered category or search scope needs the owner's mod id (no ':' and no whitespace).", nameof(ownerModId));
        }
        string local = (code ?? "").Trim();
        if (local.Length == 0 || HasWhitespace(local))
        {
            throw new ArgumentException("A registered category or search scope code must not be empty or hold whitespace.", nameof(code));
        }
        string ownPrefix = Prefix + owner + ":";
        if (local.StartsWith(ownPrefix, StringComparison.Ordinal))
        {
            if (local.Length == ownPrefix.Length)
            {
                throw new ArgumentException("A registered category or search scope code must not be empty after its \"custom:<owner>:\" prefix.", nameof(code));
            }
            return local;
        }
        return ownPrefix + local;
    }

    /// <summary>Whether <paramref name="code"/> is a registered (custom) code: <c>"custom:"</c> followed by something (ordinal).</summary>
    public static bool IsCustom(string? code) => code is not null && code.Length > Prefix.Length && code.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The label of a registration: <paramref name="raw"/> as it is, or, starting with <c>@</c>, the translation of the lang key after it
    /// (<paramref name="translate"/> returns null when there is none: the key itself is shown); <c>@@</c> escapes a literal <c>@</c>.
    /// Null / blank (or a blank result) gives <paramref name="fallback"/>. Never throws for a throwing <paramref name="translate"/> (the
    /// key is shown).
    /// </summary>
    public static string Label(string? raw, Func<string, string?>? translate, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }
        string text = raw.Trim();
        if (text[0] != HandbookKeywords.LangKeyPrefix)
        {
            return text;
        }
        if (text.Length > 1 && text[1] == HandbookKeywords.LangKeyPrefix)
        {
            return text.Substring(1);
        }
        string key = text.Substring(1).Trim();
        if (key.Length == 0)
        {
            return fallback;
        }
        string? translated = null;
        try
        {
            translated = translate?.Invoke(key);
        }
        catch (Exception)
        {
            translated = null;
        }
        return string.IsNullOrWhiteSpace(translated) ? key : translated.Trim();
    }

    private static bool HasWhitespace(string text)
    {
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                return true;
            }
        }
        return false;
    }
}
