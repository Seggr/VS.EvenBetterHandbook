using System;
using System.Collections.Generic;
using System.Text;

namespace EvenBetterHandbook.Search;

/// <summary>
/// The recipe component index of one build (pure): per page code the names of what makes it ("made from": the ingredients and tools of
/// every recipe whose output is the page's item) and of what it makes ("used in": the outputs of every recipe that takes the page's item).
/// Filled by ONE thread (<see cref="AddRecipe"/>, <see cref="AddMadeFrom"/>, <see cref="AddUsedIn"/>), then only read
/// (<see cref="Text"/>, safe from any thread once published). Names are kept once per page and direction (ordinal), in first-seen order,
/// at most <see cref="MaxNamesPerDirection"/> each.
/// </summary>
public sealed class HandbookComponentIndex
{
    /// <summary>Most names kept per page and direction (a page used in thousands of recipes stays bounded).</summary>
    public const int MaxNamesPerDirection = 1000;

    private sealed class Names
    {
        public readonly List<string> MadeFrom = new();
        public readonly HashSet<string> MadeFromSeen = new(StringComparer.Ordinal);
        public readonly List<string> UsedIn = new();
        public readonly HashSet<string> UsedInSeen = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<string, Names> pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> texts = new(StringComparer.Ordinal);
    private bool frozen;

    /// <summary>Pages that have at least one component name.</summary>
    public int PageCount => pages.Count;

    /// <summary>Whether <see cref="Freeze"/> ran (no more names; <see cref="Text"/> is precomputed).</summary>
    public bool IsFrozen => frozen;

    /// <summary>
    /// One recipe: every page in <paramref name="outputPages"/> is made from every ingredient name, and every ingredient's pages are used
    /// in <paramref name="outputName"/>. Null / empty page codes and names are skipped. An ingredient without a name still links its pages
    /// to the output (and vice versa).
    /// </summary>
    public void AddRecipe(IEnumerable<string?> outputPages, string? outputName, IEnumerable<(IEnumerable<string?> Pages, string? Name)> ingredients)
    {
        ArgumentNullException.ThrowIfNull(outputPages);
        ArgumentNullException.ThrowIfNull(ingredients);
        var outputs = new List<string>();
        foreach (string? page in outputPages)
        {
            if (!string.IsNullOrEmpty(page) && !outputs.Contains(page))
            {
                outputs.Add(page);
            }
        }
        foreach ((IEnumerable<string?> ingredientPages, string? name) in ingredients)
        {
            foreach (string output in outputs)
            {
                AddMadeFrom(output, name);
            }
            if (ingredientPages is null)
            {
                continue;
            }
            foreach (string? page in ingredientPages)
            {
                AddUsedIn(page, outputName);
            }
        }
    }

    /// <summary><paramref name="pageCode"/> is made from something named <paramref name="name"/>.</summary>
    public void AddMadeFrom(string? pageCode, string? name) => Add(pageCode, name, madeFrom: true);

    /// <summary><paramref name="pageCode"/> is used in something named <paramref name="name"/>.</summary>
    public void AddUsedIn(string? pageCode, string? name) => Add(pageCode, name, madeFrom: false);

    /// <summary>The "made from" names of <paramref name="pageCode"/> (first-seen order; empty when none).</summary>
    public IReadOnlyList<string> MadeFrom(string pageCode)
        => pageCode is not null && pages.TryGetValue(pageCode, out Names? names) ? names.MadeFrom : Array.Empty<string>();

    /// <summary>The "used in" names of <paramref name="pageCode"/> (first-seen order; empty when none).</summary>
    public IReadOnlyList<string> UsedIn(string pageCode)
        => pageCode is not null && pages.TryGetValue(pageCode, out Names? names) ? names.UsedIn : Array.Empty<string>();

    /// <summary>
    /// The searchable component text of <paramref name="pageCode"/>: the "made from" names, then the "used in" names, each made search
    /// friendly (<see cref="HandbookSearchText.ToSearchFriendly"/>, like vanilla's page text), one per line; empty when the page has none.
    /// </summary>
    public string Text(string? pageCode)
    {
        if (string.IsNullOrEmpty(pageCode))
        {
            return "";
        }
        if (frozen)
        {
            return texts.TryGetValue(pageCode, out string? text) ? text : "";
        }
        return pages.TryGetValue(pageCode, out Names? names) ? Compose(names) : "";
    }

