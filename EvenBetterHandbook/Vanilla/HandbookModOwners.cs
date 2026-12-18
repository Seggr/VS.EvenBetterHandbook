using System;
using System.Collections.Generic;
using System.Reflection;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.Vanilla;

/// <summary>
/// Names the mod behind a piece of foreign code (a delegate's method, a Harmony patch method) for the log and the chat notice: the mod
/// whose mod systems live in the code's assembly ("Name (modid)"), else the assembly's simple name. The assembly map is made once per
/// game session (main thread); lookups after that are thread-safe.
/// </summary>
internal sealed class HandbookModOwners
{
    private readonly Dictionary<Assembly, (string Id, string Name)> byAssembly = new();

    public HandbookModOwners(ICoreClientAPI capi)
    {
        try
        {
            foreach (Mod mod in capi.ModLoader.Mods)
            {
                string? id = mod?.Info?.ModID;
                if (string.IsNullOrWhiteSpace(id) || mod!.Systems is null)
                {
                    continue;
                }
                string name = string.IsNullOrWhiteSpace(mod.Info.Name) ? id : mod.Info.Name;
                foreach (ModSystem system in mod.Systems)
                {
                    Assembly? assembly = system?.GetType().Assembly;
                    if (assembly is not null && !byAssembly.ContainsKey(assembly))
                    {
                        byAssembly[assembly] = (id, name);
                    }
                }
            }
        }
        catch (Exception)
        {
            // Without the map, owners are named by assembly.
        }
    }

    /// <summary>The mod id owning <paramref name="assembly"/>, or null when no loaded mod's systems live in it.</summary>
    public string? ModId(Assembly? assembly) => assembly is not null && byAssembly.TryGetValue(assembly, out var mod) ? mod.Id : null;

    /// <summary>"Name (modid)" of the mod owning <paramref name="assembly"/>, else the assembly's simple name ("?" for null).</summary>
    public string Describe(Assembly? assembly)
    {
        if (assembly is null)
        {
            return "?";
        }
        if (byAssembly.TryGetValue(assembly, out var mod))
        {
            return string.Equals(mod.Name, mod.Id, StringComparison.Ordinal) ? mod.Id : mod.Name + " (" + mod.Id + ")";
        }
        return assembly.GetName().Name ?? "?";
    }

    /// <summary>The mod (or assembly) of <paramref name="method"/>'s declaring type.</summary>
    public string Describe(MethodBase? method) => Describe(method?.DeclaringType?.Assembly);

    /// <summary>"Type.Method" of <paramref name="method"/>, for the log.</summary>
    public static string MethodName(MethodBase? method)
        => method is null ? "?" : (method.DeclaringType?.FullName ?? "?") + "." + method.Name;
}
