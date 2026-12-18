using System;
using System.Collections.Generic;
using Cairo;
using EvenBetterHandbook.Search;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Ui;

/// <summary>
/// A group header row of the plain window's result list (vanilla look: a small label with a gap above it, drawn in the lower part of the
/// row). Not a page: not clickable (<see cref="HandbookFlatList"/> neither highlights nor clicks it), not counted. One per group, kept
/// across re-filters; its label texture is made lazily, so it draws again after the list disposed it (the flat list disposes its rows).
/// Main thread.
/// </summary>
internal sealed class HandbookGroupHeaderRow : IFlatListItem
{
    private readonly string label;
    private LoadedTexture? texture;

    public HandbookGroupHeaderRow(HandbookTier tier, string label)
    {
        Tier = tier;
        this.label = label ?? "";
    }

    /// <summary>The group this row heads.</summary>
    public HandbookTier Tier { get; }

    /// <summary>The label it shows.</summary>
    public string Label => label;

    /// <summary>The anchor key of the row (never a page code: page codes have no control characters).</summary>
    public string Key => "\u0001group:" + HandbookTierCodes.Code(Tier);

    public bool Visible => true;

    public void RenderListEntryTo(ICoreClientAPI capi, float dt, double x, double y, double cellWidth, double cellHeight)
    {
        if (texture is null || texture.TextureId == 0)
        {
            texture?.Dispose();
            texture = capi.Gui.TextTexture.GenTextTexture(label, CairoFont.WhiteDetailText().WithWeight(FontWeight.Bold));
        }
        double top = y + cellHeight - GuiElement.scaled(8.0) - texture.Height - GuiElement.scaled(2.0);
        capi.Render.Render2DTexturePremultipliedAlpha(texture.TextureId, x + GuiElement.scaled(4.0), top, texture.Width, texture.Height);
    }

    public void Dispose()
    {
        texture?.Dispose();
        texture = null;
    }
}

/// <summary>
/// Vanilla's flat list (<see cref="GuiElementFlatList"/>) that leaves <see cref="HandbookGroupHeaderRow"/>s alone: no hover highlight and
/// no click on them. Everything else (row pitch, scrolling, page rows) is vanilla's.
/// </summary>
internal sealed class HandbookFlatList : GuiElementFlatList
{
    /// <summary>
    /// Vanilla's private <c>GuiElementFlatList.wasMouseDownOnElement</c> (VS 1.22.7): a press on the list sets it and only vanilla's mouse
    /// up clears it, so a release on a header must clear it too (else a later release elsewhere on the list counts as a click). Null when
    /// the field is missing (logged once).
    /// </summary>
    private static readonly AccessTools.FieldRef<GuiElementFlatList, bool>? WasMouseDown = WasMouseDownRef();

    private static bool missingLogged;

    private LoadedTexture hover;

    public HandbookFlatList(ICoreClientAPI capi, ElementBounds bounds, Action<int> onLeftClick, List<IFlatListItem> elements)
        : base(capi, bounds, onLeftClick, elements)
    {
        hover = new LoadedTexture(capi);
    }

    public override void ComposeElements(Context ctxStatic, ImageSurface surfaceStatic)
    {
        base.ComposeElements(ctxStatic, surfaceStatic);
        using var surface = new ImageSurface(Format.Argb32, Math.Max(1, (int)Bounds.InnerWidth), Math.Max(1, (int)scaled(unscaledCellHeight)));
        using var context = new Context(surface);
        context.SetSourceRGBA(1.0, 1.0, 1.0, 0.5);
        context.Paint();
        generateTexture(surface, ref hover);
    }

    public override void OnMouseUpOnElement(ICoreClientAPI api, MouseEvent args)
    {
        if (RowAt(api.Input.MouseX, api.Input.MouseY) is HandbookGroupHeaderRow)
        {
            ClearMouseDown(api);
            args.Handled = true;
            return;
        }
        base.OnMouseUpOnElement(api, args);
    }

    private void ClearMouseDown(ICoreClientAPI api)
    {
        if (WasMouseDown is { } field)
        {
            field(this) = false;
        }
        else if (!missingLogged)
        {
            missingLogged = true;
            api.Logger.Warning("[EvenBetterHandbook] GuiElementFlatList.wasMouseDownOnElement was not found: a press released on a group header may click the next row the mouse is released on.");
        }
    }

    private static AccessTools.FieldRef<GuiElementFlatList, bool>? WasMouseDownRef()
    {
        try
        {
            return AccessTools.FieldRefAccess<GuiElementFlatList, bool>("wasMouseDownOnElement");
        }
        catch (Exception)
        {
            return null;
        }
    }

    public override void RenderInteractiveElements(float deltaTime)
    {
        int mouseX = api.Input.MouseX;
        int mouseY = api.Input.MouseY;
        bool inside = Bounds.ParentBounds.PointInside(mouseX, mouseY);
        double offset = insideBounds.absY;
        double pad = scaled(unscalledYPad);
        double cell = scaled(unscaledCellHeight);
        foreach (IFlatListItem element in Elements)
        {
            if (!element.Visible)
            {
                continue;
            }
            float y = (float)(5.0 + Bounds.absY + offset);
            if (inside && element is not HandbookGroupHeaderRow && mouseX > Bounds.absX && mouseX <= Bounds.absX + Bounds.InnerWidth
                && mouseY >= y - pad && mouseY <= y + cell - pad)
            {
                api.Render.Render2DLoadedTexture(hover, (float)Bounds.absX, y - (float)pad);
            }
            if (offset > -50.0 && offset < Bounds.OuterHeight + 50.0)
            {
                element.RenderListEntryTo(api, deltaTime, Bounds.absX, y, Bounds.InnerWidth, cell);
            }
            offset += scaled(unscaledCellHeight + unscaledCellSpacing);
        }
    }

    /// <summary>The visible row under the mouse (vanilla's hit rule), or null.</summary>
    private IFlatListItem? RowAt(int mouseX, int mouseY)
    {
        if (!Bounds.ParentBounds.PointInside(mouseX, mouseY) || mouseX <= Bounds.absX || mouseX > Bounds.absX + Bounds.InnerWidth)
        {
            return null;
        }
        double offset = insideBounds.absY;
        double pad = scaled(unscalledYPad);
        double cell = scaled(unscaledCellHeight);
        foreach (IFlatListItem element in Elements)
        {
            if (!element.Visible)
            {
                continue;
            }
            double y = 5.0 + Bounds.absY + offset;
            if (mouseY >= y - pad && mouseY <= y + cell - pad)
            {
                return element;
            }
            offset += scaled(unscaledCellHeight + unscaledCellSpacing);
        }
        return null;
    }

    public override void Dispose()
    {
        base.Dispose();
        hover.Dispose();
    }
}
