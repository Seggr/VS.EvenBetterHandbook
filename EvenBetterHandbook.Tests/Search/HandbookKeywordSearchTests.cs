using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// Search keywords (API contract 3, <see cref="HandbookEntry.Keywords"/>): <see cref="HandbookRanking.KeywordMatches"/> and the order
/// (title &gt; keyword &gt; weight), <see cref="HandbookMatch"/> without keywords, the title group of <see cref="HandbookTiers.Rank"/> (scopes
/// all / title; ignored by components / body), and <see cref="HandbookIndex"/>'s keywords field (Lucene agrees with the linear scan, a long
/// keyword run is always a candidate).
/// </summary>
public sealed class HandbookKeywordSearchTests
{
    private static HandbookEntry E(string key, string title, string body = "", string keywords = "", string components = "",
        HandbookKind kind = HandbookKind.Stack, int order = 0, float weight = 1f) => new()
    {
        Key = key,
        Title = title,
        Body = body,
        Keywords = keywords,
        Components = components,
        Kind = kind,
        CategoryCode = kind == HandbookKind.Tutorial ? "tutorial" : "stack",
        Order = order,
        SearchWeight = weight,
    };

    private static string[] Keys(IEnumerable<HandbookHit> hits) => hits.Select(h => h.Key).ToArray();

    private static string[] Shape(IEnumerable<HandbookTierGroup> groups)
        => groups.Select(g => g.Tier + ": " + string.Join(", ", g.Hits.Select(h => h.Key))).ToArray();

    // ---- HandbookMatch / KeywordMatches --------------------------------------------------------------------------------------------

    [Fact]
    public void ThreeArgumentMatchIsUnchanged()
    {
        var match = new HandbookMatch(1, 0, 2);
        Assert.Equal(0, match.KeywordMatches);
        Assert.Equal(new HandbookMatch(1, 0, 2, 0), match);
        Assert.True(match.IsMatch);
        Assert.False(new HandbookMatch(0, 0, 0).IsMatch);
        Assert.True(new HandbookMatch(0, 0, 0, 1).IsMatch);
    }

    [Theory]
    [InlineData("copper")]
    [InlineData(" ")] // whitespace: vanilla's match-everywhere pattern
    [InlineData("(")]
    public void KeywordMatchesIsZeroWithoutKeywords(string text)
    {
        var ranking = new HandbookRanking(text);
        HandbookEntry entry = E("a", "Copper ingot", body: "copper");
        Assert.Equal(0, ranking.KeywordMatches(entry));
        Assert.Equal(0, ranking.Match(entry).KeywordMatches);
        Assert.Equal(0, ranking.KeywordMatches(entry with { Keywords = null! }));
    }

    [Fact]
    public void KeywordMatchesCountsLikeTheTitle()
    {
        var ranking = new HandbookRanking("copper");
        Assert.Equal(2, ranking.KeywordMatches(E("a", "x", keywords: "cu\ncopper\nred COPPER")));
        Assert.Equal(1, new HandbookRanking("CU").KeywordMatches(E("a", "x", keywords: "cu")));
        // Whitespace text matches everywhere in a non-empty keyword string: Length + 1.
        Assert.Equal(3, new HandbookRanking(" ").KeywordMatches(E("a", "x", keywords: "cu")));
        Assert.Throws<ArgumentNullException>(() => ranking.KeywordMatches(null!));
    }

    [Fact]
    public void AKeywordOnlyPageMatches()
    {
        List<HandbookHit> hits = new HandbookRanking("cu").Rank(new[] { E("a", "Ingot", keywords: "cu"), E("b", "Plate") });
        HandbookHit hit = Assert.Single(hits);
        Assert.Equal("a", hit.Key);
        Assert.Equal(new HandbookMatch(0, 0, 0, 1), hit.Match);
    }

    [Fact]
    public void OrderIsTitleThenKeywordThenWeight()
    {
        HandbookEntry[] pages =
        {
            E("body-heavy", "Anvil", body: "copper", weight: 9f, order: 0),
            E("kw-heavy", "Ingot", keywords: "copper", weight: 5f, order: 1),
            E("kw-twice", "Plate", keywords: "copper\nred copper", weight: 1f, order: 2),
            E("title-loose", "Coppery", weight: 0.5f, order: 3), // a non-strict title match
            E("title", "Copper", weight: 0.1f, order: 4),
            E("kw-light", "Sheet", keywords: "copper", weight: 1f, order: 5),
        };
        List<HandbookHit> hits = new HandbookRanking("copper").Rank(pages);
        // Strict title, title, then the keyword pages (more keyword matches first, then weight), then the body-only page.
        Assert.Equal(new[] { "title", "title-loose", "kw-twice", "kw-heavy", "kw-light", "body-heavy" }, Keys(hits));
    }

