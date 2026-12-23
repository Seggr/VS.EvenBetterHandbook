using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EvenBetterHandbook.Core;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// The page index's files (DES-0005 section 7): <c>&lt;root&gt;/&lt;key&gt;/</c> with one facts file per asset domain and one table of
/// ingredient matches per set of items. The key names the game and logic version; everything finer is in the fingerprints, so worlds with
/// other mods share the folder. Contains its failures: what cannot be read is made again, what cannot be written is made again next time.
/// One thread at a time.
/// </summary>
internal sealed class PageIndexStore
{
    /// <summary>Folders kept (this one included): two game versions side by side, and one to spare.</summary>
    public const int KeepFolders = 3;

    /// <summary>Tables of ingredient matches kept: worlds with other mods, changing between them.</summary>
    public const int KeepTables = 4;

    public const string KeyDumpName = "page-index-key.txt";
    public const string PreviousKeyDumpName = "page-index-key.prev.txt";

    private readonly string root;
    private readonly ulong key;
    private readonly DateTime now;
    private readonly Action<string, string> warn;
    private readonly HashSet<string> unread = new(StringComparer.Ordinal);

    /// <param name="root">The folder of every page index.</param>
    /// <param name="key">What the files depend on as a whole (game and logic version).</param>
    /// <param name="utcNow">The time now.</param>
    /// <param name="warn">Gets every failure: the file, and what was wrong.</param>
    public PageIndexStore(string root, ulong key, DateTime utcNow, Action<string, string> warn)
    {
        this.root = root;
        this.key = key;
        now = utcNow;
        this.warn = warn;
        Folder = Path.Combine(root, HandbookFingerprint.ToHex(key));
    }

    /// <summary>The folder of this version's files.</summary>
    public string Folder { get; }

    /// <summary>Reads the saved facts of <paramref name="owners"/> (asset domains).</summary>
    public PageFactsCache LoadFacts(IEnumerable<string> owners)
    {
        ArgumentNullException.ThrowIfNull(owners);
        var cache = new PageFactsCache(PageFactsCache.Day(now));
        foreach (string owner in owners.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (Read(owner, PageFactsFormat.Extension, PageFactsFormat.Read) is { } entries)
            {
                cache.Load(owner, entries);
            }
        }
        return cache;
    }

    /// <summary>Writes the facts files that changed; returns how many.</summary>
    public int SaveFacts(PageFactsCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        int written = 0;
        foreach ((string owner, List<PageFactsEntry> entries) in cache.TakeChanges())
        {
            if (entries.Count == 0)
            {
                Delete(PathOf(owner, PageFactsFormat.Extension));
            }
            else if (Write(owner, PageFactsFormat.Extension, w => PageFactsFormat.Write(w, entries)))
            {
                written++;
            }
        }
        return written;
    }

    /// <summary>
    /// The table <paramref name="name"/> (<see cref="PageIngredientTable.NameFor"/>); without it the one used last, which still answers for
    /// every item that did not change. Null: none.
    /// </summary>
    public PageIngredientTable? LoadTable(string name)
    {
        if (Read(name, PageIngredientTable.Extension, PageIngredientTable.Read) is { } exact)
        {
            Touch(PathOf(name, PageIngredientTable.Extension));
            return exact;
        }
        foreach (string path in Tables())
        {
            if (ReadFile(path, null, PageIngredientTable.Read) is { } table)
            {
                return table;
            }
        }
        return null;
    }

    /// <summary>Writes a table and removes the ones not used for longest.</summary>
    public bool SaveTable(string name, PageIngredientTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        bool written = Write(name, PageIngredientTable.Extension, table.Write);
        foreach (string path in Tables().Skip(KeepTables))
        {
            Delete(path);
        }
        return written;
    }

    /// <summary>Reads the saved outputs of items used in many recipes.</summary>
    public PageOutputsTable LoadOutputs()
        => new(Read(PageOutputsTable.Owner, PageOutputsTable.Extension, PageOutputsTable.Read) ?? new List<PageOutputsEntry>(), PageFactsCache.Day(now));

    /// <summary>Writes them.</summary>
    public bool SaveOutputs(IReadOnlyCollection<PageOutputsEntry> entries)
        => Write(PageOutputsTable.Owner, PageOutputsTable.Extension, w => PageOutputsTable.Write(w, entries));

