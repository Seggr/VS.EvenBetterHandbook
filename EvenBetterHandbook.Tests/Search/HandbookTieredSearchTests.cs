using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// The component parity corpus: the generated pages with component text (<see cref="HandbookCorpus.WithComponents"/>), some re-upserted
/// with new text and components, indexed once with the components in the entries (<see cref="Index"/>) and once without them, patched in
/// afterwards (<see cref="Patched"/>, <see cref="HandbookIndex.PatchComponents"/>).
/// </summary>
public sealed class ComponentCorpusFixture : IDisposable
{
    public ComponentCorpusFixture()
    {
        List<HandbookEntry> generated = HandbookCorpus.WithComponents(HandbookCorpus.Generate(3000));
        Index = HandbookCorpus.BuildIndex(generated);

        // Replace 100 pages (new title, body, filters and components): only the replacement may be searched.
        var rng = new Random(11);
        var replaced = new Dictionary<string, HandbookEntry>(StringComparer.Ordinal);
        foreach (HandbookEntry entry in generated.Where(e => !e.Key.StartsWith("special-", StringComparison.Ordinal)).OrderBy(_ => rng.Next()).Take(100))
        {
            replaced[entry.Key] = entry with
            {
                Title = "Swapped " + entry.Title,
                Components = entry.Components.Length == 0 ? "Gizmo part" : "",
                IsItemPage = !entry.IsItemPage,
                CreativeTabs = new[] { "tools" },
            };
        }
        Index.Upsert(replaced.Values, generation: 2);
        Entries = generated.Select(e => replaced.TryGetValue(e.Key, out HandbookEntry? r) ? r : e).ToList();

        Components = Entries.ToDictionary(e => e.Key, e => e.Components, StringComparer.Ordinal);
        Patched = HandbookCorpus.BuildIndex(Entries.Select(e => e with { Components = "" }).ToList(), seed: 5);
        PatchedCount = Patched.PatchComponents(key => Components.TryGetValue(key, out string? text) ? text : null);
    }

    /// <summary>Built with the components in the entries.</summary>
    public HandbookIndex Index { get; }

    /// <summary>Built without components, then <see cref="HandbookIndex.PatchComponents"/>.</summary>
    public HandbookIndex Patched { get; }

    /// <summary>What the patch reported.</summary>
    public int PatchedCount { get; }

    /// <summary>The final entries (the reference).</summary>
    public List<HandbookEntry> Entries { get; }

    /// <summary>Component text per page code.</summary>
    public Dictionary<string, string> Components { get; }

    public void Dispose()
    {
        Index.Dispose();
        Patched.Dispose();
    }
}

/// <summary>
/// <see cref="HandbookIndex.SearchTiers"/>: the Lucene path, the forced linear path and <see cref="HandbookTiers.Rank"/> over the filtered
/// entries give the same groups (same keys, same order, same match counts) for every scope and filter, including the item category; the
/// components patched in later search like components indexed with the page; and <see cref="HandbookIndex.Search"/> (v1, vanilla's
/// matching) never looks at the components.
/// </summary>
public sealed class HandbookTieredSearchParityTests : IClassFixture<ComponentCorpusFixture>
{
    private readonly ComponentCorpusFixture corpus;

    public HandbookTieredSearchParityTests(ComponentCorpusFixture corpus) => this.corpus = corpus;

    /// <summary>The v1 parity texts (without the 300-word text: linear on every path, and slow; see <see cref="ManyWordsTextAgrees"/>) plus
    /// words of the component text.</summary>
    public static IEnumerable<object[]> Texts()
        => HandbookSearchParityTests.Texts()
            .Where(t => HandbookSearchText.Words((string)t[0]).Count <= HandbookIndex.MaxLuceneWords)
            .Concat(new[] { "unobtainium", "UNOBTAINIUM gear", "gizmo", "swapped", "fitting", "brass", "nugget" }.Select(t => new object[] { t }));

    [Fact]
    public void ManyWordsTextAgrees()
    {
        string text = string.Join(" ", Enumerable.Range(0, 300).Select(i => "w" + i)) + " unobtainium";
        Assert.Null(corpus.Index.LuceneWords(text));
        var query = new HandbookQuery { Text = text };
        List<HandbookTierGroup> reference = HandbookTiers.Rank(corpus.Entries.Where(query.Matches), text, HandbookSearchScope.All);
        Assert.Contains(reference.SelectMany(g => g.Hits), h => h.Key == "special-components-only");
        AssertSameGroups(reference, corpus.Index.SearchTiers(query, HandbookSearchScope.All), "many words (Lucene)");
        AssertSameGroups(reference, corpus.Patched.SearchTiers(query, HandbookSearchScope.All), "many words (patched)");
    }

