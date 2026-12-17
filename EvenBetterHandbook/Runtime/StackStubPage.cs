using System;
using System.Threading;
using EvenBetterHandbook.Vanilla;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// The page of an item / block whose real page (<see cref="GuiHandbookItemStackPage"/>, built on the background worker) has not
/// arrived yet. It lists and searches by the stack's name, draws its list row exactly like vanilla's item page row (item icon in a
/// 25 px scissor, name beside it) without vanilla's page constructor (which builds the whole description, several ms per stack), and
/// when composed builds the real page on demand (<see cref="HandbookPages.Materialize"/>) and composes that. Skin presenters may hold
/// stubs: they stay usable after the real page arrived. Main thread.
/// </summary>
internal sealed class StackStubPage : GuiHandbookPage
{
    private static int failureLogged;

    private readonly HandbookPages owner;
    private readonly DummySlot slot;
    private readonly ILogger logger;
    private readonly string pageCode;
    private readonly string title;
    private readonly bool isDuplicate;
    private readonly float searchWeightOffset;
    private LoadedTexture? texture;
    private ElementBounds? scissor;
    private GuiHandbookItemStackPage? orphanPage;
    private bool broken;

    public StackStubPage(HandbookPages owner, int index, ItemStack stack, string pageCode, ILogger logger)
    {
        this.owner = owner;
        this.logger = logger;
        this.pageCode = pageCode;
        Index = index;
        Stack = stack;
        // Vanilla's item page: new DummySlot(stack, new CreativeInventoryTab(1, "not-used", null)) (no spoiling in the handbook).
        slot = new DummySlot(stack, new CreativeInventoryTab(1, "not-used", null));
        title = (stack.GetName() ?? "").ToSearchFriendly();
        isDuplicate = VanillaHandbook.IsDuplicate(stack);
        searchWeightOffset = VanillaHandbook.SearchWeightOffset(stack);
        Visible = true;
    }

    /// <summary>The index into the handbook stacks.</summary>
    public int Index { get; }

    /// <summary>The stack.</summary>
    public ItemStack Stack { get; }

    public override string PageCode => pageCode;

    public override string CategoryCode => "stack";

    public override bool IsDuplicate => isDuplicate;

    public override float SearchWeightOffset => searchWeightOffset;

    public override PageText GetPageText() => new() { Title = title, Text = title };

    public override void ComposePage(GuiComposer detailViewGui, ElementBounds textBounds, ItemStack[] allstacks,
        ActionConsumable<string> openDetailPageFor)
    {
        GuiHandbookPage? real = owner.Materialize(pageCode);
        if (real is null || real is StackStubPage)
        {
            // Not (or no longer) in the registry: a page of our own, disposed with this stub.
            real = orphanPage ??= new GuiHandbookItemStackPage(owner.Api, Stack) { Visible = true };
        }
        real.ComposePage(detailViewGui, textBounds, allstacks, openDetailPageFor);
    }

    public override float GetSearchTextPosRel(string searchText) => 0f;

    public override void RenderListEntryTo(ICoreClientAPI capi, float dt, double x, double y, double cellWidth, double cellHeight)
    {
        if (broken)
        {
            return;
        }
        try
        {
            Render(capi, x, y);
        }
        catch (Exception ex)
        {
            broken = true;
            if (Interlocked.Exchange(ref failureLogged, 1) == 0)
            {
                logger.Error("[EvenBetterHandbook] drawing the list row of {0} failed; the row stays empty: {1}", Stack.Collectible?.Code, ex);
            }
        }
    }

    private void Render(ICoreClientAPI capi, double x, double y)
    {
        float size = (float)GuiElement.scaled(25.0);
        float pad = (float)GuiElement.scaled(10.0);
        if (texture is null || scissor is null)
        {
            texture?.Dispose();
            texture = new TextTextureUtil(capi).GenTextTexture(Stack.GetName(), CairoFont.WhiteSmallText());
            scissor = ElementBounds.FixedSize(50.0, 50.0);
            scissor.ParentBounds = capi.Gui.WindowBounds;
        }
        float scale = RuntimeEnv.GUIScale;
        if (!float.IsFinite(scale) || scale <= 0.01f)
        {
            scale = 1f;
        }
        scissor.fixedX = (pad + x - size / 2f) / scale;
        scissor.fixedY = (y - size / 2f) / scale;
        scissor.CalcWorldBounds();
        if (scissor.InnerWidth <= 0.0 || scissor.InnerHeight <= 0.0)
        {
            return;
        }
        capi.Render.PushScissor(scissor, true);
        try
        {
            capi.Render.RenderItemstackToGui(slot, x + pad + size / 2f, y + size / 2f, 100.0, size, -1, true, false, false);
        }
        finally
        {
            capi.Render.PopScissor();
        }
        capi.Render.Render2DTexturePremultipliedAlpha(texture.TextureId, x + size + GuiElement.scaled(25.0),
            y + size / 4f - GuiElement.scaled(3.0), texture.Width, texture.Height, 50f, null);
    }

    public override void Dispose()
    {
        texture?.Dispose();
        texture = null;
        orphanPage?.Dispose();
    }
}
