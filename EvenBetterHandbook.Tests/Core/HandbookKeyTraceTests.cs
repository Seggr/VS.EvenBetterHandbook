using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookKeyTrace"/> (TODO-0035): the key unchanged by a trace, section and entry hashes against separate fingerprints, parts
/// and details, ignored calls, the dump format (sorting, #n, Word / Clean, detail cut), content vs order, ReadSummary and DifferingSections.
/// </summary>
public sealed class HandbookKeyTraceTests
{
    private static ulong Hash(Action<HandbookFingerprint> add)
    {
        var fingerprint = new HandbookFingerprint();
        add(fingerprint);
        return fingerprint.GetHash();
    }

    private static string Hex(ulong hash) => HandbookFingerprint.ToHex(hash);

    /// <summary>A small key: bytes before any section, a section with two entries (parts, details, bytes outside entries), one after.</summary>
    private static void Feed(HandbookFingerprint key, HandbookKeyTrace? trace)
    {
        key.Add("version").Add(3);
        trace?.BeginSection("items", "collectible");
        key.Add(2);
        trace?.BeginEntry("game:b");
        key.Add("game:b");
        trace?.Part("attrs");
        key.Add(true).Add(1.5d);
        trace?.Detail("bee");
        trace?.BeginEntry("game:a");
        key.Add("game:a");
        trace?.Part("attrs");
        key.Add(false);
        trace?.Part("tags");
        key.AddUnordered(new ulong[] { 3, 1 });
        trace?.EndEntry();
        key.Add(99L);
        trace?.BeginSection("recipes", "recipe grid");
        key.Add(0);
        trace?.EndSection();
        key.Add("tail");
    }

    // ---- Hashing ----

    [Fact]
    public void KeyIsIdenticalWithAndWithoutATrace()
    {
        var plain = new HandbookFingerprint();
        Feed(plain, null);
        var traced = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(traced);
        Feed(traced, trace);
        Assert.Equal(plain.GetHash(), traced.GetHash());
        Assert.Null(traced.Mirror);
    }

    [Fact]
    public void SectionHashIsTheHashOfOnlyItsBytes()
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        Feed(key, trace);

