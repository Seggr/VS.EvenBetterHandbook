using System;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookPageShape"/>: the known 1.22.7 field lists, <see cref="HandbookPageShape.Describe"/> and <see cref="HandbookPageShape.Difference"/>.</summary>
public sealed class HandbookPageShapeTests
{
    // ---- Known 1.22.7 lists ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void ItemStackPageFieldsAreTheKnownOnes()
    {
        string[] expected =
        {
            "Stack:Vintagestory.API.Common.ItemStack",
            "Texture:Vintagestory.API.Client.LoadedTexture",
            "TextCacheTitle:System.String",
            "TextCacheAll:System.String",
            "searchWeightOffset:System.Single",
            "unspoilableInventory:Vintagestory.API.Common.InventoryBase",
            "dummySlot:Vintagestory.API.Common.DummySlot",
            "scissorBounds:Vintagestory.API.Client.ElementBounds",
            "isDuplicate:System.Boolean",
        };
        Assert.Equal(
            expected.OrderBy(s => s, StringComparer.Ordinal),
            HandbookPageShape.ItemStackPageFields.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void PageFieldsAreTheKnownOnes()
    {
        string[] expected =
        {
            "PageNumber:System.Int32",
            "<Visible>k__BackingField:System.Boolean",
        };
        Assert.Equal(
            expected.OrderBy(s => s, StringComparer.Ordinal),
            HandbookPageShape.PageFields.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void KnownListsHaveNoDuplicatesOrNulls()
    {
        Assert.Equal(HandbookPageShape.ItemStackPageFields.Count, HandbookPageShape.ItemStackPageFields.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(HandbookPageShape.PageFields.Count, HandbookPageShape.PageFields.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(null, HandbookPageShape.ItemStackPageFields);
        Assert.DoesNotContain(null, HandbookPageShape.PageFields);
    }

    [Fact]
    public void KnownListsMatchThemselves()
    {
        Assert.Null(HandbookPageShape.Difference(HandbookPageShape.ItemStackPageFields, HandbookPageShape.ItemStackPageFields));
        Assert.Null(HandbookPageShape.Difference(HandbookPageShape.PageFields, HandbookPageShape.PageFields));
    }

    // ---- Describe -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void DescribeJoinsNameAndType()
        => Assert.Equal("Stack:Vintagestory.API.Common.ItemStack", HandbookPageShape.Describe("Stack", "Vintagestory.API.Common.ItemStack"));

    [Fact]
    public void DescribeNullTypeGivesQuestionMark()
        => Assert.Equal("name:?", HandbookPageShape.Describe("name", null));

    [Fact]
    public void DescribeMatchesTheKnownListFormat()
        => Assert.Contains(HandbookPageShape.Describe("<Visible>k__BackingField", typeof(bool).FullName), HandbookPageShape.PageFields);

    // ---- Difference -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void EqualSetsInDifferentOrderGiveNull()
        => Assert.Null(HandbookPageShape.Difference(new[] { "a:A", "b:B", "c:C" }, new[] { "c:C", "a:A", "b:B" }));

    [Fact]
    public void DuplicatesAreIgnored()
    {
        Assert.Null(HandbookPageShape.Difference(new[] { "a:A", "a:A", "b:B" }, new[] { "b:B", "a:A", "b:B" }));
        Assert.Null(HandbookPageShape.Difference(new[] { "a:A", "b:B" }, new[] { "a:A", "a:A", "b:B", "b:B" }));
    }

    [Fact]
    public void NullEntriesAreSkipped()
    {
        Assert.Null(HandbookPageShape.Difference(new[] { "a:A", null, "b:B" }, new[] { null, "b:B", "a:A", null }));
        Assert.Null(HandbookPageShape.Difference(new string?[] { null }, Array.Empty<string?>()));
    }

    [Fact]
    public void EmptySetsGiveNull()
        => Assert.Null(HandbookPageShape.Difference(Array.Empty<string?>(), Array.Empty<string?>()));

    [Fact]
    public void MissingFieldIsNamed()
        => Assert.Equal("missing b:B", HandbookPageShape.Difference(new[] { "a:A", "b:B" }, new[] { "a:A" }));

    [Fact]
    public void ExtraFieldIsNamed()
        => Assert.Equal("unexpected c:C", HandbookPageShape.Difference(new[] { "a:A" }, new[] { "a:A", "c:C" }));

    [Fact]
    public void MissingAndExtraAreBothNamed()
        => Assert.Equal("missing b:B; unexpected c:C", HandbookPageShape.Difference(new[] { "a:A", "b:B" }, new[] { "c:C", "a:A" }));

    [Fact]
    public void SeveralAreSortedOrdinallyAndCommaSeparated()
        => Assert.Equal(
            "missing B:x, a:x; unexpected Z:y, z:y",
            HandbookPageShape.Difference(new[] { "a:x", "B:x", "k:k" }, new[] { "z:y", "k:k", "Z:y" }));

    [Fact]
    public void ComparisonIsOrdinal()
        => Assert.Equal("missing a:A; unexpected A:A", HandbookPageShape.Difference(new[] { "a:A" }, new[] { "A:A" }));

    [Fact]
    public void ChangedTypeShowsAsMissingAndUnexpected()
    {
        string?[] actual = HandbookPageShape.PageFields
            .Where(f => f != "PageNumber:System.Int32")
            .Append(HandbookPageShape.Describe("PageNumber", typeof(long).FullName))
            .ToArray();
        Assert.Equal("missing PageNumber:System.Int32; unexpected PageNumber:System.Int64", HandbookPageShape.Difference(HandbookPageShape.PageFields, actual));
    }

    [Fact]
    public void NullArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookPageShape.Difference(null!, Array.Empty<string?>()));
        Assert.Throws<ArgumentNullException>(() => HandbookPageShape.Difference(Array.Empty<string?>(), null!));
    }
}
