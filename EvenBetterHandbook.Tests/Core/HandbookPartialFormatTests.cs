using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// What a running build saves (<see cref="HandbookPartialFormat"/>, <see cref="HandbookBuildStateFormat"/>, the partial
/// <see cref="HandbookValstacksFormat"/>): it reads back as it was, damage never gives a part of it, and nothing of it is ever read as a
/// finished cache.
/// </summary>
public sealed class HandbookPartialFormatTests
{
    private const ulong Ctx = 0xC0FFEE0123456789UL;
    private static readonly DateTime Seen = new(2026, 12, 24, 5, 6, 7, DateTimeKind.Utc);

    private static readonly HandbookShardEntry[] Sample = Enumerable.Range(0, 5).Select(i => new HandbookShardEntry(new HandbookEntry
    {
        Key = "item-thing-" + i, Title = "thing " + i, Body = "a thing, number " + i, Kind = HandbookKind.Stack, CategoryCode = "stack", Domain = "game", IsItemPage = true, Order = i,
    }, (ulong)(100 + i), false, Seen)).ToArray();

    private static readonly HandbookValstacksCache Matches = new(7, new ulong[] { 100, 101, 102 },
        new[] { new HandbookValstacksRecipe("stew", new[] { new HandbookValstacksIngredient(5, new[] { new HandbookValstackMatch(0, 1), new HandbookValstackMatch(2, 4) }) }) });

    private static byte[] Bytes(Action<Stream> write)
    {
        using var stream = new MemoryStream();
        write(stream);
        return stream.ToArray();
    }

    private static byte[] Segment(HandbookPartialKind kind = HandbookPartialKind.Pages) => Bytes(s => HandbookPartialFormat.Write(s, Ctx, kind, Sample));

    [Theory]
    [InlineData(HandbookPartialKind.Pages)]
    [InlineData(HandbookPartialKind.Names)]
    public void ASegmentReadsBackAsItWas(HandbookPartialKind kind)
    {
        HandbookPartialReadResult read = HandbookPartialFormat.Read(new MemoryStream(Segment(kind)), Ctx);
        Assert.True(read.Success, read.Error);
        Assert.Equal(kind, read.Kind);
        Assert.Equal(Sample.Select(e => (e.PageCode, e.Entry.Title, e.Entry.Body, e.Fingerprint)), read.Entries.Select(e => (e.PageCode, e.Entry.Title, e.Entry.Body, e.Fingerprint)));
    }

    [Fact]
    public void ASegmentCutAnywhereGivesNothing()
    {
        byte[] whole = Segment();
        for (int length = 0; length < whole.Length; length++)
        {
            HandbookPartialReadResult read = HandbookPartialFormat.Read(new MemoryStream(whole, 0, length), Ctx);
            Assert.False(read.Success, "cut at " + length);
            Assert.True(read.ShouldDelete);
            Assert.Empty(read.Entries);
        }
    }

    [Fact]
    public void ASegmentOfAnotherContextOrVersionIsNotRead()
    {
        Assert.Equal(HandbookShardReadStatus.WrongContext, HandbookPartialFormat.Read(new MemoryStream(Segment()), Ctx + 1).Status);
        byte[] later = Segment();
        later[4]++;
        Assert.Equal(HandbookShardReadStatus.WrongVersion, HandbookPartialFormat.Read(new MemoryStream(later), Ctx).Status);
    }

    [Fact]
    public void ASegmentIsNoShardAndAShardIsNoSegment()
    {
        Assert.Equal(HandbookShardReadStatus.NotAShard, HandbookShardFormat.ReadAnyOwner(new MemoryStream(Segment()), Ctx).Status);
        byte[] shard = Bytes(s => HandbookShardFormat.Write(s, Ctx, "game", Sample));
        Assert.Equal(HandbookShardReadStatus.NotAShard, HandbookPartialFormat.Read(new MemoryStream(shard), Ctx).Status);
        Assert.NotEqual(HandbookShardFormat.Extension, HandbookPartialFormat.Extension);
    }

    [Fact]
    public void SegmentNamesSortByAge()
    {
        string[] names = [HandbookPartialFormat.FileName(Seen, 2), HandbookPartialFormat.FileName(Seen, 17), HandbookPartialFormat.FileName(Seen.AddSeconds(10), 1)];
        Assert.Equal(names, names.Reverse().Order(StringComparer.Ordinal));
        Assert.All(names, n => Assert.EndsWith(HandbookPartialFormat.Extension, n));
    }

    [Fact]
    public void SavedMatchesAreNoFinishedCacheAndTheOtherWayRound()
    {
        byte[] partial = Bytes(s => HandbookValstacksFormat.Write(s, Ctx, Matches, partial: true));
        byte[] complete = Bytes(s => HandbookValstacksFormat.Write(s, Ctx, Matches));
        Assert.True(HandbookValstacksCache.ContentEquals(Matches, HandbookValstacksFormat.Read(new MemoryStream(partial), Ctx, partial: true).Cache));
        Assert.True(HandbookValstacksCache.ContentEquals(Matches, HandbookValstacksFormat.Read(new MemoryStream(complete), Ctx).Cache));
        Assert.Equal(HandbookShardReadStatus.NotAShard, HandbookValstacksFormat.Read(new MemoryStream(partial), Ctx).Status);
        Assert.Equal(HandbookShardReadStatus.NotAShard, HandbookValstacksFormat.Read(new MemoryStream(complete), Ctx, partial: true).Status);
        Assert.All(new[] { HandbookValstacksFormat.FileName, HandbookValstacksFormat.AcaFileName }, n => Assert.NotEqual(n, HandbookValstacksFormat.PartialFileName(n)));
        Assert.NotEqual(HandbookValstacksFormat.PartialFileName(HandbookValstacksFormat.FileName), HandbookValstacksFormat.PartialFileName(HandbookValstacksFormat.AcaFileName));
    }

    [Theory]
    [InlineData(HandbookBuildState.Unfinished)]
    [InlineData(HandbookBuildState.Complete)]
    public void TheStateReadsBackAndADamagedOneIsUnknown(HandbookBuildState state)
    {
        byte[] whole = HandbookBuildStateFormat.Bytes(Ctx, state);
        Assert.Equal(state, HandbookBuildStateFormat.Read(whole, Ctx));
        Assert.Equal(HandbookBuildState.Unknown, HandbookBuildStateFormat.Read(whole, Ctx + 1));
        for (int i = 0; i < whole.Length; i++)
        {
            Assert.Equal(HandbookBuildState.Unknown, HandbookBuildStateFormat.Read(whole.AsSpan(0, i), Ctx));
            for (int bit = 0; bit < 8; bit++)
            {
                var damaged = (byte[])whole.Clone();
                damaged[i] ^= (byte)(1 << bit);
                Assert.Equal(HandbookBuildState.Unknown, HandbookBuildStateFormat.Read(damaged, Ctx));
            }
        }
        Assert.Equal(HandbookBuildState.Unknown, HandbookBuildStateFormat.Read(HandbookBuildStateFormat.Bytes(Ctx, HandbookBuildState.Unknown), Ctx));
    }
}
