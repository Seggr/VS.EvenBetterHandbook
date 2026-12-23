using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using EvenBetterHandbook.PageIndex;
using Xunit;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Files, saved facts and ingredient tables.</summary>
public sealed class PageIndexStoreTests : IDisposable
{
    private const ulong Key = 0x1234_5678_9ABC_DEF0;
    private static readonly DateTime Now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);

    private readonly string root = Path.Combine(Path.GetTempPath(), "ebh-pageindex-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> warnings = new();

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private PageIndexStore Store(ulong key = Key, DateTime? now = null) => new(root, key, now ?? Now, (path, what) => warnings.Add(Path.GetFileName(path) + ": " + what));

    private static PageFacts Facts(int seed = 1) => new()
    {
        Traits = PageTraits.Always | PageTraits.MetalBit,
        Unknown = PageUnknown.Equality | PageUnknown.Drops,
        Fits = PageStorage.Shelf,
        Stores = PageStorage.Liquid,
        BurnTemperature = 100 * seed,
        Outputs = new[] { new PageOutput(PageRelation.Drops, "i:game:stone-" + seed), new PageOutput(PageRelation.Transitioned, "b:mod:x") },
        Displays = new[] { "table" },
        Surfaces = new[] { "wall", "table" },
        DressTypes = new[] { "head" },
        HoldsDress = new[] { "foot" },
    };

    private static void Same(PageFacts expected, PageFacts? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal((expected.Traits, expected.Unknown, expected.Failed, expected.Fits, expected.Stores, expected.BurnTemperature),
            (actual.Traits, actual.Unknown, actual.Failed, actual.Fits, actual.Stores, actual.BurnTemperature));
        Assert.Equal(expected.Outputs, actual.Outputs);
        Assert.Equal(expected.Displays, actual.Displays);
        Assert.Equal(expected.Surfaces, actual.Surfaces);
        Assert.Equal(expected.DressTypes, actual.DressTypes);
        Assert.Equal(expected.HoldsDress, actual.HoldsDress);
    }

    private static byte[] File_(params PageFactsEntry[] entries)
    {
        using var stream = new MemoryStream();
        PageIndexFile.Write(stream, Key, "game", w => PageFactsFormat.Write(w, entries));
        return stream.ToArray();
    }

    private static PageIndexReadResult<List<PageFactsEntry>> Read(byte[] bytes, ulong key = Key, string? owner = "game")
        => PageIndexFile.Read(new MemoryStream(bytes), key, owner, PageFactsFormat.Read);

    // ---------- the file ----------

    [Fact]
    public void FactsComeBackAsTheyWere()
    {
        PageIndexReadResult<List<PageFactsEntry>> result = Read(File_(new PageFactsEntry(7, "i:game:a", 20_000, Facts()), new PageFactsEntry(8, "b:game:b", 20_001, new PageFacts())));
        Assert.Equal(PageIndexReadStatus.Ok, result.Status);
        Assert.Equal(new[] { (7ul, "i:game:a", 20_000), (8ul, "b:game:b", 20_001) }, result.Content!.Select(e => (e.Fingerprint, e.Key, e.LastSeenDay)));
        Same(Facts(), result.Content![0].Facts);
        Same(new PageFacts(), result.Content[1].Facts);
    }

    [Fact]
    public void AFailedQuestionIsSavedAsUnknownAndAskedAgainAfterAWeek()
    {
        var failed = new PageFacts { Unknown = PageUnknown.Drops | PageUnknown.Tags, Failed = PageUnknown.Drops };
        Same(failed, Assert.Single(Read(File_(new PageFactsEntry(7, "i:game:a", 20_000, failed))).Content!).Facts);
        // A failure that looks like an answer is neither saved nor read.
        var answer = new PageFacts { Unknown = PageUnknown.Tags, Failed = PageUnknown.Drops };
        Assert.Throws<ArgumentException>(() => new PageFactsCache(20_000).Add("i:game:a", 7, answer));
        Assert.Equal(PageIndexReadStatus.Unusable, Read(File_(new PageFactsEntry(7, "i:game:a", 20_000, answer))).Status);

        PageFacts? After(int days)
        {
            var cache = new PageFactsCache(20_000 + days);
            cache.Load("game", new[] { new PageFactsEntry(7, "i:game:a", 20_000, failed) });
            return cache.Find("i:game:a", 7);
        }
        Assert.Same(failed, After(0));
        Assert.Same(failed, After(PageFactsCache.RefreshDays - 1));
        Assert.Null(After(PageFactsCache.RefreshDays));
    }

    [Fact]
    public void AFileCutAnywhereIsUnusable()
    {
        byte[] bytes = File_(new PageFactsEntry(7, "i:game:a", 20_000, Facts()));
        for (int length = 0; length < bytes.Length; length++)
        {
            Assert.Equal((length, PageIndexReadStatus.Unusable), (length, Read(bytes[..length]).Status));
        }
    }

    [Fact]
    public void AChangedByteNeverGivesOtherFacts()
    {
        byte[] bytes = File_(new PageFactsEntry(7, "i:game:a", 20_000, Facts()));
        for (int i = 0; i < bytes.Length; i++)
        {
            byte[] damaged = (byte[])bytes.Clone();
            damaged[i] ^= 0x10;
            PageIndexReadResult<List<PageFactsEntry>> result = Read(damaged);
            if (result.Status == PageIndexReadStatus.Ok)
            {
                // Bytes of the gzip header that mean nothing (its time and system).
                Same(Facts(), Assert.Single(result.Content!).Facts);
            }
        }
    }

    [Fact]
    public void AnotherVersionKeyOrOwnerIsUnusable()
    {
        byte[] bytes = File_();
        Assert.Equal(PageIndexReadStatus.Unusable, Read(bytes, key: Key + 1).Status);
        Assert.Equal(PageIndexReadStatus.Unusable, Read(bytes, owner: "other").Status);
        Assert.Equal(PageIndexReadStatus.Ok, Read(bytes, owner: null).Status);
        bytes[4]++;
        Assert.Equal(PageIndexReadStatus.Unusable, Read(bytes).Status);
    }

    [Fact]
    public void AContentThatClaimsTooMuchIsUnusable()
    {
        using var stream = new MemoryStream();
        PageIndexFile.Write(stream, Key, "game", w => w.Write7BitEncodedInt(int.MaxValue));
        Assert.Equal(PageIndexReadStatus.Unusable, Read(stream.ToArray()).Status);
    }

    [Fact]
    public void NamesDoNotDependOnTheProcess()
    {
        // Fixed values: anything random per process (string.GetHashCode) would change them.
        var items = new[] { new PageMatchItem("i:game:b", 2), new PageMatchItem("i:game:a", 1) };
        Assert.Equal("ingredients-9da3aca4fa24bdf5", PageIngredientTable.NameFor(5, items));
        Assert.Equal(PageIngredientTable.NameFor(5, items), PageIngredientTable.NameFor(5, items.Reverse()));
        Assert.NotEqual(PageIngredientTable.NameFor(5, items), PageIngredientTable.NameFor(6, items));
        Assert.Equal("5B64AF6A1D53219C", Convert.ToHexString(SHA256.HashData(Content()))[..16]);

        static byte[] Content()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            PageFactsFormat.Write(writer, new[] { new PageFactsEntry(7, "i:game:a", 20_000, Facts()) });
            return stream.ToArray();
        }
    }

    [Theory]
    [InlineData("i:game:ingot-iron", "game", "iron")]
    [InlineData("b:my-mod:chest", "my-mod", "chest")]
    [InlineData("i:game:path/a-b", "game", "b")]
    public void AKeyNamesItsModAndItsLastPart(string key, string owner, string last)
        => Assert.Equal((owner, last), (PageKey.Owner(key), PageKey.LastCodePart(key)));

    // ---------- facts across loads ----------

    private static readonly string[] Owners = { "game", "mod" };

    /// <summary>One load of a world: finds or adds the facts of every item; returns the items that had to be read.</summary>
    private string[] LoadWorld(PageIndexStore store, params (string Key, ulong Fingerprint)[] items)
    {
        PageFactsCache cache = store.LoadFacts(Owners);
        var read = new List<string>();
        foreach ((string key, ulong fingerprint) in items)
        {
            if (cache.Find(key, fingerprint) is { } facts)
            {
                Same(Facts((int)fingerprint), facts);
            }
            else
            {
                read.Add(key);
                cache.Add(key, fingerprint, Facts((int)fingerprint));
            }
        }
        store.SaveFacts(cache);
        return read.ToArray();
    }

    private string PathOf(string owner) => Path.Combine(Store().Folder, PageIndexFile.FileName(owner, PageFactsFormat.Extension));

    [Fact]
    public void ASecondLoadReadsNothingAndWritesNothing()
    {
        (string, ulong)[] world = { ("i:game:a", 1), ("b:game:b", 2), ("i:mod:c", 3) };
        Assert.Equal(3, LoadWorld(Store(), world).Length);
        DateTime written = File.GetLastWriteTimeUtc(PathOf("game"));
        Assert.Empty(LoadWorld(Store(), world));
        Assert.Equal(written, File.GetLastWriteTimeUtc(PathOf("game")));
        Assert.Empty(warnings);
    }

    [Fact]
    public void ChangingOneModReadsItsItemsAndWritesItsFile()
    {
        LoadWorld(Store(), ("i:game:a", 1), ("i:mod:c", 3), ("i:mod:d", 4));
        byte[] game = File.ReadAllBytes(PathOf("game"));
        Assert.Equal(new[] { "i:mod:c" }, LoadWorld(Store(), ("i:game:a", 1), ("i:mod:c", 5), ("i:mod:d", 4)));
        Assert.Equal(game, File.ReadAllBytes(PathOf("game")));
        // Back to the first version of the mod: both are kept.
        Assert.Empty(LoadWorld(Store(), ("i:game:a", 1), ("i:mod:c", 3), ("i:mod:d", 4)));
    }

    [Fact]
    public void ADamagedFileIsDeletedAndOnlyItsItemsAreReadAgain()
    {
        LoadWorld(Store(), ("i:game:a", 1), ("i:mod:c", 3));
        File.WriteAllBytes(PathOf("mod"), File.ReadAllBytes(PathOf("mod"))[..^5]);
        Assert.Equal(new[] { "i:mod:c" }, LoadWorld(Store(), ("i:game:a", 1), ("i:mod:c", 3)));
        Assert.Single(warnings);
        Assert.Empty(LoadWorld(Store(), ("i:game:a", 1), ("i:mod:c", 3)));
    }

    [Fact]
    public void AFileThatCannotBeOpenedNowIsNotOverwritten()
    {
        LoadWorld(Store(), ("i:game:a", 1), ("i:game:b", 2));
        byte[] before = File.ReadAllBytes(PathOf("game"));
        using (new FileStream(PathOf("game"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(new[] { "i:game:a" }, LoadWorld(Store(), ("i:game:a", 1)));
        }
        Assert.Equal(before, File.ReadAllBytes(PathOf("game")));
    }

    [Fact]
    public void AnotherGameVersionHasItsOwnFolder()
    {
        LoadWorld(Store(), ("i:game:a", 1));
        Assert.Single(LoadWorld(Store(Key + 1), ("i:game:a", 1)));
        Assert.Empty(LoadWorld(Store(), ("i:game:a", 1)));
    }

    [Fact]
    public void AFingerprintOfAnotherItemIsNotUsed()
        => Assert.Equal(new[] { "i:game:b" }, LoadWorld(Store(), ("i:game:a", 1), ("i:game:b", 1)).Except(new[] { "i:game:a" }));

    [Fact]
    public void FactsNothingUsedForAMonthGo()
    {
        LoadWorld(Store(), ("i:game:old", 1), ("i:game:used", 2));
        for (int day = 5; day <= 40; day += 5)
        {
            Assert.Empty(LoadWorld(Store(now: Now.AddDays(day)), ("i:game:used", 2)));
        }
        Assert.Equal(new[] { "i:game:old" }, LoadWorld(Store(now: Now.AddDays(40)), ("i:game:old", 1), ("i:game:used", 2)));
    }

    [Fact]
    public void CleaningRemovesWhatNothingUses()
    {
        LoadWorld(Store(), ("i:game:a", 1), ("i:mod:c", 3));
        for (ulong other = 1; other <= 4; other++)
        {
            LoadWorld(Store(Key + other), ("i:game:a", 1));
            Directory.SetLastWriteTimeUtc(Store(Key + other).Folder, Now.AddDays(-(int)other));
        }
        Directory.CreateDirectory(Path.Combine(root, "not ours"));
        File.SetLastWriteTimeUtc(PathOf("mod"), Now.AddDays(-31));
        File.SetLastWriteTimeUtc(PathOf("game"), Now.AddDays(-31));
        string temp = Path.Combine(Store().Folder, "x.tmp");
        File.WriteAllText(temp, "");
        File.SetLastWriteTimeUtc(temp, Now.AddHours(-2));
        Store().Clean(new HashSet<string> { "game" });
        Assert.True(File.Exists(PathOf("game")));
        Assert.False(File.Exists(PathOf("mod")));
        Assert.False(File.Exists(temp));
        Assert.Equal(new[] { Key, Key + 1, Key + 2 }.Select(k => Path.GetFileName(Store(k).Folder)).Append("not ours").Order(),
            Directory.GetDirectories(root).Select(d => Path.GetFileName(d)!).Order());
        Assert.Empty(warnings);
    }

    [Fact]
    public void TheKeyDumpKeepsTheOneBeforeAndGoesWithTheSwitch()
    {
        Store().WriteKeyDump(null);
        Store().WriteKeyDump(w => w.Write("one"));
        Store().WriteKeyDump(w => w.Write("two"));
        string now = Path.Combine(Store().Folder, PageIndexStore.KeyDumpName), before = Path.Combine(Store().Folder, PageIndexStore.PreviousKeyDumpName);
        Assert.Equal(("two", "one"), (File.ReadAllText(now), File.ReadAllText(before)));
        Store().WriteKeyDump(null);
        Assert.False(File.Exists(now) || File.Exists(before));
        Assert.Empty(warnings);
    }

    // ---------- ingredients ----------

    private int questions;

    private (int[]?[] Matches, PageIngredientResult Result) Match(PageIngredientTable? saved, string[] items, string[] patterns, ulong matchingKey = 5, Func<string, ulong>? hash = null)
    {
        PageMatchItem[] all = items.Select(i => new PageMatchItem(i, hash?.Invoke(i) ?? 1)).ToArray();
        PageIngredient[] ingredients = patterns.Select(p => new PageIngredient((ulong)p.GetHashCode() | 1, p.StartsWith("b:", StringComparison.Ordinal), p[(p.LastIndexOf(':') + 1)..].TrimEnd('*'))).ToArray();
        questions = 0;
        PageIngredientResult result = PageIngredients.Match(matchingKey, all, ingredients, saved, (item, ingredient) =>
        {
            questions++;
            return patterns[ingredient] == "i:game:fail*" ? throw new InvalidOperationException() : items[item].StartsWith(patterns[ingredient].TrimEnd('*'), StringComparison.Ordinal);
        });
        Assert.Equal(questions, result.Tests);
        return (result.Matches, result);
    }

    private PageIngredientTable Reload(PageIngredientTable table)
    {
        Store().SaveTable("ingredients-1", table);
        return Store().LoadTable("ingredients-1")!;
    }

    private static readonly string[] Items = { "i:game:stone-b", "i:game:stick", "b:game:stone-c", "i:game:stone-a" };
    private static readonly string[] Patterns = { "i:game:stone-*", "b:game:stone-*" };

    [Fact]
    public void TheSameItemsAndRecipesAskNothing()
    {
        (int[]?[] first, PageIngredientResult result) = Match(null, Items, Patterns);
        Assert.Equal(new[] { 0, 3 }, first[0]);
        Assert.Equal(new[] { 2 }, first[1]);
        Assert.True(result.Changed);
        // In another order, as after another start.
        string[] turned = Items.Reverse().ToArray();
        (int[]?[] second, PageIngredientResult again) = Match(Reload(result.Table), turned, Patterns);
        Assert.Equal((0, false, 2), (again.Tests, again.Changed, again.Restored));
        Assert.Equal(new[] { 0, 3 }, second[0]);
        Assert.Equal(new[] { 1 }, second[1]);
    }

    [Fact]
    public void ANewOrChangedItemIsAskedAndALostOneGone()
    {
        PageIngredientTable saved = Reload(Match(null, Items, Patterns).Result.Table);
        (int[]?[] matches, PageIngredientResult result) = Match(saved, Items.Append("i:game:stone-new").Append("i:game:rope").Skip(1).ToArray(), Patterns);
        Assert.Equal(new[] { 2, 3 }, matches[0]);
        Assert.Equal((1, true), (result.Tests, result.Changed));
        (matches, result) = Match(saved, Items, Patterns, hash: i => i == "i:game:stone-a" ? 9ul : 1);
        Assert.Equal(new[] { 0, 3 }, matches[0]);
        Assert.Equal(1, result.Tests);
    }

    [Fact]
    public void ANewIngredientAsksTheItemsItsPrefixAllows()
    {
        PageIngredientTable saved = Reload(Match(null, Items, Patterns).Result.Table);
        (int[]?[] matches, PageIngredientResult result) = Match(saved, Items, Patterns.Append("i:game:sti*").ToArray());
        Assert.Equal(new[] { 1 }, matches[2]);
        Assert.Equal((1, 2, true), (result.Tests, result.Restored, result.Changed));
        // Without that recipe again: its matches stay, nothing is written.
        Assert.False(Match(result.Table, Items, Patterns).Result.Changed);
    }

    [Fact]
    public void OtherMatchingCodeAsksEverythingAgain()
        => Assert.Equal(0, Match(Match(null, Items, Patterns).Result.Table, Items, Patterns, matchingKey: 6).Result.Restored);

    [Fact]
    public void AFailedMatchIsUnknownAndNotSaved()
    {
        string[] items = { "i:game:fail-1", "i:game:stone-a" };
        (int[]?[] matches, PageIngredientResult result) = Match(null, items, new[] { "i:game:fail*", "i:game:stone-*" });
        Assert.Null(matches[0]);
        Assert.Equal(new[] { 1 }, matches[1]);
        Assert.Single(result.Table.Ingredients);
    }

    [Fact]
    public void MatchingStopsWhenCancelled()
        => Assert.Throws<OperationCanceledException>(() => PageIngredients.Match(1, new[] { new PageMatchItem("i:a:b", 1) }, new[] { new PageIngredient(1, false, "") }, null,
            (_, _) => true, new CancellationToken(canceled: true)));

    [Fact]
    public void AnotherSetOfItemsStartsFromTheTableUsedLast()
    {
        PageIngredientTable one = Match(null, Items, Patterns).Result.Table;
        for (int i = 0; i < PageIndexStore.KeepTables + 2; i++)
        {
            Store(now: Now.AddMinutes(i)).SaveTable("ingredients-" + i, one with { MatchingKey = (ulong)i });
            string path = Path.Combine(Store().Folder, PageIndexFile.FileName("ingredients-" + i, PageIngredientTable.Extension));
            File.SetLastWriteTimeUtc(path, Now.AddMinutes(i));
        }
        Assert.Equal(PageIndexStore.KeepTables + 1ul, Store().LoadTable("ingredients-unknown")!.MatchingKey);
        Assert.Equal(PageIndexStore.KeepTables, Directory.GetFiles(Store().Folder).Length);
        Assert.Empty(warnings);
    }
}
