using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookBookmarks"/> and <see cref="HandbookBookmarksFile"/>: loading, corrupt files, changes, visibility.</summary>
public sealed class HandbookBookmarksTests
{
    private static HandbookBookmarksFile File(params string?[] codes) => new() { Bookmarks = new List<string?>(codes) };

    [Fact]
    public void NormalizeDropsBlanksAndDuplicatesKeepingFirstPosition()
    {
        List<string> n = HandbookBookmarks.Normalize(new[] { "b", null, "", "  ", "\t", "a", "b", "c", "a" });
        Assert.Equal(new[] { "b", "a", "c" }, n);
    }

    [Fact]
    public void NormalizeKeepsCodesVerbatim()
    {
        Assert.Equal(new[] { " a", "a", "a ", "A" }, HandbookBookmarks.Normalize(new[] { " a", "a", "a ", "A", "a" }));
    }

    [Fact]
    public void NormalizeNullIsEmpty() => Assert.Empty(HandbookBookmarks.Normalize(null));

    [Fact]
    public void NewInstanceIsNotLoaded()
    {
        var b = new HandbookBookmarks();
        Assert.Equal(HandbookBookmarksLoadState.NotLoaded, b.LoadState);
        Assert.Equal(0, b.Count);
        Assert.Equal(0, b.Revision);
        Assert.False(b.BackupPending);
    }

    [Fact]
    public void LoadNullIsMissing()
    {
        var b = new HandbookBookmarks();
        b.Load(null);
        Assert.Equal(HandbookBookmarksLoadState.Missing, b.LoadState);
        Assert.Empty(b.Codes);
        Assert.False(b.BackupPending);
        Assert.Equal(1, b.Revision);
    }

    [Fact]
    public void LoadFileIsLoadedAndNormalized()
    {
        var b = new HandbookBookmarks();
        b.Load(File("x", null, "y", "x", " "));
        Assert.Equal(HandbookBookmarksLoadState.Loaded, b.LoadState);
        Assert.Equal(new[] { "x", "y" }, b.Codes);
        Assert.Equal(2, b.Count);
        Assert.True(b.Contains("x"));

        b.Load(new HandbookBookmarksFile { Bookmarks = null });
        Assert.Equal(HandbookBookmarksLoadState.Loaded, b.LoadState);
        Assert.Empty(b.Codes);
        Assert.False(b.Contains("x")); // replaced, not merged
    }

    [Fact]
    public void LoadFailedIsCorruptWithBackupPendingUntilBackupDone()
    {
        var b = new HandbookBookmarks();
        b.Load(File("x"));
        int revision = b.Revision;
        b.LoadFailed();
        Assert.Equal(HandbookBookmarksLoadState.Corrupt, b.LoadState);
        Assert.True(b.BackupPending);
        Assert.Empty(b.Codes);
        Assert.False(b.Contains("x"));
        Assert.Equal(revision + 1, b.Revision);

        b.BackupDone();
        Assert.False(b.BackupPending);
        Assert.Equal(HandbookBookmarksLoadState.Corrupt, b.LoadState);
        Assert.Equal(revision + 1, b.Revision);
    }

    [Fact]
    public void LoadAfterAFailureClearsTheBackup()
    {
        var b = new HandbookBookmarks();
        b.LoadFailed();
        b.Load(File("a"));
        Assert.False(b.BackupPending);
        Assert.Equal(HandbookBookmarksLoadState.Loaded, b.LoadState);
    }

    [Fact]
    public void SetAddsAtTheEndAndRemoves()
    {
        var b = new HandbookBookmarks();
        b.Load(File("a"));
        Assert.True(b.Set("c", true));
        Assert.True(b.Set("b", true));
        Assert.Equal(new[] { "a", "c", "b" }, b.Codes);

        Assert.True(b.Set("c", false));
        Assert.Equal(new[] { "a", "b" }, b.Codes);
        Assert.False(b.Contains("c"));

        Assert.True(b.Set("c", true)); // re-added at the end
        Assert.Equal(new[] { "a", "b", "c" }, b.Codes);
    }

    [Fact]
    public void SetNoOpsReturnFalseAndKeepTheRevision()
    {
        var b = new HandbookBookmarks();
        b.Load(File("a"));
        int revision = b.Revision;
        Assert.False(b.Set("a", true));
        Assert.False(b.Set("z", false));
        Assert.False(b.Set(null, true));
        Assert.False(b.Set("", true));
        Assert.False(b.Set("   ", true));
        Assert.False(b.Set(null, false));
        Assert.Equal(revision, b.Revision);
        Assert.Equal(new[] { "a" }, b.Codes);

        Assert.True(b.Set("b", true));
        Assert.Equal(revision + 1, b.Revision);
        Assert.True(b.Set("b", false));
        Assert.Equal(revision + 2, b.Revision);
    }

