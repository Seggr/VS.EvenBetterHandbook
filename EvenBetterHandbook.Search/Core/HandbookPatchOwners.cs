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
    /// Whether the foreign pass over vanilla's page list builder is worth running: another mod has a postfix or a finalizer on it
    /// (prefixes and transpilers only act on vanilla's own body, which the pass skips).
    /// </summary>
    public static bool NeedsForeignPass(IEnumerable<string?>? postfixOwners, IEnumerable<string?>? finalizerOwners, string ownId)
        => Foreign(postfixOwners, ownId).Count > 0 || Foreign(finalizerOwners, ownId).Count > 0;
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
