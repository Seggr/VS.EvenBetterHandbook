using System;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The shape of every EvenBetterHandbook log line (used by <c>HandbookLog</c>): exactly one <see cref="Prefix"/>, and a message logged
/// without arguments printed verbatim. The game passes every log call through <c>string.Format</c> and silently drops a line whose
/// format has a stray brace, so a message without arguments gets its braces doubled. Pure.
/// </summary>
public static class HandbookLogFormat
{
    /// <summary>The one prefix of every line: the modinfo name (the game's <c>Mod.Logger</c> would add <c>[evenbetterhandbook] </c>).</summary>
    public const string Prefix = "[EvenBetterHandbook] ";

    /// <summary>
    /// The format string to hand the game's raw logger: <paramref name="format"/> with exactly one <see cref="Prefix"/> (a message that
    /// already starts with it keeps that one) and, when <paramref name="hasArgs"/> is false, every <c>{</c> / <c>}</c> doubled so the text
    /// prints as it is. Null is an empty message.
    /// </summary>
    public static string Line(string? format, bool hasArgs)
    {
        string text = format ?? "";
        if (!hasArgs)
        {
            text = text.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
        }
        return text.StartsWith(Prefix, StringComparison.Ordinal) ? text : Prefix + text;
    }
}
