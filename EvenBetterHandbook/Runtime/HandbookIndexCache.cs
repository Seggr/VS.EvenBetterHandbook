using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using EvenBetterHandbook.Vanilla;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace EvenBetterHandbook.Runtime;

/// <summary>A cached item page whose stack is among the current build's handbook stacks.</summary>
/// <param name="Index">The index into the build's handbook stacks.</param>
/// <param name="Stack">That stack.</param>
/// <param name="Entry">The cached index entry (full text).</param>
internal readonly record struct HandbookCachedStack(int Index, ItemStack Stack, HandbookEntry Entry);

/// <summary>A cache file loaded for a build.</summary>
/// <param name="BuildId">The build it was loaded for (dropped when another build runs by then).</param>
/// <param name="Stacks">Cached item pages mapped to the build's stacks by page code.</param>
/// <param name="Others">Every other cached entry (custom, recipe and mod pages; item pages whose stack is gone).</param>
/// <param name="ElapsedMs">Time spent reading and mapping (background).</param>
internal sealed record HandbookCacheLoad(long BuildId, List<HandbookCachedStack> Stacks, List<HandbookEntry> Others, long ElapsedMs);

/// <summary>
/// The on-disk index cache: per mod setup (fingerprint: <see cref="HandbookCacheFingerprint"/> of EvenBetterHandbook's cache schema,
/// version and build, the game version, the language, the enabled mods, the handbook stack count and the hotkey bindings) one file
/// <c>&lt;fingerprint&gt;.ebhcache</c> (<see cref="HandbookIndexCacheFormat"/>) in <c>Cache/evenbetterhandbook</c> under the game's data
/// folder, holding the indexed entries of the last complete build. Loaded on a background thread at world load
/// (<see cref="BeginLoad"/>, picked up by the main thread with <see cref="TakeLoaded"/>), written on a background thread after a build
/// reached "ready" (<see cref="BeginWrite"/>: temp file, then replace; writes never overlap, process-wide). A file that is damaged or
/// not a cache of this setup (<see cref="HandbookIndexCacheFormat.IsCorruption"/>) is deleted and logged once; one that cannot be read
/// for another reason (in use, access denied, a disk error) is kept and logged once. Only the <see cref="HandbookIndexCacheEviction.DefaultKeep"/> most recently used files are kept (a load counts as
/// a use). Everything here contains its failures.
/// </summary>
internal sealed class HandbookIndexCache
{
    private readonly ILogger logger;
    private readonly HandbookOnceLog once;
    private readonly string directory;
    /// <summary>Process-wide: a write of an ended session (still running in the background) must not overlap the next session's.</summary>
    private static readonly object WriteGate = new();
    private HandbookCacheLoad? loaded;
    private volatile bool loadMissed;

    public HandbookIndexCache(ILogger logger, HandbookOnceLog once, string? directory = null)
    {
        this.logger = logger;
        this.once = once;
        this.directory = directory ?? DefaultDirectory;
    }

    /// <summary><c>Cache/evenbetterhandbook</c> under the game's data folder.</summary>
    public static string DefaultDirectory => Path.Combine(GamePaths.Cache, EvenBetterHandbookModSystem.ModId);

