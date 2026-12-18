using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Keeps the overview list where it was when it is re-filtered (pure): the first row in view (the anchor, by its key: a page code or a
/// group header key) stays at the same place in the new list, so pages arriving above it while the build runs do not move what the
/// user looks at. Rows have a fixed pitch (vanilla's flat list: 40 cell + 5 spacing, unscaled).
/// </summary>
public static class HandbookListAnchor
{
    /// <summary>Row pitch of vanilla's flat list (<c>unscaledCellHeight</c> 40 + <c>unscaledCellSpacing</c> 5).</summary>
    public const float RowPitch = 45f;

    /// <summary>Padding the flat list adds below its last row (<c>unscaledCellSpacing</c>).</summary>
    public const float ListPadding = 5f;

    /// <summary>The index of the first row in view at <paramref name="scroll"/>, or -1 for an empty list.</summary>
    public static int AnchorIndex(float scroll, int count, float pitch = RowPitch)
    {
        if (count <= 0)
        {
            return -1;
        }
        if (!(pitch > 0f) || !float.IsFinite(scroll) || scroll <= 0f)
        {
            return 0;
        }
        return Math.Clamp((int)(scroll / pitch), 0, count - 1);
    }

    /// <summary>Largest scroll position for <paramref name="count"/> rows in a list <paramref name="visibleHeight"/> high.</summary>
    public static float MaxScroll(int count, float visibleHeight, float pitch = RowPitch)
        => Math.Max(0f, Math.Max(0, count) * pitch + ListPadding - Math.Max(0f, visibleHeight));

    /// <summary>
    /// The scroll position for <paramref name="newKeys"/> that keeps the anchor row of <paramref name="oldKeys"/> (at
    /// <paramref name="scroll"/>) in place, its offset within the row included. When the anchor left the list, the next old row below it
    /// that is still listed anchors instead; when none is, the scroll position stays. Clamped to the new list
    /// (<see cref="MaxScroll"/>). Keys compare ordinal; null keys never anchor.
    /// </summary>
    public static float Keep(IReadOnlyList<string?> oldKeys, IReadOnlyList<string?> newKeys, float scroll, float visibleHeight, float pitch = RowPitch)
    {
        ArgumentNullException.ThrowIfNull(oldKeys);
        ArgumentNullException.ThrowIfNull(newKeys);
        float max = MaxScroll(newKeys.Count, visibleHeight, pitch);
        if (!float.IsFinite(scroll) || scroll <= 0f || !(pitch > 0f))
        {
            return 0f;
        }
        int anchor = AnchorIndex(scroll, oldKeys.Count, pitch);
        if (anchor < 0)
        {
            return Math.Min(scroll, max);
        }
        var positions = new Dictionary<string, int>(newKeys.Count, StringComparer.Ordinal);
        for (int i = 0; i < newKeys.Count; i++)
        {
            if (newKeys[i] is { } key)
            {
                positions.TryAdd(key, i);
            }
        }
        for (int i = anchor; i < oldKeys.Count; i++)
        {
            if (oldKeys[i] is { } key && positions.TryGetValue(key, out int moved))
            {
                float offset = i == anchor ? scroll - anchor * pitch : 0f;
                return Math.Clamp(moved * pitch + offset, 0f, max);
            }
        }
        return Math.Min(scroll, max);
    }
}
