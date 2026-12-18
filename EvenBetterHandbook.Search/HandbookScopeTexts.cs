using System;
using System.Collections.Generic;
using System.Text;

namespace EvenBetterHandbook.Search;

/// <summary>
/// The texts of one page for the custom search scopes (EvenBetterHandbook extension, API contract 3: <c>HandbookApi.RegisterSearchScope</c>),
/// by scope code (<c>"custom:" + owner + ":" + code</c>), pure and immutable with value equality (so a <see cref="HandbookEntry"/> holding
/// one still compares by value). Texts are made search friendly like the page text (<see cref="HandbookSearchText.ToSearchFriendly"/>);
/// empty texts are not kept.
/// </summary>
public sealed class HandbookScopeTexts : IEquatable<HandbookScopeTexts>
{
    private readonly (string Code, string Text)[] items;

    private HandbookScopeTexts((string Code, string Text)[] items) => this.items = items;

    /// <summary>No texts.</summary>
    public static HandbookScopeTexts Empty { get; } = new(Array.Empty<(string, string)>());

    /// <summary>
    /// The texts of <paramref name="texts"/>: per non-blank code (trimmed, then ordinal) the non-blank texts in order, each made search friendly and
    /// trimmed, joined by a newline (a code given twice keeps both texts); codes without text are left out. Sorted by code (ordinal).
    /// </summary>
    public static HandbookScopeTexts From(IEnumerable<(string? Code, string? Text)>? texts)
    {
        if (texts is null)
        {
            return Empty;
        }
        var byCode = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
        foreach ((string? code, string? text) in texts)
        {
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(text))
            {
                continue;
            }
            string clean = HandbookSearchText.ToSearchFriendly(text).Trim();
            if (clean.Length == 0)
            {
                continue;
            }
            string key = code.Trim();
            if (byCode.TryGetValue(key, out StringBuilder? sb))
            {
                sb.Append('\n').Append(clean);
            }
            else
            {
                byCode[key] = new StringBuilder(clean);
            }
        }
        if (byCode.Count == 0)
        {
            return Empty;
        }
        var list = new (string Code, string Text)[byCode.Count];
        int i = 0;
        foreach ((string code, StringBuilder sb) in byCode)
        {
            list[i++] = (code, sb.ToString());
        }
        Array.Sort(list, (a, b) => string.CompareOrdinal(a.Code, b.Code));
        return new HandbookScopeTexts(list);
    }

    /// <summary>
    /// The texts of <paramref name="items"/> taken as they are (already search friendly, e.g. read back from a cache shard): null when they
    /// break the invariants of <see cref="From"/> (a null or blank code, a null or empty text, codes not strictly ascending by ordinal).
    /// </summary>
    internal static HandbookScopeTexts? FromNormalized(IReadOnlyList<(string Code, string Text)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return Empty;
        }
        var list = new (string Code, string Text)[items.Count];
        for (int i = 0; i < list.Length; i++)
        {
            (string code, string text) = items[i];
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrEmpty(text)
                || (i > 0 && string.CompareOrdinal(list[i - 1].Code, code) >= 0))
            {
                return null;
            }
            list[i] = (code, text);
        }
        return new HandbookScopeTexts(list);
    }

    /// <summary>The number of scopes with a text.</summary>
    public int Count => items.Length;

    /// <summary>The scopes with their texts, sorted by code (ordinal).</summary>
    public IReadOnlyList<(string Code, string Text)> Items => items;

    /// <summary>The text of the scope <paramref name="code"/> (ordinal), or "" when the page has none.</summary>
    public string Get(string? code)
    {
        if (code is null)
        {
            return "";
        }
        int lo = 0;
        int hi = items.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int c = string.CompareOrdinal(items[mid].Code, code);
            if (c == 0)
            {
                return items[mid].Text;
            }
            if (c < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return "";
    }

    /// <inheritdoc/>
    public bool Equals(HandbookScopeTexts? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }
        if (other is null || other.items.Length != items.Length)
        {
            return false;
        }
        for (int i = 0; i < items.Length; i++)
        {
            if (!string.Equals(items[i].Code, other.items[i].Code, StringComparison.Ordinal)
                || !string.Equals(items[i].Text, other.items[i].Text, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as HandbookScopeTexts);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach ((string code, string text) in items)
        {
            hash.Add(code, StringComparer.Ordinal);
            hash.Add(text, StringComparer.Ordinal);
        }
        return hash.ToHashCode();
    }
}