    /// <summary>
    /// The filters checked here (every search compiles vanilla's regexes, so the matrix is kept small): the v1 parity tests already cover
    /// each plain filter on the shared Lucene filter code; these add the item category, alone and with the others.
    /// </summary>
    private static IEnumerable<(string Name, HandbookQuery Query)> Filters(string text, bool all)
    {
        yield return ("default", new HandbookQuery { Text = text });
        yield return ("itemcat=tools", new HandbookQuery { Text = text, ItemCategory = "tools" });
        if (!all)
        {
            yield break;
        }
        yield return ("combo", HandbookSearchParityTests.Filters(text).Single(f => f.Name == "combo").Query);
        yield return ("dups", new HandbookQuery { Text = text, IncludeDuplicates = true });
        yield return ("itemcat=missing+dups", new HandbookQuery { Text = text, ItemCategory = "nope", IncludeDuplicates = true });
        yield return ("itemcat=general+cat=stack+tab", new HandbookQuery
        {
            Text = text,
            ItemCategory = "general",
            CategoryCode = "stack",
            CreativeTab = "tools",
        });
    }

    private static string[] Describe(IEnumerable<HandbookTierGroup> groups)
        => groups.Select(g => g.Tier + ": " + string.Join(", ", g.Hits.Select(h => h.Key + " " + h.Match))).ToArray();

    private static void AssertSameGroups(List<HandbookTierGroup> expected, List<HandbookTierGroup> actual, string context)
    {
        string[] e = Describe(expected);
        string[] a = Describe(actual);
        if (!e.SequenceEqual(a, StringComparer.Ordinal))
        {
            string[] expectedKeys = expected.SelectMany(g => g.Hits).Select(h => h.Key).ToArray();
            string[] actualKeys = actual.SelectMany(g => g.Hits).Select(h => h.Key).ToArray();
            Assert.Fail($"{context}: groups differ (expected [{string.Join(", ", expected.Select(g => g.Tier + " " + g.Hits.Count))}], actual "
                + $"[{string.Join(", ", actual.Select(g => g.Tier + " " + g.Hits.Count))}]; missing [{string.Join(", ", expectedKeys.Except(actualKeys).Take(10))}]; "
                + $"extra [{string.Join(", ", actualKeys.Except(expectedKeys).Take(10))}]).");
        }
    }

    private static string Short(string text) => text.Length > 40 ? text.Substring(0, 37) + "...(" + text.Length + ")" : text.Replace("\n", "\\n").Replace("\t", "\\t");