    /// <summary>
    /// The fingerprint of this game session's mod setup for <paramref name="stackCount"/> handbook stacks, including the hotkey
    /// bindings (item descriptions name keys). Main thread (reads the mod loader, the language and the hotkeys).
    /// </summary>
    public static string Fingerprint(ICoreClientAPI capi, int stackCount)
    {
        var bindings = new List<(string? Code, string? Combination)>();
        try
        {
            foreach (KeyValuePair<string, HotKey> pair in capi.Input.HotKeys)
            {
                KeyCombination? keys = pair.Value?.CurrentMapping;
                bindings.Add((pair.Key, keys is null
                    ? ""
                    : string.Join(",", keys.KeyCode, keys.SecondKeyCode?.ToString() ?? "", keys.Ctrl ? 1 : 0, keys.Alt ? 1 : 0, keys.Shift ? 1 : 0)));
            }
        }
        catch (Exception)
        {
            // Unreadable: the bindings hashed so far (an incomplete list only means a cache miss more often).
        }
        string hotkeys = HandbookCacheFingerprint.HotkeysHash(bindings);
        var mods = new List<(string Id, string Version)>();
        foreach (Mod mod in capi.ModLoader.Mods)
        {
            if (mod?.Info is { } info)
            {
                mods.Add((info.ModID ?? "", info.Version ?? ""));
            }
        }
        string modVersion = capi.ModLoader.GetMod(EvenBetterHandbookModSystem.ModId)?.Info?.Version ?? "";
        string build = typeof(HandbookIndexCache).Assembly.ManifestModule.ModuleVersionId.ToString("N");
        return HandbookCacheFingerprint.Compute(new HandbookCacheKey(HandbookIndexCacheFormat.SchemaVersion, modVersion, build,
            GameVersion.LongGameVersion ?? "", Lang.CurrentLocale ?? "", mods, stackCount, hotkeys));
    }

    // ---------- load ----------

    /// <summary>
    /// Starts loading the cache file of <paramref name="fingerprint"/> on a background thread and maps its item pages onto
    /// <paramref name="stacks"/> (by page code). The result waits for <see cref="TakeLoaded"/>; nothing when there is no file.
    /// </summary>
    public void BeginLoad(string fingerprint, ItemStack[] stacks, long buildId)
    {
        if (!HandbookCacheFingerprint.IsValid(fingerprint))
        {
            loadMissed = true;
            return;
        }
        Task.Run(() =>
        {
            try
            {
                if (!Load(fingerprint, stacks, buildId))
                {
                    loadMissed = true;
                }
            }
            catch (Exception ex)
            {
                loadMissed = true;
                if (once.First("cache-load-failed"))
                {
                    logger.Warning("[EvenBetterHandbook] loading the index cache failed; the handbook builds without it: {0}", ex.Message);
                }
            }
        });
    }

    /// <summary>The loaded cache, once (main thread); null while loading, after it was taken, or when there was none.</summary>
    public HandbookCacheLoad? TakeLoaded() => Interlocked.Exchange(ref loaded, null);

    /// <summary>The load started by <see cref="BeginLoad"/> ended without a cache (no file, unreadable, failed): nothing will arrive.</summary>
    public bool LoadMissed => loadMissed;

    /// <summary>Loads and maps the file; true when a result was published for <see cref="TakeLoaded"/>.</summary>
    private bool Load(string fingerprint, ItemStack[] stacks, long buildId)
    {
        var watch = Stopwatch.StartNew();
        string path = Path.Combine(directory, HandbookIndexCacheFormat.FileName(fingerprint));
        if (!File.Exists(path))
        {
            logger.VerboseDebug("[EvenBetterHandbook] no index cache for this mod setup ({0}); the handbook builds from scratch.", fingerprint);
            return false;
        }
        List<HandbookEntry> entries;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            entries = HandbookIndexCacheFormat.Read(stream, fingerprint);
        }
        catch (Exception ex) when (HandbookIndexCacheFormat.IsCorruption(ex))
        {
            TryDelete(path);
            if (once.First("cache-unreadable"))
            {
                logger.Notification("[EvenBetterHandbook] the index cache {0} could not be used and was deleted ({1}); the handbook builds from scratch.",
                    Path.GetFileName(path), ex.Message);
            }
            return false;
        }
        catch (Exception ex)
        {
            // Not the file's fault (in use by another game instance, access denied, a disk error): keep it for the next load.
            if (once.First("cache-unavailable"))
            {
                logger.Notification("[EvenBetterHandbook] the index cache {0} could not be read now and is kept ({1}); the handbook builds from scratch.",
                    Path.GetFileName(path), ex.Message);
            }
            return false;
        }
        try
        {
            // A load is a use: keeps this setup's file among the most recently used ones.
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception)
        {
        }