    /// <summary>
    /// The key dump (config <c>LogPageIndexKeyDump</c>): writes it as <see cref="KeyDumpName"/>, the one before becomes
    /// <see cref="PreviousKeyDumpName"/>. Null: the switch is off, both are deleted, so a dump found later is of a load that wrote one.
    /// </summary>
    public void WriteKeyDump(Action<TextWriter>? write)
    {
        string path = Path.Combine(Folder, KeyDumpName);
        string previous = Path.Combine(Folder, PreviousKeyDumpName);
        try
        {
            if (write is null)
            {
                File.Delete(path);
                File.Delete(previous);
                return;
            }
            Directory.CreateDirectory(Folder);
            using (var writer = new StreamWriter(path + ".tmp", append: false))
            {
                write(writer);
            }
            if (File.Exists(path))
            {
                File.Move(path, previous, overwrite: true);
            }
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing was ever saved: nothing to delete.
        }
        catch (Exception ex)
        {
            warn(path, ex.Message);
        }
    }

    /// <summary>
    /// Marks the folder as used and removes what nothing uses: folders of other versions beyond <see cref="KeepFolders"/>, facts of mods
    /// that were not there for <see cref="PageFactsCache.RetentionDays"/> (a used file is written at least once a week), temporary files of
    /// an interrupted write.
    /// </summary>
    public void Clean(IReadOnlySet<string> presentOwners)
    {
        ArgumentNullException.ThrowIfNull(presentOwners);
        try
        {
            if (!Directory.Exists(Folder))
            {
                return;
            }
            Directory.SetLastWriteTimeUtc(Folder, now);
            var present = presentOwners.Select(o => PageIndexFile.FileName(o, PageFactsFormat.Extension)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.GetFiles(Folder))
            {
                TimeSpan age = now - File.GetLastWriteTimeUtc(path);
                bool stale = path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? age > TimeSpan.FromHours(1)
                    : path.EndsWith(PageFactsFormat.Extension, StringComparison.OrdinalIgnoreCase)
                        && !present.Contains(Path.GetFileName(path)) && age > TimeSpan.FromDays(PageFactsCache.RetentionDays);
                if (stale)
                {
                    Delete(path);
                }
            }
            string name = Path.GetFileName(Folder);
            IEnumerable<(string, DateTime)> folders = new DirectoryInfo(root).GetDirectories()
                .Where(d => d.Name.Length == name.Length && d.Name.All(char.IsAsciiHexDigit))
                .Select(d => (d.Name, d.LastWriteTimeUtc));
            foreach (string old in HandbookContextRetention.SelectEvictions(folders, name, KeepFolders))
            {
                Directory.Delete(Path.Combine(root, old), recursive: true);
            }
        }
        catch (Exception ex)
        {
            warn(Folder, ex.Message);
        }
    }

    private string PathOf(string owner, string extension) => Path.Combine(Folder, PageIndexFile.FileName(owner, extension));

    /// <summary>The tables, the one used last first.</summary>
    private List<string> Tables()
    {
        try
        {
            return Directory.Exists(Folder)
                ? Directory.GetFiles(Folder, "*" + PageIngredientTable.Extension).OrderByDescending(File.GetLastWriteTimeUtc).ThenBy(p => p, StringComparer.Ordinal).ToList()
                : new List<string>();
        }
        catch (Exception ex)
        {
            warn(Folder, ex.Message);
            return new List<string>();
        }
    }

    private T? Read<T>(string owner, string extension, Func<BinaryReader, T> read) where T : class => ReadFile(PathOf(owner, extension), owner, read);

    private T? ReadFile<T>(string path, string? owner, Func<BinaryReader, T> read) where T : class
    {
        PageIndexReadResult<T> result;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
            result = PageIndexFile.Read(stream, key, owner, read);
        }
        catch (Exception ex)
        {
            // The file could not be opened: another program has it, or it may not be read.
            result = new PageIndexReadResult<T>(PageIndexReadStatus.IoError, null, ex.GetType().Name + ": " + ex.Message);
        }
        if (result.Status == PageIndexReadStatus.Ok)
        {
            return result.Content;
        }
        warn(path, result.Error ?? "?");
        if (result.Status == PageIndexReadStatus.Unusable)
        {
            Delete(path);
        }
        else
        {
            // It may be fine next time: this session must not write over it with less.
            unread.Add(path);
        }
        return null;
    }

    private bool Write(string owner, string extension, Action<BinaryWriter> write)
    {
        string path = PathOf(owner, extension);
        if (unread.Contains(path))
        {
            return false;
        }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Folder);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                PageIndexFile.Write(stream, key, owner, write);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            warn(path, ex.Message);
            Delete(temp);
            return false;
        }
    }

    private void Touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, now);
        }
        catch (Exception ex)
        {
            warn(path, ex.Message);
        }
    }

    private void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            warn(path, ex.Message);
        }
    }
}
