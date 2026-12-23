using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// Names the code a cache entry was made with, the same after every start: assemblies by module version id (or a hash of their source, for
/// mods compiled from source) and the assemblies of Harmony patches. Made on the main thread (<see cref="Capture"/> reads the mod list), then
/// used by one thread at a time (it memoizes).
/// </summary>
internal sealed class HandbookCodeIdentity
{
    private readonly Dictionary<Assembly, string> modSources = new();
    private readonly Dictionary<Assembly, string> assemblyIdentity = new();
    private readonly Dictionary<MethodBase, List<string>> patchIdentity = new();

    private HandbookCodeIdentity()
    {
    }

    /// <summary>Notes which mod's source each assembly came from (main thread).</summary>
    public static HandbookCodeIdentity Capture(ICoreClientAPI capi)
    {
        var result = new HandbookCodeIdentity();
        foreach (Mod mod in capi.ModLoader.Mods)
        {
            if (mod?.Systems is null || string.IsNullOrWhiteSpace(mod.Info?.ModID) || string.IsNullOrEmpty(mod.SourcePath))
            {
                continue;
            }
            foreach (ModSystem system in mod.Systems)
            {
                Assembly? assembly = system?.GetType().Assembly;
                if (assembly is not null && !result.modSources.ContainsKey(assembly))
                {
                    result.modSources[assembly] = mod.SourcePath;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// The code identities of every Harmony patch (prefix, postfix, transpiler, finalizer) on <paramref name="method"/> except
    /// EvenBetterHandbook's own: the assembly of each patch method's declaring type (memoized, sorted, distinct).
    /// </summary>
    public List<string> Patches(MethodBase method)
    {
        if (patchIdentity.TryGetValue(method, out List<string>? known))
        {
            return known;
        }
        var owners = new SortedSet<string>(StringComparer.Ordinal);
        if (Harmony.GetPatchInfo(method) is { } info)
        {
            foreach (IEnumerable<Patch> patches in new IEnumerable<Patch>[] { info.Prefixes, info.Postfixes, info.Transpilers, info.Finalizers })
            {
                foreach (Patch patch in patches ?? Array.Empty<Patch>())
                {
                    if (patch is null || string.Equals(patch.owner, EvenBetterHandbookModSystem.HarmonyId, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    MethodInfo? patchMethod = patch.PatchMethod;
                    Assembly? assembly = patchMethod?.DeclaringType?.Assembly ?? patchMethod?.Module.Assembly;
                    owners.Add(assembly is null ? "?" + patch.owner : Of(assembly));
                }
            }
        }
        var list = owners.ToList();
        patchIdentity[method] = list;
        return list;
    }

    /// <summary>
    /// An assembly's code identity (memoized): its name and module version id; for an assembly compiled in memory from a mod's source
    /// (no file location, the mod's source path known) its name and a hash of that source instead, as such an assembly gets a new
    /// module version id on every compile. Throws when neither can be read (the caller's stack then has no fingerprint).
    /// </summary>
    public string Of(Assembly assembly)
    {
        if (assembly is null)
        {
            return "?";
        }
        if (assemblyIdentity.TryGetValue(assembly, out string? known))
        {
            return known;
        }
        string name = assembly.GetName().Name ?? "?";
        string identity;
        if (string.IsNullOrEmpty(assembly.Location) && modSources.TryGetValue(assembly, out string? source))
        {
            identity = name + ":src:" + HandbookFingerprint.ToHex(SourceHash(source));
        }
        else
        {
            identity = name + ":" + assembly.ManifestModule.ModuleVersionId.ToString("N");
        }
        assemblyIdentity[assembly] = identity;
        return identity;
    }

    /// <summary>The hash of a mod's source: a file's bytes, or every <c>*.cs</c> file of a folder (relative path and bytes, sorted).</summary>
    private static ulong SourceHash(string path)
    {
        var fp = new HandbookFingerprint().Add("ebh-source");
        if (File.Exists(path))
        {
            // In chunks: the source may be a mod zip with assets.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            byte[] buffer = new byte[1 << 20];
            int read;
            while ((read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)) > 0)
            {
                fp.AddBytes(buffer.AsSpan(0, read));
            }
            return fp.GetHash();
        }
        if (!Directory.Exists(path))
        {
            throw new FileNotFoundException("the mod source is gone", path);
        }
        var files = Directory.GetFiles(path, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(path, f).Replace('\\', '/'), Full: f))
            .OrderBy(f => f.Relative, StringComparer.Ordinal)
            .ToList();
        fp.Add(files.Count);
        foreach ((string relative, string full) in files)
        {
            fp.Add(relative).AddBytes(File.ReadAllBytes(full));
        }
        return fp.GetHash();
    }
}
