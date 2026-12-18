using System;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookPageReuseGuard.Blocker"/>: each reason, their priority order, and the patch owner list.</summary>
public sealed class HandbookPageReuseGuardTests
{
    private const string UseIndexCacheOff = "UseIndexCache is off";
    private const string ReuseOff = "ReuseUnchangedPages is off";
    private const string CtorMissing = "the item page constructor GuiHandbookItemStackPage(ICoreClientAPI, ItemStack) was not found";

    [Fact]
    public void AllPassGivesNull()
    {
        Assert.Null(HandbookPageReuseGuard.Blocker(true, true, true, null, null, null));
        Assert.Null(HandbookPageReuseGuard.Blocker(true, true, true, null, null, Array.Empty<string?>()));
    }

    [Fact]
    public void UseIndexCacheOffBlocks()
        => Assert.Equal(UseIndexCacheOff, HandbookPageReuseGuard.Blocker(false, true, true, null, null, null));

    [Fact]
    public void ReuseUnchangedPagesOffBlocks()
        => Assert.Equal(ReuseOff, HandbookPageReuseGuard.Blocker(true, false, true, null, null, null));

    [Fact]
    public void MissingConstructorBlocks()
        => Assert.Equal(CtorMissing, HandbookPageReuseGuard.Blocker(true, true, false, null, null, null));

    [Fact]
    public void ItemStackPageShapeBlocks()
        => Assert.Equal(
            "GuiHandbookItemStackPage is not the known 1.22.7 class (fields: missing x:X)",
            HandbookPageReuseGuard.Blocker(true, true, true, "missing x:X", null, null));

    [Fact]
    public void PageShapeBlocks()
        => Assert.Equal(
            "GuiHandbookPage is not the known 1.22.7 class (fields: unexpected y:Y)",
            HandbookPageReuseGuard.Blocker(true, true, true, null, "unexpected y:Y", null));

    [Fact]
    public void PatchOwnerBlocks()
        => Assert.Equal(
            "the item page constructor is patched by some.mod",
            HandbookPageReuseGuard.Blocker(true, true, true, null, null, new[] { "some.mod" }));

    [Fact]
    public void OwnEvenBetterHandbookPatchAlsoBlocks()
        => Assert.Equal(
            "the item page constructor is patched by evenbetterhandbook",
            HandbookPageReuseGuard.Blocker(true, true, true, null, null, new[] { "evenbetterhandbook" }));

    [Fact]
    public void OwnersAreDedupedSortedAndBlankOnesIgnored()
        => Assert.Equal(
            "the item page constructor is patched by Alpha, beta, zeta",
            HandbookPageReuseGuard.Blocker(true, true, true, null, null, new[] { "zeta", null, "beta", "", "Alpha", "zeta", "beta" }));

    [Fact]
    public void OnlyNullOrEmptyOwnersGiveNull()
        => Assert.Null(HandbookPageReuseGuard.Blocker(true, true, true, null, null, new string?[] { null, "", null }));

    // ---- Priority: every later reason is present, only the first one is reported ---------------------------------------------------

    [Fact]
    public void UseIndexCacheComesFirst()
        => Assert.Equal(UseIndexCacheOff, HandbookPageReuseGuard.Blocker(false, false, false, "missing a:A", "missing b:B", new[] { "m" }));

    [Fact]
    public void ReuseUnchangedPagesComesSecond()
        => Assert.Equal(ReuseOff, HandbookPageReuseGuard.Blocker(true, false, false, "missing a:A", "missing b:B", new[] { "m" }));

    [Fact]
    public void ConstructorComesThird()
        => Assert.Equal(CtorMissing, HandbookPageReuseGuard.Blocker(true, true, false, "missing a:A", "missing b:B", new[] { "m" }));

    [Fact]
    public void ItemStackPageShapeComesFourth()
        => Assert.Equal(
            "GuiHandbookItemStackPage is not the known 1.22.7 class (fields: missing a:A)",
            HandbookPageReuseGuard.Blocker(true, true, true, "missing a:A", "missing b:B", new[] { "m" }));

    [Fact]
    public void PageShapeComesFifth()
        => Assert.Equal(
            "GuiHandbookPage is not the known 1.22.7 class (fields: missing b:B)",
            HandbookPageReuseGuard.Blocker(true, true, true, null, "missing b:B", new[] { "m" }));

    [Fact]
    public void ShapeDifferenceFromHandbookPageShapeFlowsThrough()
    {
        string? diff = HandbookPageShape.Difference(HandbookPageShape.PageFields, new[] { "PageNumber:System.Int32" });
        Assert.Equal(
            "GuiHandbookPage is not the known 1.22.7 class (fields: missing <Visible>k__BackingField:System.Boolean)",
            HandbookPageReuseGuard.Blocker(true, true, true,
                HandbookPageShape.Difference(HandbookPageShape.ItemStackPageFields, HandbookPageShape.ItemStackPageFields), diff, null));
    }
}
