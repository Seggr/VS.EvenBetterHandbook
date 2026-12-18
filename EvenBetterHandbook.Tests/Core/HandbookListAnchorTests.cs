using System;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookListAnchor"/>: the first row in view, the scroll range of the flat list, and keeping the anchor row in place when the
/// list is re-filtered (rows arriving above it, the anchor leaving, the list shrinking).
/// </summary>
public sealed class HandbookListAnchorTests
{
    private const float Pitch = HandbookListAnchor.RowPitch;

    private static string?[] Keys(params string?[] keys) => keys;

    private static string?[] Range(string prefix, int count)
    {
        var keys = new string?[count];
        for (int i = 0; i < count; i++)
        {
            keys[i] = prefix + i;
        }
        return keys;
    }

    [Fact]
    public void Constants()
    {
        Assert.Equal(45f, HandbookListAnchor.RowPitch);
        Assert.Equal(5f, HandbookListAnchor.ListPadding);
    }

    [Theory]
    [InlineData(0f, 10, 0)]
    [InlineData(44.9f, 10, 0)]
    [InlineData(45f, 10, 1)]
    [InlineData(100f, 10, 2)]
    [InlineData(10_000f, 10, 9)] // clamped to the last row
    [InlineData(-30f, 10, 0)]
    [InlineData(float.NaN, 10, 0)]
    [InlineData(float.PositiveInfinity, 10, 0)]
    [InlineData(float.NegativeInfinity, 10, 0)]
    [InlineData(100f, 0, -1)]
    [InlineData(100f, -3, -1)]
    [InlineData(0f, 0, -1)]
    public void AnchorIndex(float scroll, int count, int expected)
        => Assert.Equal(expected, HandbookListAnchor.AnchorIndex(scroll, count));

    [Theory]
    [InlineData(0f)]
    [InlineData(-45f)]
    [InlineData(float.NaN)]
    public void AnchorIndexWithoutAPitchIsTheFirstRow(float pitch)
        => Assert.Equal(0, HandbookListAnchor.AnchorIndex(500f, 10, pitch));

    [Fact]
    public void AnchorIndexWithACustomPitch() => Assert.Equal(5, HandbookListAnchor.AnchorIndex(55f, 10, 10f));

    [Theory]
    [InlineData(10, 200f, 255f)] // 10 * 45 + 5 - 200
    [InlineData(10, 455f, 0f)] // fits exactly
    [InlineData(10, 1000f, 0f)]
    [InlineData(0, 200f, 0f)]
    [InlineData(-5, 0f, 5f)] // no rows: only the padding
    [InlineData(3, -100f, 140f)] // negative height counts as 0
    public void MaxScroll(int count, float visible, float expected)
        => Assert.Equal(expected, HandbookListAnchor.MaxScroll(count, visible));

    [Fact]
    public void KeepFollowsTheAnchorWhenRowsArriveAbove()
    {
        string?[] old = Range("p", 50);
        // Five new rows inserted at the top: p10 (the anchor at scroll 450) moves down five rows.
        var newKeys = new string?[55];
        for (int i = 0; i < 5; i++)
        {
            newKeys[i] = "new" + i;
        }
        Array.Copy(old, 0, newKeys, 5, 50);
        Assert.Equal(15 * Pitch, HandbookListAnchor.Keep(old, newKeys, 10 * Pitch, 300f));
    }

    [Fact]
    public void KeepKeepsTheOffsetInsideTheAnchorRow()
    {
        string?[] old = Range("p", 50);
        string?[] newKeys = new string?[] { "x", "y" }.Concat(old).ToArray();
        // Scroll 470 = row 10 + 20 into it: row 10 moved to 12, so 12 * 45 + 20.
        Assert.Equal(12 * Pitch + 20f, HandbookListAnchor.Keep(old, newKeys, 10 * Pitch + 20f, 300f));
    }

    [Fact]
    public void KeepUsesTheNextRowBelowWhenTheAnchorIsGone()
    {
        string?[] old = Keys("a", "b", "c", "d", "e", "f", "g", "h", "i", "j");
        // The anchor "c" (scroll 2 rows + 10) and "d" left; "e" is still listed (now at index 1): it anchors, without the offset.
        string?[] newKeys = Keys("a", "e", "f", "g", "h", "i", "j", "k", "l", "m");
        Assert.Equal(1 * Pitch, HandbookListAnchor.Keep(old, newKeys, 2 * Pitch + 10f, 100f));
    }