    [Theory]
    [MemberData(nameof(Texts))]
    public void LuceneForcedLinearAndRankAgreeForEveryScope(string text)
    {
        foreach (HandbookSearchScope scope in HandbookSearchScopes.Ordered)
        {
            foreach ((string name, HandbookQuery query) in Filters(text, all: scope == HandbookSearchScope.All))
            {
                string context = $"text '{Short(text)}' / {scope} / {name}";
                List<HandbookTierGroup> reference = HandbookTiers.Rank(corpus.Entries.Where(query.Matches), text, scope);
                AssertSameGroups(reference, corpus.Index.SearchTiers(query, scope), context + " (Lucene)");
                AssertSameGroups(reference, corpus.Patched.SearchTiers(query, scope), context + " (patched)");
                if (name == "default")
                {
                    AssertSameGroups(reference, corpus.Index.SearchTiers(query, scope, forceLinear: true), context + " (forceLinear)");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void V1SearchKeepsVanillasMatchingWithComponentsInTheIndex(string text)
    {
        foreach ((string name, HandbookQuery query) in Filters(text, all: false))
        {
            string context = $"text '{Short(text)}' / {name}";
            HandbookResults reference = HandbookLinearSearch.Search(corpus.Entries, query);
            HandbookResults lucene = corpus.Index.Search(query);
            HandbookCorpus.AssertSameResults(reference, lucene, context + " (Search)");
            HandbookCorpus.AssertSameResults(reference, corpus.Patched.Search(query), context + " (patched)");
            // Never a page that only matched through its components.
            if (text.Length > 0)
            {
                Assert.All(lucene.Hits, h => Assert.True(h.Match.IsMatch, context + ": " + h.Key + " is not a title / body match"));
            }
        }
    }

    [Fact]
    public void ComponentOnlyMatchesAreFoundByTheTiersButNotByV1()
    {
        var query = new HandbookQuery { Text = "unobtainium" };
        string[] v1 = corpus.Index.Search(query).Hits.Select(h => h.Key).ToArray();
        Assert.Equal(new[] { "special-title-and-components" }, v1);
        Assert.Equal(v1, corpus.Index.Search(query, forceLinear: true).Hits.Select(h => h.Key));
        Assert.Equal(HandbookSearchPath.Lucene, corpus.Index.Search(query).Path);

        List<HandbookTierGroup> tiers = corpus.Index.SearchTiers(query, HandbookSearchScope.All);
        Assert.Equal(new[] { HandbookTier.Tutorials, HandbookTier.Title, HandbookTier.Components }, tiers.Select(g => g.Tier));
        Assert.Equal(new[] { "special-tutorial-components" }, tiers[0].Hits.Select(h => h.Key));
        Assert.Equal(new[] { "special-title-and-components" }, tiers[1].Hits.Select(h => h.Key));
        Assert.Equal(new[] { "special-components-only" }, tiers[2].Hits.Select(h => h.Key));

        // Components scope: the title match moves to the components group.
        List<HandbookTierGroup> parts = corpus.Index.SearchTiers(query, HandbookSearchScope.Components);
        Assert.Equal(new[] { HandbookTier.Tutorials, HandbookTier.Components }, parts.Select(g => g.Tier));
        // Same weight: the shorter title ("Plain widget") first.
        Assert.Equal(new[] { "special-components-only", "special-title-and-components" }, parts[1].Hits.Select(h => h.Key));

        // Title and Body scopes do not see the component-only pages.
        Assert.DoesNotContain(corpus.Index.SearchTiers(query, HandbookSearchScope.Title).SelectMany(g => g.Hits), h => h.Key == "special-components-only");
        Assert.Empty(corpus.Index.SearchTiers(query, HandbookSearchScope.Body));
    }

    [Fact]
    public void LongRunComponentsAreAlwaysCandidates()
    {
        // The component run exceeds Lucene's 255-char token limit; a query straddling the split must still find it.
        var query = new HandbookQuery { Text = HandbookCorpus.LongRun.Substring(40, 260) };
        Assert.NotNull(corpus.Index.LuceneWords(query.Text));
        List<HandbookTierGroup> tiers = corpus.Index.SearchTiers(query, HandbookSearchScope.Components);
        Assert.Contains(tiers.SelectMany(g => g.Hits), h => h.Key == "special-components-longrun");
        Assert.Contains(corpus.Patched.SearchTiers(query, HandbookSearchScope.Components).SelectMany(g => g.Hits),
            h => h.Key == "special-components-longrun");
    }

    [Fact]
    public void ReplacedComponentsAreSearchedInTheirNewVersionOnly()
    {
        var query = new HandbookQuery { Text = "gizmo", IncludeDuplicates = true };
        int expected = corpus.Entries.Count(e => e.Components.Contains("Gizmo", StringComparison.Ordinal));
        Assert.True(expected > 0);
        List<HandbookTierGroup> tiers = corpus.Index.SearchTiers(query, HandbookSearchScope.Components);
        Assert.Equal(expected, tiers.Sum(g => g.Hits.Count));
    }

    [Fact]
    public void PatchedIndexHoldsTheSameEntries()
    {
        Assert.Equal(corpus.Entries.Count(e => e.Components.Length > 0), corpus.PatchedCount);
        Assert.Equal(corpus.Entries.Count, corpus.Patched.Count);
        foreach (HandbookEntry entry in corpus.Entries)
        {
            Assert.True(corpus.Patched.TryGet(entry.Key, out HandbookEntry? patched));
            Assert.Equal(entry, patched);
        }
    }

    [Fact]
    public void EmptyTextBrowsesWithTutorialsFirst()
    {
        var query = new HandbookQuery();
        List<HandbookTierGroup> tiers = corpus.Index.SearchTiers(query, HandbookSearchScope.All);
        Assert.Equal(new[] { HandbookTier.Tutorials, HandbookTier.Pages }, tiers.Select(g => g.Tier));
        Assert.All(tiers[0].Hits, h => Assert.Equal(HandbookKind.Tutorial, h.Entry.Kind));
        Assert.All(tiers[1].Hits, h => Assert.NotEqual(HandbookKind.Tutorial, h.Entry.Kind));
        // Same pages, same order as the v1 browse, split.
        string[] browse = corpus.Index.Browse(query).Hits.Select(h => h.Key).ToArray();
        Assert.Equal(browse.Where(k => tiers[0].Hits.Any(h => h.Key == k)), tiers[0].Hits.Select(h => h.Key));
        Assert.Equal(browse.Length, tiers.Sum(g => g.Hits.Count));
    }
}

/// <summary>
/// <see cref="HandbookIndex.PatchComponents"/> and <see cref="HandbookIndex.SearchTiers"/> on small indexes: the changed count, the kept
/// generation (so <see cref="HandbookIndex.DeleteStale"/> still works), the field becoming searchable, and the disposed state.
/// </summary>
public sealed class HandbookIndexComponentsTests
{
    private static HandbookEntry Page(string key, string title, string body = "", string components = "", int order = 0) => new()
    {
        Key = key,
        Title = title,
        Body = body,
        Components = components,
        Order = order,
        CategoryCode = "stack",
        Kind = HandbookKind.Stack,
    };

    private static string[] TierKeys(HandbookIndex index, string text, HandbookSearchScope scope, bool forceLinear = false)
        => index.SearchTiers(new HandbookQuery { Text = text }, scope, forceLinear).SelectMany(g => g.Hits).Select(h => h.Key)
            .OrderBy(k => k, StringComparer.Ordinal).ToArray();

    private static string[] V1Keys(HandbookIndex index, string text, bool forceLinear = false)
        => index.Search(new HandbookQuery { Text = text }, forceLinear: forceLinear).Hits.Select(h => h.Key)
            .OrderBy(k => k, StringComparer.Ordinal).ToArray();

    [Fact]
    public void PatchComponentsCountsOnlyChangedEntries()
    {
        using var index = new HandbookIndex();
        index.Upsert(new[] { Page("a", "Pickaxe"), Page("b", "Axe"), Page("c", "Saw", components: "old part") }, generation: 1);

        var asked = new List<string>();
        int changed = index.PatchComponents(key =>
        {
            asked.Add(key);
            return key switch { "a" => "iron ore", "b" => "", _ => "old part" };
        });
        Assert.Equal(1, changed);
        Assert.Equal(new[] { "a", "b", "c" }, asked.OrderBy(k => k, StringComparer.Ordinal));
        Assert.True(index.TryGet("a", out HandbookEntry? a));
        Assert.Equal("iron ore", a!.Components);

        // The same patch again changes nothing; null means empty.
        Assert.Equal(0, index.PatchComponents(key => key == "a" ? "iron ore" : key == "c" ? "old part" : null));
        Assert.Equal(2, index.PatchComponents(_ => null));
        Assert.All(index.GetEntries(), e => Assert.Equal("", e.Components));
    }

    [Fact]
    public void PatchComponentsMakesTheFieldSearchable()
    {
        using var index = new HandbookIndex();
        index.Upsert(new[] { Page("a", "Pickaxe", "a mining tool"), Page("b", "Ore pile", "ore") }, generation: 1);
        Assert.Empty(TierKeys(index, "copper", HandbookSearchScope.Components));

        Assert.Equal(1, index.PatchComponents(key => key == "a" ? "copper pickaxe head\nstick" : null));

        Assert.Equal(new[] { "a" }, TierKeys(index, "copper", HandbookSearchScope.Components));
        Assert.Equal(new[] { "a" }, TierKeys(index, "copper", HandbookSearchScope.Components, forceLinear: true));
        Assert.Equal(new[] { "a" }, TierKeys(index, "copper", HandbookSearchScope.All));
        Assert.Empty(TierKeys(index, "copper", HandbookSearchScope.Title));
        Assert.Empty(TierKeys(index, "copper", HandbookSearchScope.Body));
        List<HandbookTierGroup> groups = index.SearchTiers(new HandbookQuery { Text = "copper" }, HandbookSearchScope.All);
        Assert.Equal(HandbookTier.Components, Assert.Single(groups).Tier);

        // v1 search: vanilla's fields only.
        Assert.Empty(V1Keys(index, "copper"));
        Assert.Empty(V1Keys(index, "copper", forceLinear: true));
        Assert.Equal(new[] { "b" }, V1Keys(index, "ore"));
    }

    [Fact]
    public void PatchComponentsKeepsTheGenerationSoDeleteStaleStillWorks()
    {
        using var index = new HandbookIndex();
        index.Upsert(new[] { Page("old", "Old page") }, generation: 1);
        index.Upsert(new[] { Page("new", "New page") }, generation: 3);
        Assert.Equal(2, index.PatchComponents(_ => "gear"));

        // The patched "old" entry is still generation 1: it goes; "new" (generation 3) stays with its components.
        Assert.Equal(1, index.DeleteStale(3));
        Assert.False(index.TryGet("old", out _));
        Assert.True(index.TryGet("new", out HandbookEntry? kept));
        Assert.Equal("gear", kept!.Components);
        Assert.Equal(new[] { "new" }, TierKeys(index, "gear", HandbookSearchScope.Components));
        Assert.Equal(new[] { "new" }, TierKeys(index, "gear", HandbookSearchScope.Components, forceLinear: true));
        Assert.Equal(0, index.DeleteStale(3));
        Assert.Equal(1, index.DeleteStale(4));
        Assert.Empty(TierKeys(index, "gear", HandbookSearchScope.Components));
    }

    [Fact]
    public void PatchedLongRunComponentsAreFoundAndLeaveWhenPatchedAway()
    {
        using var index = new HandbookIndex();
        string run = new string('r', 300);
        index.Upsert(new[] { Page("long", "Long"), Page("short", "Short", components: "rrr") }, generation: 1);
        index.PatchComponents(key => key == "long" ? run : "rrr");
        Assert.Equal(new[] { "long", "short" }, TierKeys(index, "rrr", HandbookSearchScope.Components));
        Assert.Equal(new[] { "long" }, TierKeys(index, new string('r', 280), HandbookSearchScope.Components));

        index.PatchComponents(key => key == "long" ? "" : "rrr");
        Assert.Equal(new[] { "short" }, TierKeys(index, "rrr", HandbookSearchScope.Components));
        Assert.Empty(TierKeys(index, new string('r', 280), HandbookSearchScope.Components));
    }

    [Fact]
    public void UpsertAfterPatchReplacesTheComponents()
    {
        using var index = new HandbookIndex();
        index.Upsert(new[] { Page("a", "Pickaxe") }, generation: 1);
        index.PatchComponents(_ => "gear");
        index.Upsert(new[] { Page("a", "Pickaxe") }, generation: 1);
        Assert.Empty(TierKeys(index, "gear", HandbookSearchScope.All));
        Assert.True(index.TryGet("a", out HandbookEntry? a));
        Assert.Equal("", a!.Components);
    }

    [Fact]
    public void SearchTiersFiltersAndScopes()
    {
        using var index = new HandbookIndex();
        index.Upsert(new[]
        {
            Page("title", "Iron ingot", order: 1) with { IsItemPage = true, CreativeTabs = new[] { "general" } },
            Page("parts", "Pickaxe", components: "iron head", order: 2) with { IsItemPage = true, CreativeTabs = new[] { "tools" } },
            Page("body", "Anvil", body: "iron", order: 3) with { CategoryCode = "guide", Kind = HandbookKind.Guide },
            Page("dup", "Iron dup", order: 4) with { IsDuplicate = true },
        });
        var query = new HandbookQuery { Text = "iron", ItemCategory = "tools" };
        List<HandbookTierGroup> groups = index.SearchTiers(query, HandbookSearchScope.All);
        Assert.Equal(new[] { HandbookTier.Components, HandbookTier.Body }, groups.Select(g => g.Tier));
        Assert.Equal(new[] { "parts" }, groups[0].Hits.Select(h => h.Key));
        Assert.Equal(new[] { "body" }, groups[1].Hits.Select(h => h.Key));

        List<HandbookTierGroup> all = index.SearchTiers(new HandbookQuery { Text = "iron", IncludeDuplicates = true }, HandbookSearchScope.All);
        Assert.Equal(HandbookTier.Title, all[0].Tier);
        Assert.Equal(new[] { "dup", "title" }, all[0].Hits.Select(h => h.Key)); // shorter title first

        Assert.Throws<ArgumentNullException>(() => index.SearchTiers(null!, HandbookSearchScope.All));
        Assert.Throws<ArgumentNullException>(() => index.PatchComponents(null!));
    }

    [Fact]
    public void AfterDisposeSearchTiersIsEmptyAndPatchThrows()
    {
        var index = new HandbookIndex();
        index.Upsert(new[] { Page("a", "Iron ingot", components: "iron") });
        index.Dispose();
        Assert.Empty(index.SearchTiers(new HandbookQuery { Text = "iron" }, HandbookSearchScope.All));
        Assert.Empty(index.SearchTiers(new HandbookQuery { Text = "iron" }, HandbookSearchScope.All, forceLinear: true));
        Assert.Empty(index.SearchTiers(new HandbookQuery(), HandbookSearchScope.All));
        Assert.Throws<ObjectDisposedException>(() => index.PatchComponents(_ => "x"));
    }
}
