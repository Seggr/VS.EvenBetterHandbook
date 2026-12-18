using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Pure helpers for reporting other mods' Harmony patches on the vanilla handbook methods EvenBetterHandbook bypasses or re-routes.
/// </summary>
public static class HandbookPatchOwners
{
    /// <summary>The distinct non-empty owners other than <paramref name="ownId"/>, sorted ordinally.</summary>
    public static IReadOnlyList<string> Foreign(IEnumerable<string?>? owners, string ownId)
    {
        if (owners is null)
        {
            return Array.Empty<string>();
        }
        return owners
            .Where(o => !string.IsNullOrEmpty(o) && !string.Equals(o, ownId, StringComparison.Ordinal))
            .Select(o => o!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(o => o, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Whether one of <paramref name="patches"/> (owner, patch method) is ours: owner <paramref name="ownId"/> and a patch method
    /// <paramref name="isOurs"/> accepts (TODO-0031: a patch's presence is read from Harmony, never remembered in a flag, as another mod's
    /// <c>UnpatchAll(null)</c> can remove it at any time). Null lists and entries count as none. Never throws for a null patch method.
    /// </summary>
    public static bool HasOwn<T>(IEnumerable<(string? Owner, T? Method)>? patches, string ownId, Func<T, bool> isOurs) where T : class
    {
        ArgumentNullException.ThrowIfNull(isOurs);
        if (patches is null)
        {
            return false;
        }
        foreach ((string? owner, T? method) in patches)
        {
            if (method is not null && string.Equals(owner, ownId, StringComparison.Ordinal) && isOurs(method))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether the foreign pass over vanilla's page list builder is worth running: another mod has a postfix or a finalizer on it
    /// (prefixes and transpilers only act on vanilla's own body, which the pass skips).
    /// </summary>
    public static bool NeedsForeignPass(IEnumerable<string?>? postfixOwners, IEnumerable<string?>? finalizerOwners, string ownId)
        => Foreign(postfixOwners, ownId).Count > 0 || Foreign(finalizerOwners, ownId).Count > 0;

    /// <summary>
    /// Whether Harmony (the game's 2.x) skips a prefix once an earlier prefix chose to skip the original (as EvenBetterHandbook's replacing
    /// prefix on vanilla's page list builder does): a prefix that "affects the original" is skipped then, i.e. one that returns
    /// <c>bool</c>, or takes a parameter other than <c>__instance</c> / <c>__originalMethod</c> / <c>__state</c> that is passed by
    /// reference or is of a reference type (e.g. <c>ref __result</c>, <c>__args</c>, a <c>___field</c>). A void prefix taking only
    /// value-type or those special parameters still runs. Never throws (null parameters count as none).
    /// </summary>
    public static bool PrefixSkippedWhenOriginalSkipped(bool returnsBool, IEnumerable<(string? Name, bool IsByRef, bool IsValueType)>? parameters)
    {
        if (returnsBool)
        {
            return true;
        }
        if (parameters is null)
        {
            return false;
        }
        foreach ((string? name, bool isByRef, bool isValueType) in parameters)
        {
            if (name is "__instance" or "__originalMethod" or "__state")
            {
                continue;
            }
            if (isByRef || !isValueType)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The source method a compiler-generated member belongs to: the name between <c>&lt;</c> and <c>&gt;</c> of
    /// <paramref name="methodName"/> (a lambda <c>&lt;FilterItems&gt;b__51_0</c>, a local function <c>&lt;Foo&gt;g__Bar|3_0</c>), else of
    /// <paramref name="nestedTypeName"/> (an iterator / async state machine <c>&lt;LoadAsync&gt;d__12</c> whose method is
    /// <c>MoveNext</c>); null when neither names one (e.g. a display class's own constructor). Never throws.
    /// </summary>
    public static string? CompilerGeneratedSource(string? nestedTypeName, string? methodName)
        => Bracketed(methodName) ?? Bracketed(nestedTypeName);

    private static string? Bracketed(string? name)
    {
        if (string.IsNullOrEmpty(name) || name[0] != '<')
        {
            return null;
        }
        int end = name.IndexOf('>', 1);
        return end > 1 ? name.Substring(1, end - 1) : null;
    }
}

/// <summary>Remembers which messages were logged this session (pure, thread-safe): <see cref="First"/> is true once per key.</summary>
public sealed class HandbookOnceLog
{
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);

    /// <summary>True the first time <paramref name="key"/> is seen since the last <see cref="Clear"/>.</summary>
    public bool First(string key)
    {
        lock (seen)
        {
            return seen.Add(key ?? "");
        }
    }

    /// <summary>Forgets every key (a new session).</summary>
    public void Clear()
    {
        lock (seen)
        {
            seen.Clear();
        }
    }
}