    [Fact]
    public void SetKeepsCodesVerbatim()
    {
        var b = new HandbookBookmarks();
        Assert.True(b.Set(" a ", true));
        Assert.True(b.Set("a", true));
        Assert.True(b.Contains(" a "));
        Assert.False(b.Contains("A"));
        Assert.Equal(new[] { " a ", "a" }, b.Codes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ContainsBlankIsFalse(string? code)
    {
        var b = new HandbookBookmarks();
        b.Load(File("a"));
        Assert.False(b.Contains(code));
    }

    [Fact]
    public void VisibleKeepsBookmarkOrderAndHidesMissingPages()
    {
        var b = new HandbookBookmarks();
        b.Load(File("c", "gone", "a", "b"));
        var exists = new HashSet<string> { "a", "b", "c" };
        Assert.Equal(new[] { "c", "a", "b" }, b.Visible(exists.Contains));
        Assert.Equal(4, b.Count); // hidden codes are kept
        Assert.Empty(b.Visible(_ => false));
        Assert.Throws<ArgumentNullException>(() => b.Visible(null!));
    }

    [Fact]
    public void ToFileIsACopy()
    {
        var b = new HandbookBookmarks();
        b.Load(new HandbookBookmarksFile { Version = 0, Bookmarks = new List<string?> { "a", "b" } });
        HandbookBookmarksFile file = b.ToFile();
        Assert.Equal(HandbookBookmarksFile.CurrentVersion, file.Version);
        Assert.Equal(new[] { "a", "b" }, file.Bookmarks);

        file.Bookmarks!.Add("c");
        Assert.Equal(new[] { "a", "b" }, b.Codes);
        b.Set("d", true);
        Assert.Equal(new[] { "a", "b", "c" }, file.Bookmarks);
    }

    [Fact]
    public void FileDefaults()
    {
        var file = new HandbookBookmarksFile();
        Assert.Equal(1, file.Version);
        Assert.NotNull(file.Bookmarks);
        Assert.Empty(file.Bookmarks!);
        Assert.Equal("evenbetterhandbook-bookmarks.json", HandbookBookmarksFile.FileName);
    }

    private const string BookmarksPath = @"C:\vs\ModConfig\evenbetterhandbook-bookmarks.json";

    [Fact]
    public void BackupPathAppendsATimestamp()
    {
        var time = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        Assert.Equal(BookmarksPath + ".bak-20260304050607", HandbookBookmarksFile.BackupPath(BookmarksPath, time, _ => false));

        // 24-hour clock, zero padded, no time zone conversion (the kind does not matter).
        var late = new DateTime(2026, 12, 31, 23, 59, 58, 999);
        Assert.Equal("x.bak-20261231235958", HandbookBookmarksFile.BackupPath("x", late, _ => false));
        Assert.Equal("x.bak-20261231235958",
            HandbookBookmarksFile.BackupPath("x", DateTime.SpecifyKind(late, DateTimeKind.Local), _ => false));
        Assert.Equal("x.bak-20261231235958",
            HandbookBookmarksFile.BackupPath("x", DateTime.SpecifyKind(late, DateTimeKind.Utc), _ => false));
    }

    [Fact]
    public void BackupPathDoesNotDependOnTheCurrentCulture()
    {
        System.Globalization.CultureInfo saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            // Thai uses the Buddhist calendar (year 2569 for 2026) for culture-sensitive formatting.
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("th-TH");
            Assert.Equal("x.bak-20260304050607",
                HandbookBookmarksFile.BackupPath("x", new DateTime(2026, 3, 4, 5, 6, 7), _ => false));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void BackupPathCountsUpWhileTheNameIsTaken()
    {
        var time = new DateTime(2026, 3, 4, 5, 6, 7);
        string stem = BookmarksPath + ".bak-20260304050607";
        var taken = new HashSet<string>(StringComparer.Ordinal) { stem };
        var asked = new List<string>();
        bool Exists(string p)
        {
            asked.Add(p);
            return taken.Contains(p);
        }

        Assert.Equal(stem + "-2", HandbookBookmarksFile.BackupPath(BookmarksPath, time, Exists));
        Assert.Equal(new[] { stem, stem + "-2" }, asked);

        taken.Add(stem + "-2");
        Assert.Equal(stem + "-3", HandbookBookmarksFile.BackupPath(BookmarksPath, time, Exists));

        // A gap below is not reused: only the names in order are tried.
        taken.Remove(stem + "-2");
        taken.Add(stem + "-3");
        Assert.Equal(stem + "-2", HandbookBookmarksFile.BackupPath(BookmarksPath, time, Exists));

        for (int n = 2; n <= 10; n++)
        {
            taken.Add(stem + "-" + n);
        }
        Assert.Equal(stem + "-11", HandbookBookmarksFile.BackupPath(BookmarksPath, time, Exists));
    }

    [Fact]
    public void BackupPathIsFreeWhenNothingExists()
    {
        int calls = 0;
        string path = HandbookBookmarksFile.BackupPath("b.json", new DateTime(2026, 1, 1), _ =>
        {
            calls++;
            return false;
        });
        Assert.Equal("b.json.bak-20260101000000", path);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void BackupPathNullArgumentsThrow()
    {
        Assert.Equal("path", Assert.Throws<ArgumentNullException>(
            () => HandbookBookmarksFile.BackupPath(null!, DateTime.UtcNow, _ => false)).ParamName);
        Assert.Equal("exists", Assert.Throws<ArgumentNullException>(
            () => HandbookBookmarksFile.BackupPath("x", DateTime.UtcNow, null!)).ParamName);
    }
}
