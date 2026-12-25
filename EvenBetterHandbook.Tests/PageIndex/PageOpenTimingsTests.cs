extern alias mod;

using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;
using Xunit;
using Parts = mod::EvenBetterHandbook.Vanilla.PagePartTimings;
using Timings = mod::EvenBetterHandbook.Vanilla.PageOpenTimings;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Measuring how a page opens (<c>LogPageTimings</c>).</summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class PageOpenTimingsTests : HandbookTestWorld
{
    private sealed class ModPage : GuiHandbookPage
    {
        public bool Throws;

        public override string PageCode => "mod-page";
        public override string CategoryCode => "mod";
        public override bool IsDuplicate => false;
        public override float SearchWeightOffset => 0;
        public override void RenderListEntryTo(ICoreClientAPI capi, float dt, double x, double y, double cellWdith, double cellHeight)
        {
        }
        public override void Dispose()
        {
        }
        public override PageText GetPageText() => default;

        // Inlined into the test, the patches would not be reached.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override void ComposePage(GuiComposer detailViewGui, ElementBounds textBounds, ItemStack[] allstacks, ActionConsumable<string> openDetailPageFor)
        {
            Assert.True(IsBuilding);
            if (Throws)
            {
                throw new InvalidOperationException("a mod failed");
            }
        }
    }

    private static bool IsBuilding => (bool)AccessTools.Field(typeof(Parts), "building").GetValue(null)!;

    /// <summary>Whether a page is open and built, which gives it a line; null: none is open.</summary>
    private static bool? OpenIsBuilt => AccessTools.Field(typeof(Timings), "open").GetValue(null) is { } open ? (bool)open.GetType().GetField("Built")!.GetValue(open)! : null;

    public override void Dispose()
    {
        Timings.OnUnpatched();
        base.Dispose();
    }

    [Fact]
    public void APageThatThrowsEndsItsMeasuringAndTheNextIsMeasured()
    {
        var page = new ModPage { Throws = true };
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        Timings.Start(harmony, logger, "ebh", "1");
        Timings.Cover(new[] { page });
        Assert.Throws<InvalidOperationException>(() => page.ComposePage(composer, null!, Array.Empty<ItemStack>(), null!));
        Assert.False(IsBuilding);
        Assert.Null(OpenIsBuilt);

        // The same window again.
        page.Throws = false;
        page.ComposePage(composer, null!, Array.Empty<ItemStack>(), null!);
        Assert.False(IsBuilding);
        Assert.True(OpenIsBuilt);
        Assert.Empty(log);
    }
}