    [Fact]
    public void PagesWithoutKeywordsRankExactlyAsBefore()
    {
        HandbookEntry[] pages =
        {
            E("a", "Copper ingot", body: "copper", order: 2),
            E("b", "Copper", order: 3),
            E("c", "Anvil", body: "copper copper", weight: 2f, order: 1),
            E("d", "Bowl", body: "copper", order: 0),
        };
        var ranking = new HandbookRanking("copper");
        string[] keys = Keys(ranking.Rank(pages));
        // The same as comparing with the 3-argument match counts (no keyword key).
        string[] reference = pages
            .Select(p => new HandbookHit(p, new HandbookMatch(ranking.Match(p).TitleMatches, ranking.Match(p).StrictTitleMatches, ranking.Match(p).TextMatches)))
            .Where(h => h.Match.IsMatch)
            .OrderBy(h => h, Comparer<HandbookHit>.Create(HandbookRanking.Compare))
            .Select(h => h.Key)
            .ToArray();
        Assert.Equal(reference, keys);
        Assert.Equal(new[] { "b", "a", "c", "d" }, keys);
    }

    // ---- HandbookTiers.Rank --------------------------------------------------------------------------------------------------------

    private static readonly HandbookEntry[] TierPages =
    {
        E("title", "Copper ingot", order: 1),
        E("kw", "Ingot", keywords: "copper", order: 2),
        E("kw-body", "Plate", body: "copper sheet", keywords: "copper", order: 3),
        E("body", "Anvil", body: "copper", order: 4),
        E("parts", "Pickaxe", components: "copper", order: 5),
        E("tut-kw", "Smithing", keywords: "copper", kind: HandbookKind.Tutorial, order: 6),
    };

    [Theory]
    [InlineData(HandbookSearchScope.All)]
    [InlineData(HandbookSearchScope.Title)]
    public void AKeywordMatchIsATitleMatchForScopesAllAndTitle(HandbookSearchScope scope)
    {
        List<HandbookTierGroup> groups = HandbookTiers.Rank(TierPages, "copper", scope);
        var expected = new List<string> { "Tutorials: tut-kw", "Title: title, kw-body, kw" };
        if (scope == HandbookSearchScope.All)
        {
            expected.Add("Components: parts");
            expected.Add("Body: body");
        }
        Assert.Equal(expected, Shape(groups));
        // Title matches first; the keyword pages after them (equal titles lengths: kw-body wins on its body match).
        HandbookHit kw = groups.Single(g => g.Tier == HandbookTier.Title).Hits.Single(h => h.Key == "kw");
        Assert.Equal(1, kw.Match.KeywordMatches);
    }

    [Theory]
    [InlineData(HandbookSearchScope.Body)]
    [InlineData(HandbookSearchScope.Components)]
    public void OtherScopesIgnoreKeywords(HandbookSearchScope scope)
    {
        List<HandbookTierGroup> groups = HandbookTiers.Rank(TierPages, "copper", scope);
        string[] expected = scope == HandbookSearchScope.Body ? new[] { "Body: kw-body, body" } : new[] { "Components: parts" };
        Assert.Equal(expected, Shape(groups));
        Assert.All(groups.SelectMany(g => g.Hits), h => Assert.Equal(0, h.Match.KeywordMatches));
    }

    [Fact]
    public void BodyScopeOrderIgnoresKeywordMatches()
    {
        // Without the keyword key, the longer-titled page with more keyword matches does not jump ahead.
        HandbookEntry[] pages =
        {
            E("long-kw", "Longer title", body: "copper", keywords: "copper\ncopper red", order: 1),
            E("short", "Short", body: "copper", order: 2),
        };
        Assert.Equal(new[] { "Body: short, long-kw" }, Shape(HandbookTiers.Rank(pages, "copper", HandbookSearchScope.Body)));
        Assert.Equal(new[] { "Title: long-kw" , "Body: short" }, Shape(HandbookTiers.Rank(pages, "copper", HandbookSearchScope.All)));
    }

    // ---- HandbookIndex: the keywords field -----------------------------------------------------------------------------------------

