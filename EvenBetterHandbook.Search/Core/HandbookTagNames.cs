using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The load-independent text of collectible tags (pure; TODO-0035). The game's tag registry numbers tags in registration order, which
/// differs between server starts, so a key that persists across loads must name tags, not number them. Made from a handle-to-name table
/// (built once per key from the client's collectible tag registry); <see cref="Set"/> and <see cref="Condition"/> turn handles into
/// canonical text: names sorted ordinally, so the same tags give the same text whatever their handles. Real tag names never contain the
/// format's punctuation; a name that does is escaped (<see cref="Escape"/>), so the text stays unambiguous. A handle without a name (it
/// should not happen) is written as <c>#&lt;handle&gt;</c> and counted in <see cref="Unknown"/>. Not thread safe.
/// <para>
/// Format. A tag set: its names, escaped, sorted ordinally, joined by ',' (empty set: ""), e.g. <c>hide,leather</c>. One condition of a
/// tag condition: <c>[required]</c>, or <c>[required!forbidden]</c> when it forbids tags. A tag condition: <c>none</c> without conditions
/// (it matches everything), else <c>any(...)</c> (disjunctive: one condition must hold) or <c>all(...)</c> (conjunctive: every condition
/// must hold) around its conditions sorted ordinally and joined by ';', e.g. <c>all([hide,leather!fur];[metal])</c>. Sorting the
/// conditions keeps the meaning: matching evaluates them as an unordered any / all without side effects.
/// </para>
/// </summary>
internal sealed class HandbookTagNames
{
    /// <summary>The characters a tag name is escaped for (each gets a '\' before it).</summary>
    private static readonly char[] Special = { '\\', ',', ';', '!', '#', '[', ']', '(', ')' };

    private readonly IReadOnlyDictionary<ushort, string> names;
    private readonly List<string> tokens = new();

    /// <summary>Names tags by <paramref name="names"/> (handle to name).</summary>
    public HandbookTagNames(IReadOnlyDictionary<ushort, string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        this.names = names;
    }

    /// <summary>Handles without a name met so far (each occurrence counts).</summary>
    public int Unknown { get; private set; }

    /// <summary>The canonical text of the tag set <paramref name="handles"/> (any order; duplicates are kept).</summary>
    public string Set(ReadOnlySpan<ushort> handles)
    {
        if (handles.IsEmpty)
        {
            return "";
        }
        tokens.Clear();
        foreach (ushort handle in handles)
        {
            tokens.Add(Name(handle));
        }
        tokens.Sort(StringComparer.Ordinal);
        return string.Join(",", tokens);
    }

    /// <summary>
    /// The canonical text of a tag condition: <paramref name="conditions"/> (null: none, matches everything; else each with its
    /// required and forbidden handles) and whether it is disjunctive.
    /// </summary>
    public string Condition(IReadOnlyList<(ushort[]? Required, ushort[]? Forbidden)>? conditions, bool disjunctive)
    {
        if (conditions is null)
        {
            return "none";
        }
        var texts = new List<string>(conditions.Count);
        foreach ((ushort[]? required, ushort[]? forbidden) in conditions)
        {
            string forbid = Set(forbidden);
            texts.Add("[" + Set(required) + (forbid.Length == 0 ? "" : "!" + forbid) + "]");
        }
        texts.Sort(StringComparer.Ordinal);
        return (disjunctive ? "any(" : "all(") + string.Join(";", texts) + ")";
    }

    /// <summary>A tag name with a '\' before every character the format uses (<c>\ , ; ! # [ ] ( )</c>).</summary>
    public static string Escape(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.IndexOfAny(Special) < 0)
        {
            return name;
        }
        var sb = new StringBuilder(name.Length + 4);
        foreach (char c in name)
        {
            if (Array.IndexOf(Special, c) >= 0)
            {
                sb.Append('\\');
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private string Name(ushort handle)
    {
        if (names.TryGetValue(handle, out string? name) && name is not null)
        {
            return Escape(name);
        }
        Unknown++;
        return "#" + handle.ToString(CultureInfo.InvariantCulture);
    }
}
