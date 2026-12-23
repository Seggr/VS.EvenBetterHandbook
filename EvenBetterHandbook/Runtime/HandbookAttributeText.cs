using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Datastructures;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// An item's attributes as text for a hash that holds in every world. Worldgen writes the numbers of blocks into them (VS 1.22.7
/// <c>DiscGenerator</c>: which ore occurs in which rock), and those differ between worlds. Reads only.
/// </summary>
internal static class HandbookAttributeText
{
    /// <summary>The attributes that hold block numbers.</summary>
    private static readonly string[] BlockNumbers = { "hostRock", "hostRockFor" };

    /// <summary>
    /// The text; the same as <see cref="JsonObject.ToString"/> for an item without such attributes.
    /// </summary>
    /// <param name="attributes">The attributes, or null.</param>
    /// <param name="codeOf">The code of a block by its number; null: leave those attributes out. An item that has nothing else then reads like
    /// one without attributes, as worldgen makes them for its own.</param>
    public static string? Of(JsonObject? attributes, System.Func<int, string?>? codeOf)
    {
        if (attributes?.Token is not JObject all || !Array.Exists(BlockNumbers, all.ContainsKey))
        {
            return attributes?.ToString();
        }
        var text = new JObject();
        foreach (JProperty property in all.Properties())
        {
            if (!BlockNumbers.Contains(property.Name))
            {
                // Adding a value that belongs to another object copies it.
                text.Add(property.Name, property.Value);
            }
            else if (codeOf is not null)
            {
                text.Add(property.Name, property.Value is JArray numbers
                    ? new JArray(numbers.Select(n => n.Type == JTokenType.Integer ? codeOf((int)n) ?? "?" : n.ToString()))
                    : property.Value);
            }
        }
        return text.Count == 0 ? null : text.ToString();
    }
}
