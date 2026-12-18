using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The declared instance fields of vanilla's handbook page classes as of Vintage Story 1.22.7 (DES-0002 section 5), as
/// <c>"name:type full name"</c> descriptors. The uninitialized item page factory sets every field the item page constructor sets; it is
/// only safe while the classes hold exactly these fields (a new field would stay at its default). Pure: the runtime reads the actual
/// fields by reflection and compares them with <see cref="Difference"/>.
/// </summary>
public static class HandbookPageShape
{
    /// <summary><c>Vintagestory.GameContent.GuiHandbookItemStackPage</c>'s declared instance fields (1.22.7).</summary>
    public static readonly IReadOnlyList<string> ItemStackPageFields = new[]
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

    /// <summary><c>Vintagestory.GameContent.GuiHandbookPage</c>'s declared instance fields (1.22.7; <c>Visible</c> is an auto-property).</summary>
    public static readonly IReadOnlyList<string> PageFields = new[]
    {
        "PageNumber:System.Int32",
        "<Visible>k__BackingField:System.Boolean",
    };

    /// <summary>The descriptor of a field: <c>"name:type full name"</c> (a null type gives <c>"name:?"</c>).</summary>
    public static string Describe(string name, string? typeFullName) => (name ?? "") + ":" + (typeFullName ?? "?");

    /// <summary>
    /// Null when <paramref name="actual"/> holds exactly the descriptors of <paramref name="expected"/> (ordinal; order and duplicates
    /// ignored), else a short text naming the descriptors missing and the ones not expected (for the log). Null entries are skipped.
    /// </summary>
    public static string? Difference(IEnumerable<string?> expected, IEnumerable<string?> actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        var want = new HashSet<string>(expected.OfType<string>(), StringComparer.Ordinal);
        var have = new HashSet<string>(actual.OfType<string>(), StringComparer.Ordinal);
        string[] missing = want.Where(w => !have.Contains(w)).OrderBy(w => w, StringComparer.Ordinal).ToArray();
        string[] extra = have.Where(h => !want.Contains(h)).OrderBy(h => h, StringComparer.Ordinal).ToArray();
        if (missing.Length == 0 && extra.Length == 0)
        {
            return null;
        }
        var parts = new List<string>(2);
        if (missing.Length > 0)
        {
            parts.Add("missing " + string.Join(", ", missing));
        }
        if (extra.Length > 0)
        {
            parts.Add("unexpected " + string.Join(", ", extra));
        }
        return string.Join("; ", parts);
    }
}
