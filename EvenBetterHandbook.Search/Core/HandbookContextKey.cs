using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The global inputs every cached page depends on (pure, immutable; DES-0002 section 1): when any of them differs, no cached page can be trusted,
/// so the cache lives in another context directory and the build is a full one. Values only (strings, numbers, a sorted set): the runtime
/// gathers them. Equality and <see cref="Hash"/> cover every field.
/// </summary>
public sealed class HandbookContextKey : IEquatable<HandbookContextKey>
{
    /// <summary>The prefix of every context directory name (<see cref="DirectoryName"/>).</summary>
    public const string DirectoryPrefix = "ctx-";

    private readonly string modBuild = "";
    private readonly string gameVersion = "";
    private readonly string language = "";
    private readonly IReadOnlyList<string> patchOwners = Array.Empty<string>();

    /// <summary>The cache format version (<see cref="HandbookShardFormat.FormatVersion"/> by default).</summary>
    public int FormatVersion { get; init; } = HandbookShardFormat.FormatVersion;

    /// <summary>EvenBetterHandbook's build identity (the assembly's module version id). Null counts as "".</summary>
    public string ModBuild { get => modBuild; init => modBuild = value ?? ""; }

    /// <summary>The game version (long form, <c>GameVersion.LongGameVersion</c>). Null counts as "".</summary>
    public string GameVersion { get => gameVersion; init => gameVersion = value ?? ""; }

    /// <summary>The current language code. Null counts as "".</summary>
    public string Language { get => language; init => language = value ?? ""; }

    /// <summary>The calendar's hours per day (descriptions show times).</summary>
    public double HoursPerDay { get; init; }

    /// <summary>The calendar's days per month (descriptions show durations).</summary>
    public int DaysPerMonth { get; init; }

    /// <summary>The hash of the world configuration (computed by the runtime, e.g. a <see cref="HandbookFingerprint"/> of its JSON).</summary>
    public ulong WorldConfigHash { get; init; }

    /// <summary>The hash of the hotkey bindings (descriptions name keys; <see cref="HashHotkeys"/>).</summary>
    public ulong HotkeysHash { get; init; }

    /// <summary>Whether the client shows extended debug info (descriptions add codes).</summary>
    public bool ExtendedDebugInfo { get; init; }

    /// <summary>
    /// The foreign Harmony patch owners on the description call surface: distinct, non-empty, sorted ordinally (set from any collection;
    /// null counts as none).
    /// </summary>
    public IReadOnlyList<string> PatchOwners { get => patchOwners; init => patchOwners = NormalizeOwners(value); }

    /// <summary>The stable hash of every field (<see cref="HandbookFingerprint"/>).</summary>
    public ulong Hash
    {
        get
        {
            var fingerprint = new HandbookFingerprint()
                .Add("ebh-context")
                .Add(FormatVersion)
                .Add(modBuild)
                .Add(gameVersion)
                .Add(language)
                .Add(HoursPerDay)
                .Add(DaysPerMonth)
                .Add(WorldConfigHash)
                .Add(HotkeysHash)
                .Add(ExtendedDebugInfo)
                .Add(patchOwners.Count);
            foreach (string owner in patchOwners)
            {
                fingerprint.Add(owner);
            }
            return fingerprint.GetHash();
        }
    }

    /// <summary>The context's directory name: <see cref="DirectoryPrefix"/> + the hex <see cref="Hash"/> (filesystem safe).</summary>
    public string DirectoryName => DirectoryPrefix + HandbookFingerprint.ToHex(Hash);

    /// <summary>Whether <paramref name="name"/> has the form of a context directory name (<see cref="DirectoryName"/>).</summary>
    public static bool IsDirectoryName(string? name)
        => name is not null && name.StartsWith(DirectoryPrefix, StringComparison.Ordinal)
            && HandbookFingerprint.IsHex(name.AsSpan(DirectoryPrefix.Length));

