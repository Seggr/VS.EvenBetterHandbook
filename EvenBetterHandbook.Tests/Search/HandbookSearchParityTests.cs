using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>The shared parity corpus: ~3000 generated pages, some re-upserted with new text, indexed once per test class.</summary>
public sealed class ParityCorpusFixture : IDisposable
{
    public ParityCorpusFixture()
    {
        List<HandbookEntry> generated = HandbookCorpus.Generate(3000);
        Index = HandbookCorpus.BuildIndex(generated);

        // Replace 150 pages (new title/body/filters): the index must search the replacement, never the first version.
        var rng = new Random(7);
        var replaced = new Dictionary<string, HandbookEntry>(StringComparer.Ordinal);
        foreach (HandbookEntry entry in generated.Where(e => !e.Key.StartsWith("special-", StringComparison.Ordinal)).OrderBy(_ => rng.Next()).Take(150))
        {
            replaced[entry.Key] = entry with
            {
                Title = "Replaced " + entry.Title.ToUpperInvariant(),
                Body = "rewritten body mentions core samples and saw-blade " + entry.Body,
                CategoryCode = entry.CategoryCode == "stack" ? "guide" : "stack",
                Kind = entry.CategoryCode == "stack" ? HandbookKind.Guide : HandbookKind.Stack,
                IsDuplicate = !entry.IsDuplicate,
                CreativeTabs = new[] { "tools", "tools" },
            };
        }
        Index.Upsert(replaced.Values, generation: 2);
        Entries = generated.Select(e => replaced.TryGetValue(e.Key, out HandbookEntry? r) ? r : e).ToList();
    }

    public HandbookIndex Index { get; }

    /// <summary>The final entries (the reference for the linear search).</summary>
    public List<HandbookEntry> Entries { get; }

    public void Dispose() => Index.Dispose();
}

/// <summary>
/// The core guarantee of the Lucene handbook search: <see cref="HandbookIndex.Search"/> (Lucene candidates + vanilla re-rank),
/// <c>Search(forceLinear: true)</c> and <see cref="HandbookLinearSearch.Search"/> return the same keys in the same order with
/// the same match counts, for awkward texts and every filter combination.
/// </summary>
public sealed class HandbookSearchParityTests : IClassFixture<ParityCorpusFixture>
{
    private readonly ParityCorpusFixture corpus;

    public HandbookSearchParityTests(ParityCorpusFixture corpus) => this.corpus = corpus;

    public static IEnumerable<object[]> Texts()
    {
        string[] texts =
        {
            "(", "a(b", " ", "\\", "*", "?", "x*y", "a?b", "épée", "EPEE", "epee", "naïve", "NAIVE", "saw-blade", "saw", "blade",
            "-", "--", "ore", "core", "Ore cOrE", "iron ingot", "IRON INGOT", "iron   ingot\tcopper\nplate", "copper (ingot)",
            "«quote»", "\"word\"", HandbookCorpus.LongRun, HandbookCorpus.LongRun.Substring(40, 260), new string('k', 230),
            "", "   ", "\t\n", "smørrebrød", "smorrebrod", "STRASSE", "Straße", "æther", "aether", "c:\\mods", "50%", "#tag",
            "x-ray", "half-timbered", "right-click", "e", "zzzznotfound", "iron iron iron", "pre-heat well-known co-op",
            "Replaced", "rewritten", ".", "[", "^", "$", "|", "+", "{", "a.b",
            string.Join(" ", Enumerable.Range(0, 300).Select(i => "w" + i)), // more than MaxLuceneWords: linear path
        };
        return texts.Select(t => new object[] { t });
    }

