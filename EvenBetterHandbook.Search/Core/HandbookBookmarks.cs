using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The bookmarks file <c>ModConfig/evenbetterhandbook-bookmarks.json</c> (read by the game's <c>LoadModConfig</c>, written atomically
/// by EvenBetterHandbook as indented JSON with the same property names; public settable properties). Pure: no game reference.
/// </summary>
public sealed class HandbookBookmarksFile
{
    /// <summary>The file name under <c>ModConfig/</c>.</summary>
    public const string FileName = "evenbetterhandbook-bookmarks.json";

    /// <summary>
    /// The backup name for an unreadable bookmarks file <paramref name="path"/> made at <paramref name="time"/>:
    /// <c>&lt;path&gt;.bak-yyyyMMddHHmmss</c>, with <c>-2</c>, <c>-3</c>, ... appended while <paramref name="exists"/> reports the name
    /// taken (an existing backup is never overwritten).
    /// </summary>
    public static string BackupPath(string path, DateTime time, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(exists);
        string stem = path + ".bak-" + time.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string candidate = stem;
        for (int n = 2; exists(candidate); n++)
        {
            candidate = stem + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return candidate;
    }

    /// <summary>The format version written now.</summary>
    public const int CurrentVersion = 1;

    /// <summary>The format version of the file.</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>The bookmarked page codes in the order they were bookmarked (oldest first).</summary>
    public List<string?>? Bookmarks { get; set; } = new();
}

/// <summary>How the bookmarks were loaded.</summary>
public enum HandbookBookmarksLoadState
{
    /// <summary>Not loaded yet.</summary>
    NotLoaded = 0,

    /// <summary>There was no file: start empty, write one on the first change.</summary>
    Missing,

    /// <summary>The file was read.</summary>
    Loaded,

    /// <summary>
    /// The file could not be read: start empty, leave the file alone until the user changes a bookmark, and back it up before that
    /// first write (<see cref="HandbookBookmarks.BackupPending"/>).
    /// </summary>
    Corrupt,
}

/// <summary>
/// The user's bookmarks (pure): page codes in insertion order, global (not per world). Codes of pages the current world does not have
/// (a mod that is not installed) are kept; <see cref="Visible"/> leaves them out. Not thread-safe (main thread).
/// </summary>
public sealed class HandbookBookmarks
{
    private readonly List<string> codes = new();
    private readonly HashSet<string> set = new(StringComparer.Ordinal);

    /// <summary>The stored codes in insertion order (including the hidden ones).</summary>
    public IReadOnlyList<string> Codes => codes;

    /// <summary>Number of stored codes.</summary>
    public int Count => codes.Count;

    /// <summary>Increments on every load and every change.</summary>
    public int Revision { get; private set; }

    /// <summary>How the bookmarks were loaded.</summary>
    public HandbookBookmarksLoadState LoadState { get; private set; }

    /// <summary>
    /// The file could not be read and has not been backed up yet: back it up (<c>.bak</c>) before writing it, then call
    /// <see cref="BackupDone"/>. While the backup fails, do not write the file.
    /// </summary>
    public bool BackupPending { get; private set; }

    /// <summary>
    /// The bookmarks of <paramref name="file"/> (null: there was no file): blank codes are dropped, duplicates keep their first position.
    /// Replaces whatever was loaded before.
    /// </summary>
    public void Load(HandbookBookmarksFile? file)
    {
        codes.Clear();
        set.Clear();
        foreach (string code in Normalize(file?.Bookmarks))
        {
            codes.Add(code);
            set.Add(code);
        }
        LoadState = file is null ? HandbookBookmarksLoadState.Missing : HandbookBookmarksLoadState.Loaded;
        BackupPending = false;
        Revision++;
    }

    /// <summary>The file could not be read: start empty and remember to back it up before the first write.</summary>
    public void LoadFailed()
    {
        codes.Clear();
        set.Clear();
        LoadState = HandbookBookmarksLoadState.Corrupt;
        BackupPending = true;
        Revision++;
    }

    /// <summary>The unreadable file was backed up (or is gone): writes may replace it from now on.</summary>
    public void BackupDone() => BackupPending = false;

    /// <summary>Whether <paramref name="code"/> is bookmarked (ordinal). False for null or empty.</summary>
    public bool Contains(string? code) => !string.IsNullOrWhiteSpace(code) && set.Contains(code);

    /// <summary>
    /// Bookmarks <paramref name="code"/> (appended at the end) or removes its bookmark. Returns whether anything changed (false for a
    /// blank code, a code already bookmarked, or one that was not).
    /// </summary>
    public bool Set(string? code, bool bookmarked)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }
        if (bookmarked)
        {
            if (!set.Add(code))
            {
                return false;
            }
            codes.Add(code);
        }
        else
        {
            if (!set.Remove(code))
            {
                return false;
            }
            codes.Remove(code);
        }
        Revision++;
        return true;
    }

    /// <summary>The bookmarked codes for which <paramref name="exists"/> is true, in bookmark order.</summary>
    public List<string> Visible(Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        var result = new List<string>(codes.Count);
        foreach (string code in codes)
        {
            if (exists(code))
            {
                result.Add(code);
            }
        }
        return result;
    }

    /// <summary>A file holding the current bookmarks (a copy).</summary>
    public HandbookBookmarksFile ToFile() => new() { Version = HandbookBookmarksFile.CurrentVersion, Bookmarks = new List<string?>(codes) };

    /// <summary>
    /// <paramref name="raw"/> without null, empty or whitespace-only codes and without duplicates (ordinal; the first position wins).
    /// Null gives an empty list. Codes are kept verbatim (not trimmed).
    /// </summary>
    public static List<string> Normalize(IEnumerable<string?>? raw)
    {
        var result = new List<string>();
        if (raw is null)
        {
            return result;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? code in raw)
        {
            if (!string.IsNullOrWhiteSpace(code) && seen.Add(code))
            {
                result.Add(code);
            }
        }
        return result;
    }
}