    /// <summary>Ends the filling: precomputes every page's <see cref="Text"/> (then safe to read from any thread). Idempotent.</summary>
    public HandbookComponentIndex Freeze()
    {
        if (!frozen)
        {
            foreach ((string code, Names names) in pages)
            {
                texts[code] = Compose(names);
            }
            frozen = true;
        }
        return this;
    }

    private void Add(string? pageCode, string? name, bool madeFrom)
    {
        if (frozen)
        {
            throw new InvalidOperationException("The component index is frozen.");
        }
        if (string.IsNullOrEmpty(pageCode) || string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        if (!pages.TryGetValue(pageCode, out Names? names))
        {
            names = new Names();
            pages[pageCode] = names;
        }
        List<string> list = madeFrom ? names.MadeFrom : names.UsedIn;
        HashSet<string> seen = madeFrom ? names.MadeFromSeen : names.UsedInSeen;
        if (list.Count < MaxNamesPerDirection && seen.Add(name))
        {
            list.Add(name);
        }
    }

    private static string Compose(Names names)
    {
        var sb = new StringBuilder();
        foreach (string name in names.MadeFrom)
        {
            sb.Append(HandbookSearchText.ToSearchFriendly(name)).Append('\n');
        }
        foreach (string name in names.UsedIn)
        {
            sb.Append(HandbookSearchText.ToSearchFriendly(name)).Append('\n');
        }
        return sb.Length == 0 ? "" : sb.ToString(0, sb.Length - 1);
    }
}

/// <summary>
/// Values looked up by the literal start of a wildcard code (pure): sorted keys (ordinal), so a pattern such as <c>plank-*</c> only has to
/// test the keys starting with <c>plank-</c>. Built once, then read-only (safe from any thread).
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
public sealed class HandbookPrefixIndex<T>
{
    private readonly string[] keys;
    private readonly T[] values;

    /// <summary>Sorts <paramref name="items"/> by key (ordinal; equal keys keep their input order). Null keys are skipped.</summary>
    public HandbookPrefixIndex(IEnumerable<(string Key, T Value)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = new List<(string Key, T Value, int Index)>();
        foreach ((string key, T value) in items)
        {
            if (key is not null)
            {
                list.Add((key, value, list.Count));
            }
        }
        list.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.Key, b.Key);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        });
        keys = new string[list.Count];
        values = new T[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            keys[i] = list[i].Key;
            values[i] = list[i].Value;
        }
    }

    /// <summary>The number of values.</summary>
    public int Count => keys.Length;

    /// <summary>Every value whose key starts with <paramref name="prefix"/> (ordinal), in key order; every value for an empty prefix.</summary>
    public IEnumerable<T> WithPrefix(string? prefix)
    {
        prefix ??= "";
        int lo = 0;
        int hi = keys.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (string.CompareOrdinal(keys[mid], prefix) < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        for (int i = lo; i < keys.Length && keys[i].StartsWith(prefix, StringComparison.Ordinal); i++)
        {
            yield return values[i];
        }
    }

    /// <summary>
    /// The literal start of a wildcard code path (pure): everything before the first wildcard or pattern character (<c>*</c>, <c>?</c>,
    /// <c>{</c>, <c>(</c>, <c>[</c>, <c>|</c>, <c>\</c>, <c>+</c>, <c>.</c>); empty for a regex code (starting with <c>@</c>) or null.
    /// Any code matching the pattern starts with it.
    /// </summary>
    public static string LiteralPrefix(string? pattern)
    {
        if (string.IsNullOrEmpty(pattern) || pattern[0] == '@')
        {
            return "";
        }
        int end = pattern.IndexOfAny(PatternChars);
        return end < 0 ? pattern : pattern.Substring(0, end);
    }

    private static readonly char[] PatternChars = { '*', '?', '{', '(', '[', '|', '\\', '+', '.' };
}
