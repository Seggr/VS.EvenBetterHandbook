using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Whether unchanged item pages may be made without vanilla's item page constructor this session (DES-0002 section 5, P3). Pure: the
/// runtime gathers the inputs once per session (config, reflection over the page classes, the constructor's Harmony patches) and
/// <see cref="Blocker"/> names the first reason against it, or null when reuse is allowed.
/// </summary>
public static class HandbookPageReuseGuard
{
    /// <summary>
    /// Null when reuse without the constructor is allowed, else why not (one sentence for the log). Checked in this order: the config
    /// (<paramref name="useIndexCache"/>, <paramref name="reuseUnchangedPages"/>), the constructor <c>(ICoreClientAPI, ItemStack)</c> being
    /// found (<paramref name="constructorFound"/>), the page classes' fields (<paramref name="itemStackPageDifference"/> /
    /// <paramref name="pageDifference"/>: <see cref="HandbookPageShape.Difference"/>, null when they match), and any Harmony patch owner
    /// on the constructor (<paramref name="constructorPatchOwners"/>, every owner counts, EvenBetterHandbook's own included).
    /// </summary>
    public static string? Blocker(bool useIndexCache, bool reuseUnchangedPages, bool constructorFound, string? itemStackPageDifference,
        string? pageDifference, IEnumerable<string?>? constructorPatchOwners)
    {
        if (!useIndexCache)
        {
            return "UseIndexCache is off";
        }
        if (!reuseUnchangedPages)
        {
            return "ReuseUnchangedPages is off";
        }
        if (!constructorFound)
        {
            return "the item page constructor GuiHandbookItemStackPage(ICoreClientAPI, ItemStack) was not found";
        }
        if (itemStackPageDifference is not null)
        {
            return "GuiHandbookItemStackPage is not the known 1.22.7 class (fields: " + itemStackPageDifference + ")";
        }
        if (pageDifference is not null)
        {
            return "GuiHandbookPage is not the known 1.22.7 class (fields: " + pageDifference + ")";
        }
        string[] owners = (constructorPatchOwners ?? Array.Empty<string?>())
            .Where(o => !string.IsNullOrEmpty(o))
            .Select(o => o!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(o => o, StringComparer.Ordinal)
            .ToArray();
        if (owners.Length > 0)
        {
            return "the item page constructor is patched by " + string.Join(", ", owners);
        }
        return null;
    }
}