    [Fact]
    public void KeepNeverAnchorsOnARowAboveTheAnchor()
    {
        string?[] old = Keys("a", "b", "c", "d", "e");
        // Only rows above the anchor ("d", at index 3) survive: nothing anchors, the scroll position stays (clamped).
        string?[] newKeys = Range("z", 20);
        newKeys[0] = "a";
        newKeys[1] = "b";
        Assert.Equal(3 * Pitch, HandbookListAnchor.Keep(old, newKeys, 3 * Pitch, 100f));
    }

    [Fact]
    public void KeepWithNothingLeftKeepsTheScrollClamped()
    {
        string?[] old = Range("p", 50);
        // A small unrelated list: the scroll stays, clamped to its range (3 rows: 3 * 45 + 5 - 100 = 40).
        Assert.Equal(40f, HandbookListAnchor.Keep(old, Keys("x", "y", "z"), 20 * Pitch, 100f));
        // A big unrelated list: the scroll stays as it was.
        Assert.Equal(20 * Pitch + 7f, HandbookListAnchor.Keep(old, Range("q", 100), 20 * Pitch + 7f, 100f));
        // An empty new list: 0 (max scroll of an empty list is 0 for a visible height >= the padding).
        Assert.Equal(0f, HandbookListAnchor.Keep(old, Array.Empty<string?>(), 20 * Pitch, 100f));
    }

    [Fact]
    public void KeepClampsAMovedAnchorToTheNewRange()
    {
        string?[] old = Range("p", 50);
        // The anchor p40 is the last-but-one row of the new list: its position is past the scroll range.
        string?[] newKeys = Keys("p0", "p1", "p2", "p40", "p41");
        // 5 rows: 5 * 45 + 5 - 100 = 130 max; p40 at 3 * 45 = 135 is clamped.
        Assert.Equal(130f, HandbookListAnchor.Keep(old, newKeys, 40 * Pitch, 100f));
    }

    [Fact]
    public void KeepOldListEmptyKeepsTheScrollClamped()
    {
        Assert.Equal(90f, HandbookListAnchor.Keep(Array.Empty<string?>(), Range("p", 50), 90f, 100f));
        Assert.Equal(40f, HandbookListAnchor.Keep(Array.Empty<string?>(), Range("p", 3), 90f, 100f));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-10f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void KeepResetsForNoOrInvalidScroll(float scroll)
    {
        string?[] old = Range("p", 50);
        string?[] newKeys = new string?[] { "x" }.Concat(old).ToArray();
        Assert.Equal(0f, HandbookListAnchor.Keep(old, newKeys, scroll, 100f));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-45f)]
    [InlineData(float.NaN)]
    public void KeepWithoutAPitchResets(float pitch)
    {
        string?[] old = Range("p", 50);
        Assert.Equal(0f, HandbookListAnchor.Keep(old, old, 200f, 100f, pitch));
    }

    [Fact]
    public void KeepIgnoresNullKeysAndUsesTheFirstPositionOfADuplicateKey()
    {
        string?[] old = Keys("a", null, "c", "d");
        // The anchor (index 1) is a null key: it never anchors, the next row "c" does (no offset).
        string?[] newKeys = Keys(null, null, "x", "c", "c", "d");
        Assert.Equal(3 * Pitch, HandbookListAnchor.Keep(old, newKeys, Pitch + 5f, 0f));
    }

    [Fact]
    public void KeepComparesKeysOrdinal()
    {
        string?[] old = Keys("a", "B", "c");
        string?[] newKeys = Keys("x", "y", "b", "B", "c");
        Assert.Equal(3 * Pitch, HandbookListAnchor.Keep(old, newKeys, Pitch, 0f));
    }

    [Fact]
    public void KeepUnchangedListKeepsTheScroll()
    {
        string?[] keys = Range("p", 30);
        Assert.Equal(123.5f, HandbookListAnchor.Keep(keys, keys, 123.5f, 200f));
    }

    [Fact]
    public void KeepNullListsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookListAnchor.Keep(null!, Array.Empty<string?>(), 1f, 1f));
        Assert.Throws<ArgumentNullException>(() => HandbookListAnchor.Keep(Array.Empty<string?>(), null!, 1f, 1f));
    }
}
