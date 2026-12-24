using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// <c>Harmony.GetPatchInfo</c> for questions asked at every page. Harmony keeps the patches of a method as JSON bytes and reads them anew at
/// every call, which for the methods a page looks at takes milliseconds; it puts a new array there whenever somebody patches or unpatches the
/// method. So what was read stays right as long as the array is the same one. When Harmony keeps them another way every call asks Harmony.
/// Any thread.
/// </summary>
internal static class PagePatchInfo
{
    private sealed record Read(byte[] Bytes, Patches? Info);

    private static readonly Dictionary<MethodBase, byte[]>? State = Find();
    private static readonly ConcurrentDictionary<MethodBase, Read> Known = new();

    /// <summary>Whether Harmony keeps its patches the known way.</summary>
    public static bool Remembers => State is not null;

    /// <summary>The patches on <paramref name="method"/>, or null. Not to be changed.</summary>
    public static Patches? Of(MethodBase? method)
    {
        if (method is null)
        {
            return null;
        }
        if (State is null)
        {
            return Harmony.GetPatchInfo(method);
        }
        byte[]? now;
        // As Harmony does.
        lock (State)
        {
            State.TryGetValue(method, out now);
        }
        if (now is null)
        {
            return null;
        }
        if (Known.TryGetValue(method, out Read? read) && ReferenceEquals(read.Bytes, now))
        {
            return read.Info;
        }
        // Patched again between the two: then these patches are kept with the older array, and the next call reads them again.
        Patches? info = Harmony.GetPatchInfo(method);
        Known[method] = new Read(now, info);
        return info;
    }

    private static Dictionary<MethodBase, byte[]>? Find()
    {
        try
        {
            return AccessTools.Field(typeof(Harmony).Assembly.GetType("HarmonyLib.HarmonySharedState"), "state")?.GetValue(null) as Dictionary<MethodBase, byte[]>;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