    public static IEnumerable<(string Name, HandbookQuery Query)> Filters(string text)
    {
        yield return ("default", new HandbookQuery { Text = text });
        yield return ("cat=stack", new HandbookQuery { Text = text, CategoryCode = "stack" });
        yield return ("cat=guide", new HandbookQuery { Text = text, CategoryCode = "guide" });
        yield return ("cat=empty", new HandbookQuery { Text = text, CategoryCode = "" });
        yield return ("cat=missing", new HandbookQuery { Text = text, CategoryCode = "nope" });
        yield return ("kinds=stack,guide", new HandbookQuery { Text = text, IncludeKinds = new HashSet<HandbookKind> { HandbookKind.Stack, HandbookKind.Guide } });
        yield return ("kinds=other", new HandbookQuery { Text = text, IncludeKinds = new HashSet<HandbookKind> { HandbookKind.Other } });
        yield return ("kinds=empty", new HandbookQuery { Text = text, IncludeKinds = new HashSet<HandbookKind>() });
        yield return ("tab=tools", new HandbookQuery { Text = text, CreativeTab = "tools" });
        yield return ("tab=empty", new HandbookQuery { Text = text, CreativeTab = "" });
        yield return ("dups", new HandbookQuery { Text = text, IncludeDuplicates = true });
        yield return ("combo", new HandbookQuery
        {
            Text = text,
            CategoryCode = "stack",
            IncludeKinds = new HashSet<HandbookKind> { HandbookKind.Stack },
            CreativeTab = "tools",
            IncludeDuplicates = true,
        });
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void LuceneForcedLinearAndLinearSearchAgree(string text)
    {
        foreach ((string name, HandbookQuery query) in Filters(text))
        {
            string context = $"text '{Describe(text)}' / {name}";
            HandbookResults reference = HandbookLinearSearch.Search(corpus.Entries, query);
            HandbookResults lucene = corpus.Index.Search(query);
            HandbookResults forced = corpus.Index.Search(query, forceLinear: true);

            HandbookCorpus.AssertSameResults(reference, lucene, context + " (Search)");
            HandbookCorpus.AssertSameResults(reference, forced, context + " (forceLinear)");

            HandbookSearchPath expectedPath = text.Length == 0
                ? HandbookSearchPath.Browse
                : corpus.Index.LuceneWords(text) is null ? HandbookSearchPath.Linear : HandbookSearchPath.Lucene;
            Assert.Equal(expectedPath, lucene.Path);
            Assert.Equal(text.Length == 0 ? HandbookSearchPath.Browse : HandbookSearchPath.Linear, forced.Path);
        }
    }

    [Theory]
    [InlineData("iron", 10)]
    [InlineData("ore", 1)]
    [InlineData("(", 25)]
    [InlineData("", 7)]
    [InlineData("saw-blade", 0)]
    public void MaxTruncatesTheSameOrderAndKeepsTheTotal(string text, int max)
    {
        var query = new HandbookQuery { Text = text };
        HandbookResults full = HandbookLinearSearch.Search(corpus.Entries, query);
        HandbookResults lucene = corpus.Index.Search(query, max);
        Assert.Equal(full.TotalHits, lucene.TotalHits);
        Assert.Equal(full.Hits.Take(max).Select(h => h.Key), lucene.Hits.Select(h => h.Key));
    }

    [Fact]
    public void NegativeMaxReturnsNoHitsButTheTotal()
    {
        HandbookResults result = corpus.Index.Search(new HandbookQuery { Text = "iron" }, max: -5);
        Assert.Empty(result.Hits);
        Assert.True(result.TotalHits > 0);
    }

    [Fact]
    public void ExpectedPathsForAwkwardTexts()
    {
        Assert.Equal(HandbookSearchPath.Linear, corpus.Index.Search(new HandbookQuery { Text = "(" }).Path);
        Assert.Equal(HandbookSearchPath.Linear, corpus.Index.Search(new HandbookQuery { Text = "a(b" }).Path);
        Assert.Equal(HandbookSearchPath.Linear, corpus.Index.Search(new HandbookQuery { Text = " " }).Path);
        Assert.Equal(HandbookSearchPath.Browse, corpus.Index.Search(new HandbookQuery { Text = "" }).Path);
        Assert.Equal(HandbookSearchPath.Lucene, corpus.Index.Search(new HandbookQuery { Text = "\\" }).Path);
        Assert.Equal(HandbookSearchPath.Lucene, corpus.Index.Search(new HandbookQuery { Text = "x*y" }).Path);
        Assert.Equal(HandbookSearchPath.Lucene, corpus.Index.Search(new HandbookQuery { Text = HandbookCorpus.LongRun }).Path);
    }

    [Fact]
    public void SubstringQueryFindsWordInsideAnotherWord()
    {
        // "ore" is a substring of "core", "explore", "boreal": vanilla's regex finds those, so must the Lucene path.
        HandbookResults result = corpus.Index.Search(new HandbookQuery { Text = "ore" });
        Assert.Equal(HandbookSearchPath.Lucene, result.Path);
        Assert.Contains(result.Hits, h => h.Entry.Title.Contains("core", StringComparison.OrdinalIgnoreCase)
            && !h.Entry.Title.Replace("core", "", StringComparison.OrdinalIgnoreCase).Contains("ore", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LongRunQueriesFindTheLongRunPages()
    {
        // The 300-char run exceeds Lucene's 255-char token limit; such pages are always candidates.
        string[] keys = corpus.Index.Search(new HandbookQuery { Text = HandbookCorpus.LongRun }).Hits.Select(h => h.Key).ToArray();
        Assert.Contains("special-longrun-alone", keys);
        Assert.Contains("special-longrun-inside", keys);

        string[] straddling = corpus.Index.Search(new HandbookQuery { Text = HandbookCorpus.LongRun.Substring(40, 260) })
            .Hits.Select(h => h.Key).ToArray();
        Assert.Contains("special-longrun-inside", straddling);

        string[] title = corpus.Index.Search(new HandbookQuery { Text = new string('k', 230) + "ore" }).Hits.Select(h => h.Key).ToArray();
        Assert.Contains("special-longrun-title", title);
    }

    [Fact]
    public void ReplacedPagesAreSearchedInTheirNewVersionOnly()
    {
        HandbookResults result = corpus.Index.Search(new HandbookQuery { Text = "Replaced", IncludeDuplicates = true });
        Assert.Equal(150, result.TotalHits);
        Assert.Equal(corpus.Entries.Count, corpus.Index.Count);
    }

    [Fact]
    public void DiacriticsInTheQueryAreFoldedLikeVanilla()
    {
        // "épée" → "epee" (vanilla's ToSearchFriendly); the body "épée" itself is NOT friendly text, so vanilla does not match it.
        string[] accented = corpus.Index.Search(new HandbookQuery { Text = "épée" }).Hits.Select(h => h.Key).ToArray();
        string[] upper = corpus.Index.Search(new HandbookQuery { Text = "EPEE" }).Hits.Select(h => h.Key).ToArray();
        Assert.NotEmpty(accented);
        Assert.Equal(upper, accented);
        Assert.DoesNotContain("special-body-only", accented);
    }

    private static string Describe(string text) => text.Length > 40 ? text.Substring(0, 37) + "...(" + text.Length + ")" : text.Replace("\n", "\\n").Replace("\t", "\\t");
}

/// <summary>
/// Parity on tiny corpora for characters whose case-insensitive regex equivalence may differ from Lucene's LowerCase + ASCIIFolding
/// (Greek sigma forms, micro sign, Kelvin / Angstrom signs, long s, Turkish i, sharp s). The Lucene path must never miss a page
/// vanilla's regex matches.
/// </summary>
public sealed class HandbookUnicodeCaseParityTests
{
    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { "ΟΔΟΣ", "οδος" },
        new object[] { "οδος", "ΟΔΟΣ" },
        new object[] { "οδοσ", "οδος" },
        new object[] { "οδος", "οδοσ" },
        new object[] { "\u00B5m", "\u03BCm" },     // micro sign vs Greek mu
        new object[] { "\u03BCm", "\u00B5m" },
        new object[] { "\u039Cm", "\u00B5m" },
        new object[] { "\u212Aelvin", "kelvin" },  // Kelvin sign
        new object[] { "kelvin", "\u212Aelvin" },
        new object[] { "\u212Bngstrom", "\u00E5ngstrom" }, // Angstrom sign
        new object[] { "\u00C5ngstrom", "\u212Bngstrom" },
        new object[] { "\u017Fword", "sword" },     // long s
        new object[] { "sword", "\u017Fword" },
        new object[] { "\u0130stanbul", "istanbul" },
        new object[] { "istanbul", "\u0130STANBUL" },
        new object[] { "\u0131", "I" },
        new object[] { "STRA\u1E9EE", "stra\u00DFe" },  // capital sharp s
        new object[] { "\u0434\u043E\u043C", "\u0414\u041E\u041C" },
        new object[] { "\u01C5", "\u01C6" },       // titlecase digraph Dž vs dž
        new object[] { "\u01C4", "\u01C5" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void LuceneCandidatesNeverMissARegexMatch(string pageWord, string queryWord)
    {
        var entries = new List<HandbookEntry>
        {
            new() { Key = "title", Title = "The " + pageWord + " page", Order = 0 },
            new() { Key = "body", Title = "Body page", Body = "mentions " + pageWord + " here", Order = 1 },
            new() { Key = "none", Title = "Nothing", Body = "unrelated", Order = 2 },
        };
        using HandbookIndex index = HandbookCorpus.BuildIndex(entries);
        var query = new HandbookQuery { Text = queryWord };
        HandbookCorpus.AssertSameResults(HandbookLinearSearch.Search(entries, query), index.Search(query),
            $"page word '{pageWord}' (U+{(int)pageWord[0]:X4}) / query '{queryWord}' (U+{(int)queryWord[0]:X4})");
    }
}