    /// <summary>
    /// The hash of the hotkey bindings (code, key combination text), independent of their order (sorted pairs,
    /// <see cref="HandbookFingerprint.AddSortedPairs"/>); a null code counts as "".
    /// </summary>
    public static ulong HashHotkeys(IEnumerable<(string? Code, string? Combination)> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var pairs = new List<KeyValuePair<string, string?>>();
        foreach ((string? code, string? combination) in bindings)
        {
            pairs.Add(new KeyValuePair<string, string?>(code ?? "", combination));
        }
        return new HandbookFingerprint().Add("ebh-hotkeys").AddSortedPairs(pairs).GetHash();
    }

    /// <inheritdoc/>
    public bool Equals(HandbookContextKey? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }
        if (other is null || other.patchOwners.Count != patchOwners.Count)
        {
            return false;
        }
        for (int i = 0; i < patchOwners.Count; i++)
        {
            if (!string.Equals(patchOwners[i], other.patchOwners[i], StringComparison.Ordinal))
            {
                return false;
            }
        }
        return FormatVersion == other.FormatVersion
            && string.Equals(modBuild, other.modBuild, StringComparison.Ordinal)
            && string.Equals(gameVersion, other.gameVersion, StringComparison.Ordinal)
            && string.Equals(language, other.language, StringComparison.Ordinal)
            && HandbookFingerprint.CanonicalBits(HoursPerDay) == HandbookFingerprint.CanonicalBits(other.HoursPerDay)
            && DaysPerMonth == other.DaysPerMonth
            && WorldConfigHash == other.WorldConfigHash
            && HotkeysHash == other.HotkeysHash
            && ExtendedDebugInfo == other.ExtendedDebugInfo;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as HandbookContextKey);

    /// <inheritdoc/>
    public override int GetHashCode() => Hash.GetHashCode();

    private static IReadOnlyList<string> NormalizeOwners(IEnumerable<string?>? owners)
    {
        if (owners is null)
        {
            return Array.Empty<string>();
        }
        var set = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string? owner in owners)
        {
            if (!string.IsNullOrEmpty(owner))
            {
                set.Add(owner);
            }
        }
        if (set.Count == 0)
        {
            return Array.Empty<string>();
        }
        var list = new string[set.Count];
        set.CopyTo(list);
        return list;
    }
}

/// <summary>Which context directories to keep (pure).</summary>
public static class HandbookContextRetention
{
    /// <summary>Context directories kept by default (the most recently used ones).</summary>
    public const int DefaultKeep = 3;

    /// <summary>
    /// The context directories to delete so that only the <paramref name="keep"/> most recently used remain (<c>LastUsedUtc</c>, newest
    /// first; ties by name, ordinal; <paramref name="keep"/> below 0 counts as 0). <paramref name="current"/> (ordinal), when given, is
    /// never deleted and takes one of the kept places when it is in the list. Names given more than once count once (the latest use).
    /// </summary>
    public static List<string> SelectEvictions(IEnumerable<(string Name, DateTime LastUsedUtc)> contexts, string? current = null,
        int keep = DefaultKeep)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        var latest = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        foreach ((string name, DateTime lastUsed) in contexts)
        {
            if (name is null)
            {
                continue;
            }
            DateTime utc = HandbookShardFormat.ToUtc(lastUsed);
            if (!latest.TryGetValue(name, out DateTime seen) || utc > seen)
            {
                latest[name] = utc;
            }
        }
        int places = Math.Max(0, keep);
        if (current is not null && latest.Remove(current))
        {
            places = Math.Max(0, places - 1);
        }
        var list = new List<(string Name, DateTime LastUsedUtc)>(latest.Count);
        foreach ((string name, DateTime lastUsed) in latest)
        {
            list.Add((name, lastUsed));
        }
        list.Sort(static (a, b) =>
        {
            int c = b.LastUsedUtc.CompareTo(a.LastUsedUtc);
            return c != 0 ? c : string.CompareOrdinal(a.Name, b.Name);
        });
        var result = new List<string>();
        for (int i = places; i < list.Count; i++)
        {
            result.Add(list[i].Name);
        }
        return result;
    }
}