        // Vanilla's page code per stack (later stacks win, like the page registry). Read-only on the stacks, like the page worker.
        var byCode = new Dictionary<string, int>(stacks.Length, StringComparer.Ordinal);
        for (int i = 0; i < stacks.Length; i++)
        {
            ItemStack stack = stacks[i];
            if (stack?.Collectible is null)
            {
                continue;
            }
            try
            {
                byCode[VanillaHandbook.PageCodeForStack(stack)] = i;
            }
            catch (Exception)
            {
                // That stack's page is left to the build.
            }
        }
        var mapped = new List<HandbookCachedStack>(Math.Min(entries.Count, stacks.Length));
        var others = new List<HandbookEntry>();
        foreach (HandbookEntry entry in entries)
        {
            if (string.Equals(entry.CategoryCode, HandbookTabs.Stack, StringComparison.Ordinal) && byCode.TryGetValue(entry.Key, out int index))
            {
                mapped.Add(new HandbookCachedStack(index, stacks[index], entry));
            }
            else
            {
                others.Add(entry);
            }
        }
        Volatile.Write(ref loaded, new HandbookCacheLoad(buildId, mapped, others, watch.ElapsedMilliseconds));
        return true;
    }

    // ---------- write ----------

    /// <summary>
    /// Writes <paramref name="entries"/> (a snapshot) as the cache of <paramref name="fingerprint"/> on a background thread (temp file,
    /// then replace), then deletes all but the most recently used cache files. Writes never overlap.
    /// </summary>
    public void BeginWrite(string fingerprint, IReadOnlyList<HandbookEntry> entries)
    {
        if (!HandbookCacheFingerprint.IsValid(fingerprint) || entries.Count == 0)
        {
            return;
        }
        Task.Run(() =>
        {
            lock (WriteGate)
            {
                Write(fingerprint, entries);
            }
        });
    }

    private void Write(string fingerprint, IReadOnlyList<HandbookEntry> entries)
    {
        var watch = Stopwatch.StartNew();
        string path = Path.Combine(directory, HandbookIndexCacheFormat.FileName(fingerprint));
        string temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                HandbookIndexCacheFormat.Write(stream, fingerprint, entries);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            long size = new FileInfo(path).Length;
            logger.Notification("[EvenBetterHandbook] index cache written: {0} pages, {1:N0} KB, {2} ms ({3}).", entries.Count, size / 1024,
                watch.ElapsedMilliseconds, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            if (once.First("cache-write-failed"))
            {
                logger.Warning("[EvenBetterHandbook] writing the index cache failed (the next world load builds from scratch): {0}", ex.Message);
            }
            return;
        }
        Evict();
    }

    /// <summary>Deletes all but the most recently used cache files, and temp files left by an interrupted write.</summary>
    private void Evict()
    {
        try
        {
            var dir = new DirectoryInfo(directory);
            if (!dir.Exists)
            {
                return;
            }
            var files = new List<(string Path, DateTime LastUsedUtc)>();
            foreach (FileInfo file in dir.GetFiles("*" + HandbookIndexCacheFormat.Extension))
            {
                files.Add((file.FullName, file.LastWriteTimeUtc));
            }
            foreach (string stale in HandbookIndexCacheEviction.SelectEvictions(files, HandbookIndexCacheEviction.DefaultKeep))
            {
                TryDelete(stale);
            }
            DateTime cutoff = DateTime.UtcNow.AddHours(-1);
            foreach (FileInfo temp in dir.GetFiles("*" + HandbookIndexCacheFormat.Extension + ".tmp"))
            {
                if (temp.LastWriteTimeUtc < cutoff)
                {
                    TryDelete(temp.FullName);
                }
            }
        }
        catch (Exception ex)
        {
            logger.VerboseDebug("[EvenBetterHandbook] cleaning up old index cache files failed: {0}", ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
        }
    }
}
