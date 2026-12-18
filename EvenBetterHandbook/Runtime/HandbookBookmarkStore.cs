using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using EvenBetterHandbook.Core;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// The user's bookmarks (<see cref="HandbookBookmarks"/>) and their file <c>ModConfig/evenbetterhandbook-bookmarks.json</c>: global,
/// not per world. Loaded once per game session on first use (<c>LoadModConfig</c>); written on every change, atomically (a temp file next
/// to it, then replaced: the game's <c>StoreModConfig</c> is a plain <c>File.WriteAllText</c>, which a crash mid-write leaves
/// truncated). A file that cannot be read is logged, the bookmarks start empty, and the file stays untouched until the user changes a
/// bookmark: it is then copied to <c>.bak-yyyyMMddHHmmss</c> first (never over an existing backup; while that copy fails, nothing is
/// written). Main thread.
/// </summary>
internal sealed class HandbookBookmarkStore
{
    /// <summary>Like the game's <c>StoreModConfig</c> (Newtonsoft, indented, property names as declared), which reads it back.</summary>
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private HandbookBookmarks? data;
    private bool saveFailureLogged;

    public HandbookBookmarkStore(ICoreClientAPI capi, ILogger logger)
    {
        this.capi = capi;
        this.logger = logger;
    }

    private HandbookBookmarks Data => data ??= Load();

    /// <summary>Every stored page code in bookmark order (including pages this world does not have).</summary>
    public IReadOnlyList<string> Codes => Data.Codes;

    /// <summary>Increments on every change (0 before the first use).</summary>
    public int Revision => data?.Revision ?? 0;

    /// <summary>Whether <paramref name="pageCode"/> is bookmarked.</summary>
    public bool Contains(string? pageCode) => Data.Contains(pageCode);

    /// <summary>The bookmarked codes <paramref name="exists"/> accepts, in bookmark order.</summary>
    public List<string> Visible(System.Func<string, bool> exists) => Data.Visible(exists);

    /// <summary>Bookmarks or un-bookmarks <paramref name="pageCode"/> and writes the file. Returns whether anything changed.</summary>
    public bool Set(string? pageCode, bool bookmarked)
    {
        HandbookBookmarks bookmarks = Data;
        if (!bookmarks.Set(pageCode, bookmarked))
        {
            return false;
        }
        Save(bookmarks);
        return true;
    }

    private HandbookBookmarks Load()
    {
        var bookmarks = new HandbookBookmarks();
        try
        {
            bookmarks.Load(capi.LoadModConfig<HandbookBookmarksFile>(HandbookBookmarksFile.FileName));
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] ModConfig/{0} could not be read; the bookmarks start empty and the file is left as it is until a bookmark changes (it is then backed up as .bak first): {1}",
                HandbookBookmarksFile.FileName, ex.Message);
            bookmarks.LoadFailed();
        }
        return bookmarks;
    }

    private void Save(HandbookBookmarks bookmarks)
    {
        string path = Path.Combine(GamePaths.ModConfig, HandbookBookmarksFile.FileName);
        if (bookmarks.BackupPending)
        {
            try
            {
                if (File.Exists(path))
                {
                    string backup = HandbookBookmarksFile.BackupPath(path, DateTime.Now, File.Exists);
                    File.Copy(path, backup, overwrite: false);
                    logger.Notification("[EvenBetterHandbook] the unreadable ModConfig/{0} was backed up as {1} and is replaced now.",
                        HandbookBookmarksFile.FileName, Path.GetFileName(backup));
                }
                bookmarks.BackupDone();
            }
            catch (Exception ex)
            {
                logger.Warning("[EvenBetterHandbook] backing up the unreadable ModConfig/{0} failed; the bookmarks are not saved (they last until the game closes): {1}",
                    HandbookBookmarksFile.FileName, ex.Message);
                return;
            }
        }
        string temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(GamePaths.ModConfig);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, bookmarks.ToFile(), JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception)
            {
            }
            if (!saveFailureLogged)
            {
                saveFailureLogged = true;
                logger.Warning("[EvenBetterHandbook] saving ModConfig/{0} failed: {1}", HandbookBookmarksFile.FileName, ex.Message);
            }
        }
    }
}
