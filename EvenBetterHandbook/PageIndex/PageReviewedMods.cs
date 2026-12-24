using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// The versions of other mods whose code was read for the lists in <see cref="PageCodeReview"/> and <see cref="PagePatchReview"/>. Those lists
/// go by name: another version is believed too, but said once, so a page that misses something can be traced.
/// </summary>
internal static class PageReviewedMods
{
    /// <summary>Mod id to version.</summary>
    public static readonly IReadOnlyDictionary<string, string> Versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["attributerenderinglibrary"] = "3.2.0",
        ["aculinaryartillery"] = "2.0.0-dev.33",
        ["artofcookingpatch"] = "1.2.2",
        ["dairyplus"] = "2.0.0",
        ["ltocookingplus"] = "0.0.10",
        ["ltofarmingplus"] = "5.0.10",
        ["overhaulliblegacycompat"] = "1.2.18",
        ["pisciculture"] = "1.2.11",
        ["primitivesurvival"] = "5.1.4",
        ["rusticcookery"] = "1.2.0",
        // The classes of its VindheimNutrition.dll.
        ["vsfoodoverhaul"] = "0.4.34",
    };

    /// <summary>The installed mods in another version than the reviewed one, as text; null: none.</summary>
    /// <param name="installed">Mod ids and versions.</param>
    public static string? Others(IEnumerable<(string? Id, string? Version)> installed)
    {
        string[] others = installed
            .Where(m => m.Id is not null && Versions.TryGetValue(m.Id, out string? reviewed) && !string.Equals(reviewed, m.Version?.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Id + " " + (m.Version ?? "?") + " (reviewed: " + Versions[m.Id!] + ")")
            .Order(StringComparer.Ordinal).ToArray();
        return others.Length == 0 ? null : string.Join(", ", others);
    }
}