    private static List<HandbookEntry> KeywordCorpus()
    {
        var pages = new List<HandbookEntry>
        {
            E("ingot", "Ingot", keywords: "cu\ncopper metal", order: 0),
            E("plate", "Plate", body: "a sheet", keywords: "copper\nred metal", order: 1),
            E("copper", "Copper", body: "native copper", order: 2),
            E("anvil", "Anvil", body: "made of cu", order: 3),
            E("sword", "Sword", keywords: "epee\nblade", order: 4),
            E("tut", "Metalworking", keywords: "smithing\ncopper", kind: HandbookKind.Tutorial, order: 5),
            E("none", "Bowl", body: "clay", order: 6),
            E("dup", "Copper dup", keywords: "cu", order: 7) with { IsDuplicate = true },
        };
        var random = new Random(7);
        string[] words = { "cu", "copper", "tin", "metal", "red", "blade", "epee", "zinc", "smithing" };
        for (int i = 0; i < 60; i++)
        {
            string kw = string.Join("\n", Enumerable.Range(0, random.Next(0, 3)).Select(_ => words[random.Next(words.Length)]));
            pages.Add(E("gen" + i, "Page " + words[random.Next(words.Length)] + " " + i, body: random.Next(3) == 0 ? words[random.Next(words.Length)] : "",
                keywords: kw, order: 10 + i, weight: random.Next(3)));
        }
        return pages;
    }

    public static IEnumerable<object[]> Texts()
    {
        foreach (string text in new[] { "cu", "copper", "CU", "red metal", "epee", "épée", "meta", "smithing", "zzz", "per met" })
        {
            yield return new object[] { text };
        }
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void LuceneAgreesWithTheLinearScanOnKeywords(string text)
    {
        using var index = new HandbookIndex();
        index.Upsert(KeywordCorpus());
        foreach (HandbookQuery query in new[]
        {
            new HandbookQuery { Text = text },
            new HandbookQuery { Text = text, IncludeDuplicates = true },
            new HandbookQuery { Text = text, CategoryCode = "tutorial" },
        })
        {
            HandbookResults lucene = index.Search(query);
            HandbookResults linear = index.Search(query, forceLinear: true);
            Assert.Equal(HandbookSearchPath.Lucene, lucene.Path);
            Assert.Equal(Keys(linear.Hits), Keys(lucene.Hits));
            Assert.Equal(linear.Hits.Select(h => h.Match), lucene.Hits.Select(h => h.Match));
            foreach (HandbookSearchScope scope in Enum.GetValues<HandbookSearchScope>())
            {
                Assert.Equal(Shape(index.SearchTiers(query, scope, forceLinear: true)), Shape(index.SearchTiers(query, scope)));
            }
        }
    }

    [Fact]
    public void AKeywordOnlyPageIsFoundOnTheLucenePath()
    {
        using var index = new HandbookIndex();
        index.Upsert(KeywordCorpus());
        HandbookResults results = index.Search(new HandbookQuery { Text = "blade" });
        Assert.Equal(HandbookSearchPath.Lucene, results.Path);
        Assert.Contains("sword", Keys(results.Hits));
        // Diacritics are ignored (keywords are folded like the title).
        Assert.Contains("sword", Keys(index.Search(new HandbookQuery { Text = "épée" }).Hits));
        Assert.Equal(new[] { "Title: sword" },
            Shape(index.SearchTiers(new HandbookQuery { Text = "epee", Keys = new HashSet<string> { "sword" } }, HandbookSearchScope.Title)));
    }

    [Fact]
    public void ALongKeywordRunIsAlwaysACandidate()
    {
        // A whitespace-free run longer than MaxSafeRunLength, with the word straddling Lucene's token length limit.
        string run = new string('x', 252) + "copper" + new string('y', 10);
        Assert.True(HandbookIndex.HasLongRun(run));
        using var index = new HandbookIndex();
        index.Upsert(new[] { E("long", "Ingot", keywords: run), E("short", "Plate", keywords: "tin") });
        HandbookResults lucene = index.Search(new HandbookQuery { Text = "copper" });
        Assert.Equal(HandbookSearchPath.Lucene, lucene.Path);
        Assert.Equal(new[] { "long" }, Keys(lucene.Hits));
        Assert.Equal(Keys(index.Search(new HandbookQuery { Text = "copper" }, forceLinear: true).Hits), Keys(lucene.Hits));
        Assert.Equal(new[] { "Title: long" }, Shape(index.SearchTiers(new HandbookQuery { Text = "copper" }, HandbookSearchScope.All)));
    }
}
