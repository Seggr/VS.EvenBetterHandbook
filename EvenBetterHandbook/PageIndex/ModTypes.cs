using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// Finds types of mods that may not be there. <c>AccessTools.TypeByName</c> lists every type of every assembly for one that is missing, at every
/// call (0.2 s with many mods); this asks each assembly for the name, and keeps the answer until another assembly is loaded.
/// </summary>
internal static class ModTypes
{
    private static readonly ConcurrentDictionary<string, (Type? Type, int Assemblies)> Known = new(StringComparer.Ordinal);

    /// <summary>The type with this full name (namespace included), or null.</summary>
    public static Type? Find(string fullName)
    {
        bool asked = Known.TryGetValue(fullName, out (Type? Type, int Assemblies) known);
        if (known.Type is not null)
        {
            return known.Type;
        }
        Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
        if (asked && known.Assemblies == assemblies.Length)
        {
            return null;
        }
        Type? type = null;
        foreach (Assembly assembly in assemblies)
        {
            if ((type = assembly.GetType(fullName, throwOnError: false)) is not null)
            {
                break;
            }
        }
        Known[fullName] = (type, assemblies.Length);
        return type;
    }
}
