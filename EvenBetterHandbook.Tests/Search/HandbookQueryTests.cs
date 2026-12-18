using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookQuery.Matches"/> (category, kinds, creative tab, duplicates) and its agreement with the Lucene-side
/// filter the index applies to candidates: a text every page matches must return exactly the pages <c>Matches</c> accepts.
/// </summary>
public sealed class HandbookQueryTests
{
    private static readonly HandbookEntry[] Entries = BuildEntries();

    private static HandbookEntry[] BuildEntries()
    {
        string?[] categories = { "stack", "guide", "tutorial", "mod-extra", "", null, "Stack" };
        string?[][] tabs =
        {
            Array.Empty<string?>(), new string?[] { "tools" }, new string?[] { "tools", "tools" }, new string?[] { "", "flora" },
            new string?[] { null, "decorative" }, new string?[] { "Tools" },
        };
        var list = new List<HandbookEntry>();
        int i = 0;
        foreach (string? category in categories)
        {
            foreach (string?[] tab in tabs)
            {
                foreach (bool duplicate in new[] { false, true })
                {
                    list.Add(new HandbookEntry
                    {
                        Key = "p" + i.ToString("D3"),
                        Title = "zq page " + i,
                        Body = "zq body",
                        CategoryCode = category,
                        Kind = HandbookKinds.FromCategoryCode(category),
                        CreativeTabs = tab!,
                        IsDuplicate = duplicate,
                        Order = i,
                    });
                    i++;
                }
            }
        }
        return list.ToArray();
    }

    public static IEnumerable<object[]> FilterNames() => Filters().Select(f => new object[] { f.Key });

    private static Dictionary<string, HandbookQuery> Filters() => new()
    {
        ["default"] = new HandbookQuery(),
        ["dups"] = new HandbookQuery { IncludeDuplicates = true },
        ["cat=stack"] = new HandbookQuery { CategoryCode = "stack" },
        ["cat=Stack"] = new HandbookQuery { CategoryCode = "Stack", IncludeDuplicates = true },
        ["cat=empty"] = new HandbookQuery { CategoryCode = "" },
        ["cat=missing"] = new HandbookQuery { CategoryCode = "nope" },
        ["kinds=null"] = new HandbookQuery { IncludeKinds = null },
        ["kinds=empty"] = new HandbookQuery { IncludeKinds = new HashSet<HandbookKind>() },
        ["kinds=other"] = new HandbookQuery { IncludeKinds = new HashSet<HandbookKind> { HandbookKind.Other } },
        ["kinds=tutorial,guide"] = new HandbookQuery { IncludeKinds = new HashSet<HandbookKind> { HandbookKind.Tutorial, HandbookKind.Guide } },
        ["kinds=all"] = new HandbookQuery { IncludeKinds = Enum.GetValues<HandbookKind>().ToHashSet() },
        ["tab=tools"] = new HandbookQuery { CreativeTab = "tools" },
        ["tab=Tools"] = new HandbookQuery { CreativeTab = "Tools" },
        ["tab=empty"] = new HandbookQuery { CreativeTab = "" },
        ["tab=decorative"] = new HandbookQuery { CreativeTab = "decorative", IncludeDuplicates = true },
        ["combo"] = new HandbookQuery
        {
            CategoryCode = "stack", IncludeKinds = new HashSet<HandbookKind> { HandbookKind.Stack }, CreativeTab = "tools", IncludeDuplicates = true,
        },
        ["contradiction"] = new HandbookQuery { CategoryCode = "stack", IncludeKinds = new HashSet<HandbookKind> { HandbookKind.Guide } },
    };