        ulong items = Hash(f => f.Add(2).Add("game:b").Add(true).Add(1.5d).Add("game:a").Add(false).AddUnordered(new ulong[] { 3, 1 }).Add(99L));
        Assert.Equal(new[] { ("items", items), ("recipes", Hash(f => f.Add(0))) }, trace.SectionHashes());
        Assert.Equal(new[] { "items", "recipes" }, trace.Sections.Select(s => s.Name));
        Assert.Equal(items, trace.Sections[0].Hash);
    }

    [Fact]
    public void EntriesPartsAndDetailsAreCaptured()
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        Feed(key, trace);

        HandbookKeyTrace.TraceSection items = trace.Sections[0];
        Assert.Equal("collectible", items.EntryKind);
        Assert.Equal(2, items.Entries.Count);

        HandbookKeyTrace.TraceEntry b = items.Entries[0];
        Assert.Equal("game:b", b.Identity);
        Assert.Equal(Hash(f => f.Add("game:b").Add(true).Add(1.5d)), b.Hash);
        Assert.Equal("attrs=" + Hex(Hash(f => f.Add(true).Add(1.5d))), b.Parts);
        Assert.Equal(new[] { "bee" }, b.Details);

        HandbookKeyTrace.TraceEntry a = items.Entries[1];
        Assert.Equal("game:a", a.Identity);
        Assert.Equal(Hash(f => f.Add("game:a").Add(false).AddUnordered(new ulong[] { 1, 3 })), a.Hash);
        Assert.Equal("attrs=" + Hex(Hash(f => f.Add(false))) + " tags=" + Hex(Hash(f => f.AddUnordered(new ulong[] { 1, 3 }))), a.Parts);
        Assert.Empty(a.Details);

        Assert.Empty(trace.Sections[1].Entries);
    }

    [Fact]
    public void NullIdentityIsEmpty()
    {
        var trace = new HandbookKeyTrace(new HandbookFingerprint());
        trace.BeginSection("s", "k");
        trace.BeginEntry(null);
        trace.EndSection();
        Assert.Equal("", trace.Sections[0].Entries[0].Identity);
    }

    [Fact]
    public void CallsWithNothingOpenAreIgnored()
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        trace.EndEntry();
        trace.EndSection();
        trace.BeginEntry("orphan");
        trace.Part("p");
        trace.Detail("d");
        key.Add(1);
        trace.EndEntry();
        trace.EndSection();
        Assert.Empty(trace.Sections);
        Assert.Null(key.Mirror);

        // A part or detail inside a section but outside an entry is ignored too.
        trace.BeginSection("s", "k");
        trace.Part("p");
        trace.Detail("d");
        key.Add(2);
        trace.BeginEntry("e");
        key.Add(3);
        trace.EndSection();
        HandbookKeyTrace.TraceEntry entry = Assert.Single(trace.Sections[0].Entries);
        Assert.Equal("", entry.Parts);
        Assert.Empty(entry.Details);
        Assert.Equal(Hash(f => f.Add(3)), entry.Hash);
        Assert.Equal(Hash(f => f.Add(2).Add(3)), trace.Sections[0].Hash);
        Assert.Equal(Hash(f => f.Add(1).Add(2).Add(3)), key.GetHash());
    }

    // ---- Write ----

    [Fact]
    public void WriteFormat()
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        Feed(key, trace);
        var writer = new StringWriter();
        trace.Write(writer, 0x0123456789abcdefUL, new[] { "built at x", "two\nlines" });

        HandbookKeyTrace.TraceSection items = trace.Sections[0];
        ulong a = items.Entries[1].Hash;
        ulong b = items.Entries[0].Hash;
        string expected =
            "# EvenBetterHandbook key dump v1\n"
            + "# built at x\n"
            + "# two lines\n"
            + "key 0123456789abcdef\n"
            + "section items " + Hex(items.Hash) + " entries=2"
            + " content=" + Hex(Hash(f => f.AddUnordered(new[] { a, b })))
            + " order=" + Hex(Hash(f => f.Add(2).Add(b).Add(a))) + "\n"
            + "section recipes " + Hex(Hash(f => f.Add(0))) + " entries=0"
            + " content=" + Hex(Hash(f => f.AddUnordered(Array.Empty<ulong>())))
            + " order=" + Hex(Hash(f => f.Add(0))) + "\n"
            + "\n"
            + "collectible game:a " + Hex(a) + " " + items.Entries[1].Parts + "\n"
            + "collectible game:b " + Hex(b) + " " + items.Entries[0].Parts + " | bee\n";
        Assert.Equal(expected, writer.ToString());
    }

    [Fact]
    public void WriteClosesTheOpenSection()
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        trace.BeginSection("open", "k");
        trace.BeginEntry("e");
        key.Add(1);
        var writer = new StringWriter();
        trace.Write(writer, 0);
        Assert.Null(key.Mirror);
        Assert.Equal(
            "# EvenBetterHandbook key dump v1\nkey 0000000000000000\n"
            + "section open " + Hex(Hash(f => f.Add(1))) + " entries=1"
            + " content=" + Hex(Hash(f => f.AddUnordered(new[] { Hash(g => g.Add(1)) })))
            + " order=" + Hex(Hash(f => f.Add(1).Add(Hash(g => g.Add(1))))) + "\n"
            + "\nk e " + Hex(Hash(f => f.Add(1))) + "\n",
            writer.ToString());
    }

    [Fact]
    public void EntryLinesAreSortedByIdentityPerSection()
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        trace.BeginSection("first", "x");
        foreach (string id in new[] { "c", "a", "B", "b" })
        {
            trace.BeginEntry(id);
            key.Add(id);
        }
        trace.BeginSection("second", "y");
        trace.BeginEntry("z");
        trace.BeginEntry("m");
        var writer = new StringWriter();
        trace.Write(writer, 0);

        Assert.Equal(new[] { "x B", "x a", "x b", "x c", "y m", "y z" }, EntryLines(writer.ToString()).Select(l => string.Join(' ', l.Split(' ')[..2])));
    }

    [Fact]
    public void RepeatedIdentityIsNumberedInHashedOrder()
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        trace.BeginSection("s", "k");
        for (int i = 1; i <= 3; i++)
        {
            trace.BeginEntry("dup");
            key.Add(i);
        }
        trace.BeginEntry("a");
        var writer = new StringWriter();
        trace.Write(writer, 0);

        Assert.Equal(new[]
        {
            "k a " + Hex(new HandbookFingerprint().GetHash()),
            "k dup " + Hex(Hash(f => f.Add(1))),
            "k dup#2 " + Hex(Hash(f => f.Add(2))),
            "k dup#3 " + Hex(Hash(f => f.Add(3))),
        }, EntryLines(writer.ToString()));
    }

    [Fact]
    public void SectionNamesAndIdentitiesAreWords()
    {
        var trace = new HandbookKeyTrace(new HandbookFingerprint());
        trace.BeginSection("two words", "recipe grid");
        trace.BeginEntry("a b\tc");
        trace.BeginEntry("");
        var writer = new StringWriter();
        trace.Write(writer, 0);
        string text = writer.ToString();
        Assert.Contains("\nsection two_words ", text);
        Assert.Equal(new[] { "recipe grid (none)", "recipe grid a_b_c" }, EntryLines(text).Select(l => string.Join(' ', l.Split(' ')[..3])));
    }

    [Theory]
    [InlineData(null, "(none)")]
    [InlineData("", "(none)")]
    [InlineData("plain", "plain")]
    [InlineData("a b\tc\r\nd\u0001e f", "a_b_c__d_e_f")]
    public void Word(string? text, string expected) => Assert.Equal(expected, HandbookKeyTrace.Word(text));

    [Theory]
    [InlineData("", "")]
    [InlineData("keep  spaces", "keep  spaces")]
    [InlineData("a\r\nb\tc\u0001d", "a  b c d")]
    public void Clean(string text, string expected) => Assert.Equal(expected, HandbookKeyTrace.Clean(text));

    [Fact]
    public void CleanCutsAtTheMaxDetailLength()
    {
        string exact = new('x', HandbookKeyTrace.MaxDetailLength);
        Assert.Equal(exact, HandbookKeyTrace.Clean(exact));
        Assert.Equal(exact + "...", HandbookKeyTrace.Clean(exact + "y\nz"));
        Assert.Equal(600, HandbookKeyTrace.MaxDetailLength);
    }

    [Fact]
    public void DetailsAreCleanedAndCut()
    {
        var trace = new HandbookKeyTrace(new HandbookFingerprint());
        trace.BeginSection("s", "k");
        trace.BeginEntry("e");
        trace.Detail("one\ntwo");
        trace.Detail(null);
        trace.Detail(new string('d', 700));
        trace.EndSection();
        Assert.Equal(new[] { "one two", new string('d', 600) + "..." }, trace.Sections[0].Entries[0].Details);
    }

    // ---- Content vs order ----

    private static HandbookKeyTrace.TraceSection TwoEntries(bool swapped, out string dump)
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        trace.BeginSection("s", "k");
        foreach (string id in swapped ? new[] { "b", "a" } : new[] { "a", "b" })
        {
            trace.BeginEntry(id);
            key.Add(id);
        }
        var writer = new StringWriter();
        trace.Write(writer, 0);
        dump = writer.ToString();
        return trace.Sections[0];
    }

    [Fact]
    public void SwappingEntriesKeepsTheContentAndChangesTheOrder()
    {
        HandbookKeyTrace.TraceSection plain = TwoEntries(false, out string plainDump);
        HandbookKeyTrace.TraceSection swapped = TwoEntries(true, out string swappedDump);
        Assert.Equal(plain.ContentHash(), swapped.ContentHash());
        Assert.NotEqual(plain.OrderHash(), swapped.OrderHash());
        Assert.NotEqual(plain.Hash, swapped.Hash);
        Assert.Equal(EntryLines(plainDump), EntryLines(swappedDump));
    }

    // ---- ReadSummary ----

    [Fact]
    public void ReadSummaryRoundTrips()
    {
        var key = new HandbookFingerprint();
        var trace = new HandbookKeyTrace(key);
        Feed(key, trace);
        var writer = new StringWriter();
        trace.Write(writer, key.GetHash(), new[] { "comment" });

        HandbookKeyTrace.Summary? summary = HandbookKeyTrace.ReadSummary(new StringReader(writer.ToString()));
        Assert.NotNull(summary);
        Assert.Equal(key.GetHash(), summary!.Key);
        Assert.Equal(trace.SectionHashes(), summary.Sections);
    }

    [Fact]
    public void ReadSummaryOfNoSections()
    {
        HandbookKeyTrace.Summary? summary = HandbookKeyTrace.ReadSummary(new StringReader(HandbookKeyTrace.HeaderLine + "\nkey 00000000000000ff\n"));
        Assert.NotNull(summary);
        Assert.Equal(0xffUL, summary!.Key);
        Assert.Empty(summary.Sections);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# EvenBetterHandbook key dump v2\nkey 0000000000000001\n")]
    [InlineData("key 0000000000000001\n")]
    [InlineData("# EvenBetterHandbook key dump v1\n")]
    [InlineData("# EvenBetterHandbook key dump v1\n# comment only\n")]
    [InlineData("# EvenBetterHandbook key dump v1\nsection a 0000000000000001\n")]
    [InlineData("# EvenBetterHandbook key dump v1\nkey 1\n")]
    [InlineData("# EvenBetterHandbook key dump v1\nkey 000000000000000G\n")]
    [InlineData("# EvenBetterHandbook key dump v1\nkey 00000000000000FF\n")]
    [InlineData("# EvenBetterHandbook key dump v1\nkey 0000000000000001\nsection a\n")]
    [InlineData("# EvenBetterHandbook key dump v1\nkey 0000000000000001\nsection a xyz entries=0\n")]
    [InlineData("# EvenBetterHandbook key dump v1\nkey 0000000000000001\nsection  0000000000000001\n")]
    public void ReadSummaryRejectsWhatIsNotADump(string text) => Assert.Null(HandbookKeyTrace.ReadSummary(new StringReader(text)));

    [Fact]
    public void ReadSummaryStopsAtTheBlankLine()
    {
        string text = HandbookKeyTrace.HeaderLine + "\n# c\nkey 0000000000000001\n"
            + "section a 0000000000000002 entries=0\n"
            + "\n"
            + "section b 0000000000000003 entries=0\n"
            + "section broken\n";
        HandbookKeyTrace.Summary? summary = HandbookKeyTrace.ReadSummary(new StringReader(text));
        Assert.NotNull(summary);
        Assert.Equal(new[] { ("a", 2UL) }, summary!.Sections);
    }

    // ---- DifferingSections ----

    private static (string, ulong)[] S(params (string, ulong)[] sections) => sections;

    [Fact]
    public void DifferingSectionsOfEqualListsIsEmpty()
        => Assert.Empty(HandbookKeyTrace.DifferingSections(S(("a", 1), ("b", 2)), S(("a", 1), ("b", 2))));

    [Fact]
    public void DifferingSectionsFindsAChangedHash()
        => Assert.Equal(new[] { "b" }, HandbookKeyTrace.DifferingSections(S(("a", 1), ("b", 2), ("c", 3)), S(("a", 1), ("b", 9), ("c", 3))));

    [Fact]
    public void DifferingSectionsListsNowOnlyInNowOrderThenBeforeOnlyInBeforeOrder()
    {
        var before = S(("gone2", 1), ("same", 5), ("changed", 6), ("gone1", 2));
        var now = S(("new2", 3), ("changed", 7), ("same", 5), ("new1", 4));
        Assert.Equal(new[] { "new2", "changed", "new1", "gone2", "gone1" }, HandbookKeyTrace.DifferingSections(before, now));
    }

    [Fact]
    public void DifferingSectionsComparesTheFirstOccurrenceOfARepeatedName()
    {
        Assert.Empty(HandbookKeyTrace.DifferingSections(S(("a", 1), ("a", 2)), S(("a", 1))));
        Assert.Empty(HandbookKeyTrace.DifferingSections(S(("a", 1)), S(("a", 1), ("a", 9))));
        Assert.Equal(new[] { "a" }, HandbookKeyTrace.DifferingSections(S(("a", 2), ("a", 1)), S(("a", 1), ("a", 2))));
        Assert.Equal(new[] { "b" }, HandbookKeyTrace.DifferingSections(S(("b", 1), ("b", 1)), S()));
    }

    [Fact]
    public void RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new HandbookKeyTrace(null!));
        Assert.Throws<ArgumentNullException>(() => HandbookKeyTrace.ReadSummary(null!));
        Assert.Throws<ArgumentNullException>(() => HandbookKeyTrace.DifferingSections(null!, S()));
        Assert.Throws<ArgumentNullException>(() => HandbookKeyTrace.DifferingSections(S(), null!));
        Assert.Throws<ArgumentNullException>(() => new HandbookKeyTrace(new HandbookFingerprint()).Write(null!, 0));
    }

    /// <summary>The entry lines of a dump (everything after the first blank line, blank lines dropped).</summary>
    private static string[] EntryLines(string dump)
    {
        string[] lines = dump.Split('\n');
        int blank = Array.IndexOf(lines, "");
        return lines.Skip(blank + 1).Where(l => l.Length > 0).ToArray();
    }
}
