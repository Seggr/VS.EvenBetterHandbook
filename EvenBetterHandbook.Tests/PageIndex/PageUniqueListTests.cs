using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EvenBetterHandbook.PageIndex;
using Xunit;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Lists without equal entries.</summary>
public sealed class PageUniqueListTests
{
    /// <summary><c>a12</c>: kind a, value 12. A star equals everything whose value starts with its own, whatever kind.</summary>
    private static bool Equal(string own, string other) => own[0] == '*' ? other[1..].StartsWith(own[1..], StringComparison.Ordinal) : own == other;

    [Fact]
    public void TheOutcomeIsThatOfAskingEveryEntry()
    {
        var random = new Random(5);
        for (int round = 0; round < 200; round++)
        {
            var naive = new List<string>();
            var list = new List<string>();
            var unique = new PageUniqueList<string>(list, s => s[0], s => s[0] != '*', Equal);
            for (int i = 0; i < 80; i++)
            {
                string entry = "abcd*"[random.Next(random.Next(4) == 0 ? 5 : 4)] + random.Next(30).ToString();
                switch (random.Next(12))
                {
                    case 0:
                        // Somebody else adds one, equal or not.
                        naive.Add(entry);
                        list.Add(entry);
                        break;
                    case 1 when naive.Count > 0:
                        naive.RemoveAt(0);
                        list.RemoveAt(0);
                        break;
                    default:
                        bool added = !naive.Any(n => Equal(n, entry));
                        if (added)
                        {
                            naive.Add(entry);
                        }
                        Assert.Equal(added, unique.Add(entry));
                        break;
                }
                Assert.Equal(naive, list);
            }
        }
    }

    [Fact]
    public void OnlyEntriesOfTheSameKindAreAsked()
    {
        int questions = 0;
        var unique = new PageUniqueList<string>(new List<string>(), s => int.Parse(s), _ => true, (a, b) => ++questions > 0 && a == b);
        for (int i = 0; i < 1000; i++)
        {
            Assert.True(unique.Add(i.ToString()));
        }
        Assert.Equal(0, questions);
        Assert.False(unique.Add("5"));
        Assert.Equal(1, questions);
    }
}

/// <summary>The saved outputs of items used in many recipes.</summary>
public sealed class PageOutputsTableTests
{
    private const int Today = 20_000;

    private static readonly PageOutputStep[] Steps = [new(0, PageOutputStep.Output), new(299, PageOutputStep.Live), new(7, 3)];

    private static byte[] Write(params PageOutputsEntry[] entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8))
        {
            PageOutputsTable.Write(writer, entries);
        }
        return stream.ToArray();
    }

    private static List<PageOutputsEntry> Read(byte[] bytes) => PageOutputsTable.Read(new BinaryReader(new MemoryStream(bytes)));

    [Fact]
    public void ARoundTripKeepsEverything()
    {
        PageOutputsEntry[] entries = [new("i:game:hammer", ulong.MaxValue, Today, 300, Steps), new("b:mod:x", 0, 0, 0, [])];
        List<PageOutputsEntry> read = Read(Write(entries));
        Assert.Equal(entries.Select(e => (e.Key, e.Hash, e.LastSeenDay, e.Recipes)), read.Select(e => (e.Key, e.Hash, e.LastSeenDay, e.Recipes)));
        Assert.Equal(entries.Select(e => e.Steps), read.Select(e => e.Steps));
    }

    [Fact]
    public void WhatCannotBeIsRefused()
    {
        Assert.Throws<InvalidDataException>(() => Read(Write(new PageOutputsEntry("i:game:hammer", 1, Today, 299, Steps))));
        Assert.Throws<InvalidDataException>(() => Read(Write(new PageOutputsEntry("i:game:hammer", 1, Today, 300, [new(-1, 0)]))));
        Assert.Throws<InvalidDataException>(() => Read(Write(new PageOutputsEntry("i:game:hammer", 1, Today, 300, [new(1, -2)]))));
        byte[] whole = Write(new PageOutputsEntry("i:game:hammer", 1, Today, 300, Steps));
        for (int length = 0; length < whole.Length; length++)
        {
            Exception? error = Record.Exception(() => Read(whole[..length]));
            Assert.True(error is IOException or InvalidDataException, length + ": " + error);
        }
    }

    [Fact]
    public void AnEntryHoldsForItsHashOnly()
    {
        var table = new PageOutputsTable([], Today);
        table.Add("hammer", 1, 300, Steps);
        Assert.Same(Steps, table.Find("hammer", 1)!.Steps);
        Assert.Null(table.Find("hammer", 2));
        Assert.Null(table.Find("chisel", 1));
        Assert.True(table.Knows("hammer"));
        Assert.True(table.Changed);
        Assert.Single(table.TakeChanges());
        Assert.False(table.Changed);
        table.Remove("chisel");
        Assert.False(table.Changed);
        table.Remove("hammer");
        Assert.True(table.Changed);
        Assert.Null(table.Find("hammer", 1));
    }

    [Fact]
    public void AFewWorldsAreKeptAndOldOnesGo()
    {
        PageOutputsEntry[] saved = [.. Enumerable.Range(0, PageOutputsTable.KeepPerItem).Select(i => new PageOutputsEntry("hammer", (ulong)i, Today - 20 + i, 300, Steps)),
            new("old", 9, Today - PageFactsCache.RetentionDays - 1, 300, Steps)];
        var table = new PageOutputsTable(saved, Today);
        Assert.False(table.Changed);
        Assert.Null(table.Find("old", 9));
        // Used again: another one is the oldest now.
        Assert.Equal(Today, table.Find("hammer", 0)!.LastSeenDay);
        Assert.True(table.Changed);
        table.Add("hammer", 100, 300, Steps);
        Assert.NotNull(table.Find("hammer", 0));
        Assert.NotNull(table.Find("hammer", 100));
        Assert.Null(table.Find("hammer", 1));
        Assert.Equal(PageOutputsTable.KeepPerItem, table.TakeChanges().Length);
    }
}