    [Theory]
    [MemberData(nameof(FilterNames))]
    public void LuceneFilteringAgreesWithMatches(string filterName)
    {
        HandbookQuery filter = Filters()[filterName];
        using HandbookIndex index = HandbookCorpus.BuildIndex(Entries, batchSize: 13);
        string[] expected = Entries.Where(filter.Matches).Select(e => e.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();

        HandbookResults lucene = index.Search(filter with { Text = "zq" });
        Assert.Equal(HandbookSearchPath.Lucene, lucene.Path);
        Assert.Equal(expected, lucene.Hits.Select(h => h.Key).OrderBy(k => k, StringComparer.Ordinal));

        HandbookResults browse = index.Browse(filter);
        Assert.Equal(expected, browse.Hits.Select(h => h.Key).OrderBy(k => k, StringComparer.Ordinal));
        HandbookCorpus.AssertSameResults(HandbookLinearSearch.Search(Entries, filter with { Text = "zq" }), lucene, filterName);
    }

    [Fact]
    public void DefaultQueryExcludesOnlyDuplicates()
    {
        var query = new HandbookQuery();
        Assert.True(query.Matches(new HandbookEntry { Key = "a", Title = "t" }));
        Assert.False(query.Matches(new HandbookEntry { Key = "a", Title = "t", IsDuplicate = true }));
        Assert.True(new HandbookQuery { IncludeDuplicates = true }.Matches(new HandbookEntry { Key = "a", Title = "t", IsDuplicate = true }));
        Assert.Equal("", query.Text);
    }

    [Fact]
    public void CategoryIsOrdinalAndCaseSensitive()
    {
        var query = new HandbookQuery { CategoryCode = "stack" };
        Assert.True(query.Matches(new HandbookEntry { Key = "a", Title = "t", CategoryCode = "stack" }));
        Assert.False(query.Matches(new HandbookEntry { Key = "a", Title = "t", CategoryCode = "Stack" }));
        Assert.False(query.Matches(new HandbookEntry { Key = "a", Title = "t", CategoryCode = null }));
        Assert.False(new HandbookQuery { CategoryCode = "" }.Matches(new HandbookEntry { Key = "a", Title = "t", CategoryCode = null }));
    }

    [Fact]
    public void EmptyKindSetMatchesNothingAndNullMatchesEverything()
    {
        var entry = new HandbookEntry { Key = "a", Title = "t", Kind = HandbookKind.Stack };
        Assert.False(new HandbookQuery { IncludeKinds = new HashSet<HandbookKind>() }.Matches(entry));
        Assert.True(new HandbookQuery { IncludeKinds = null }.Matches(entry));
        Assert.True(new HandbookQuery { IncludeKinds = new HashSet<HandbookKind> { HandbookKind.Stack } }.Matches(entry));
    }

    [Fact]
    public void CreativeTabMustBeListedOrdinal()
    {
        var entry = new HandbookEntry { Key = "a", Title = "t", CreativeTabs = new[] { "tools", "flora" } };
        Assert.True(new HandbookQuery { CreativeTab = "flora" }.Matches(entry));
        Assert.False(new HandbookQuery { CreativeTab = "Flora" }.Matches(entry));
        Assert.False(new HandbookQuery { CreativeTab = "" }.Matches(entry));
        Assert.False(new HandbookQuery { CreativeTab = "tools" }.Matches(new HandbookEntry { Key = "b", Title = "t" }));
    }

    [Fact]
    public void MatchesNullThrows()
    {
        Assert.Throws<ArgumentNullException>(() => new HandbookQuery().Matches(null!));
    }

    [Theory]
    [InlineData("tutorial", HandbookKind.Tutorial)]
    [InlineData("guide", HandbookKind.Guide)]
    [InlineData("stack", HandbookKind.Stack)]
    [InlineData("Stack", HandbookKind.Other)]
    [InlineData("", HandbookKind.Other)]
    [InlineData(null, HandbookKind.Other)]
    [InlineData("mod-extra", HandbookKind.Other)]
    public void KindFromCategoryCodeIsOrdinal(string? code, HandbookKind expected)
    {
        Assert.Equal(expected, HandbookKinds.FromCategoryCode(code));
    }

    [Fact]
    public void KeysFilterIsOrdinalAndNullMeansAny()
    {
        var entry = new HandbookEntry { Key = "item-game-ingot-iron", Title = "t" };
        Assert.True(new HandbookQuery { Keys = null }.Matches(entry));
        Assert.True(new HandbookQuery { Keys = new HashSet<string>(StringComparer.Ordinal) { "item-game-ingot-iron", "x" } }.Matches(entry));
        Assert.False(new HandbookQuery { Keys = new HashSet<string>(StringComparer.Ordinal) { "ITEM-game-ingot-iron" } }.Matches(entry));
        Assert.False(new HandbookQuery { Keys = new HashSet<string>(StringComparer.Ordinal) }.Matches(entry));
    }

    [Fact]
    public void KeysFilterCombinesWithTheOtherFilters()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal) { "a", "b" };
        var a = new HandbookEntry { Key = "a", Title = "t", CategoryCode = "guide", Kind = HandbookKind.Guide };
        var b = new HandbookEntry { Key = "b", Title = "t", CategoryCode = "stack", Kind = HandbookKind.Stack, IsDuplicate = true };
        Assert.True(new HandbookQuery { Keys = keys, CategoryCode = "guide" }.Matches(a));
        Assert.False(new HandbookQuery { Keys = keys, CategoryCode = "stack" }.Matches(a));
        Assert.False(new HandbookQuery { Keys = keys }.Matches(b)); // a key does not override the duplicate rule
        Assert.True(new HandbookQuery { Keys = keys, IncludeDuplicates = true }.Matches(b));
    }
}
