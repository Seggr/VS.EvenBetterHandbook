using System;
using System.Collections.Generic;
using System.Linq;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookModCategories"/>: the <c>"mod:" + modid</c> category codes, the vanilla domains, which pages a mod category keeps
/// (every page kind of that domain), the mods that have pages, the sorted category list and the domain of a page code.
/// </summary>
public sealed class HandbookModCategoriesTests
{
    private static HandbookEntry Entry(string key, string domain, bool itemPage = false, bool duplicate = false) => new()
    {
        Key = key,
        Title = key,
        CategoryCode = itemPage ? "stack" : "guide",
        Kind = itemPage ? HandbookKind.Stack : HandbookKind.Guide,
        CreativeTabs = itemPage ? new[] { "tools" } : Array.Empty<string>(),
        IsItemPage = itemPage,
        IsDuplicate = duplicate,
        Domain = domain,
    };

    [Fact]
    public void Constants()
    {
        Assert.Equal("mod:", HandbookModCategories.Prefix);
        Assert.Equal("evenbetterhandbook:category-mod", HandbookModCategories.LabelLangKey);
        Assert.Equal("game", HandbookModCategories.DefaultDomain);
        Assert.Equal(new[] { "game", "survival", "creative", "essentials" }, HandbookModCategories.VanillaDomains);
    }

    [Fact]
    public void CodeIsThePrefixAndTheModId()
    {
        Assert.Equal("mod:mymod", HandbookModCategories.Code("mymod"));
        Assert.True(HandbookModCategories.TryParse(HandbookModCategories.Code("MyMod"), out string id));
        Assert.Equal("MyMod", id);
        Assert.Throws<ArgumentNullException>(() => HandbookModCategories.Code(null!));
    }

    // ---- TryParse / IsModCategory ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("mod:foo", "foo")]
    [InlineData("mod:Foo.Bar_2", "Foo.Bar_2")]
    [InlineData("mod:foo:bar", "foo:bar")]
    public void TryParseAModCode(string code, string expected)
    {
        Assert.True(HandbookModCategories.TryParse(code, out string modId));
        Assert.Equal(expected, modId);
        Assert.True(HandbookModCategories.IsModCategory(code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mod:")]
    [InlineData("mod: ")]
    [InlineData("mod:\t")]
    [InlineData("MOD:foo")] // the prefix is ordinal
    [InlineData("Mod:foo")]
    [InlineData(" mod:foo")]
    [InlineData("mod")]
    [InlineData("tools")] // item category codes
    [InlineData("general")]
    [InlineData("mod-extra")]
    public void NotAModCode(string? code)
    {
        Assert.False(HandbookModCategories.TryParse(code, out string modId));
        Assert.Equal("", modId);
        Assert.False(HandbookModCategories.IsModCategory(code));
    }

    // ---- IsVanillaDomain ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("game", true)]
    [InlineData("survival", true)]
    [InlineData("creative", true)]
    [InlineData("essentials", true)]
    [InlineData("Game", true)] // ignoring case
    [InlineData("SURVIVAL", true)]
    [InlineData("eSSentials", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData(" ", false)]
    [InlineData("game ", false)]
    [InlineData("games", false)]
    [InlineData("mymod", false)]
    [InlineData("evenbetterhandbook", false)]
    public void IsVanillaDomain(string? domain, bool expected) => Assert.Equal(expected, HandbookModCategories.IsVanillaDomain(domain));

    // ---- Keeps -------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeepsOnlyTheModsDomainIgnoringCase(bool itemPage)
    {
        Assert.True(HandbookModCategories.Keeps(Entry("a", "mymod", itemPage), "mymod"));
        Assert.True(HandbookModCategories.Keeps(Entry("a", "MyMod", itemPage), "mymod"));
        Assert.True(HandbookModCategories.Keeps(Entry("a", "mymod", itemPage), "MYMOD"));
        Assert.False(HandbookModCategories.Keeps(Entry("a", "othermod", itemPage), "mymod"));
        Assert.False(HandbookModCategories.Keeps(Entry("a", "game", itemPage), "mymod"));
        Assert.False(HandbookModCategories.Keeps(Entry("a", "mymod2", itemPage), "mymod"));
        Assert.False(HandbookModCategories.Keeps(Entry("a", "", itemPage), "mymod")); // domain not known
    }

    [Fact]
    public void KeepsWithAnEmptyModIdKeepsNothing()
    {
        Assert.False(HandbookModCategories.Keeps(Entry("a", "", false), ""));
        Assert.False(HandbookModCategories.Keeps(Entry("a", "mymod", true), ""));
    }

    [Fact]
    public void KeepsNullArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookModCategories.Keeps(null!, "mymod"));
        Assert.Throws<ArgumentNullException>(() => HandbookModCategories.Keeps(Entry("a", "mymod"), null!));
    }

    // ---- Domains -----------------------------------------------------------------------------------------------------------------

    private static readonly HandbookEntry?[] DomainEntries =
    {
        Entry("a", "mymod", itemPage: true),
        Entry("b", "game"),
        Entry("c", ""),
        Entry("d", " "),
        Entry("e", "MyMod"), // same mod, other spelling: the first spelling stays
        Entry("f", "dupmod", duplicate: true),
        Entry("g", "Survival", itemPage: true),
        null,
        Entry("h", "third"),
        Entry("i", "gone", itemPage: true),
        Entry("j", "other"),
        Entry("k", "creative"),
        Entry("l", "essentials"),
        Entry("m", "third"),
    };

    [Fact]
    public void DomainsAreDistinctFirstSeenAndSkipDuplicatesBlankAndVanilla()
        => Assert.Equal(new[] { "mymod", "third", "gone", "other" }, HandbookModCategories.Domains(DomainEntries!));

    [Fact]
    public void DomainsExistsFilterLimitsToPagesThatExist()
    {
        var asked = new List<string>();
        List<string> domains = HandbookModCategories.Domains(DomainEntries!, key => { asked.Add(key); return key != "i"; });
        Assert.Equal(new[] { "mymod", "third", "other" }, domains);
        // Only non-duplicate pages of a non-blank, non-vanilla domain are looked up.
        Assert.Equal(new[] { "a", "e", "h", "i", "j", "m" }, asked);
    }

    [Fact]
    public void DomainsDedupeIgnoringCaseKeepsTheFirstSpelling()
    {
        Assert.Equal(new[] { "MyMod", "x" },
            HandbookModCategories.Domains(new[] { Entry("a", "MyMod"), Entry("b", "x"), Entry("c", "mymod"), Entry("d", "MYMOD") }));
        // A page that does not exist does not claim the spelling.
        Assert.Equal(new[] { "mymod" },
            HandbookModCategories.Domains(new[] { Entry("a", "MyMod"), Entry("b", "mymod") }, key => key != "a"));
    }

    [Fact]
    public void DomainsOfNothing()
    {
        Assert.Empty(HandbookModCategories.Domains(Array.Empty<HandbookEntry>()));
        Assert.Empty(HandbookModCategories.Domains(new[] { Entry("a", "game"), Entry("b", ""), Entry("c", "x", duplicate: true) }));
        Assert.Throws<ArgumentNullException>(() => HandbookModCategories.Domains(null!));
    }

    // ---- Sorted ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SortedByNameWithIdFallbackAndModCodes()
    {
        var names = new Dictionary<string, string?> { ["b"] = "Beta", ["a"] = "Alpha", ["c"] = null, ["d"] = " ", ["e"] = "Echo" };
        List<(string Code, string Label)> sorted = HandbookModCategories.Sorted(
            new[] { "b", "a", "game", null, "", " ", "A", "c", "Survival", "d", "creative", "essentials", "e", "b" },
            id => names[id], name => name == "Echo" ? "" : "Mod: " + name, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new[]
        {
            ("mod:a", "Mod: Alpha"), ("mod:b", "Mod: Beta"), ("mod:c", "Mod: c"), ("mod:d", "Mod: d"), ("mod:e", "Echo"),
        }, sorted);
    }

    [Fact]
    public void SortedDropsDuplicateIdsIgnoringCaseKeepingTheFirst()
    {
        var asked = new List<string>();
        List<(string Code, string Label)> sorted = HandbookModCategories.Sorted(
            new[] { "MyMod", "mymod", "MYMOD", "x" }, id => { asked.Add(id); return id; }, name => name, StringComparer.Ordinal);
        Assert.Equal(new[] { ("mod:MyMod", "MyMod"), ("mod:x", "x") }, sorted);
        Assert.Equal(new[] { "MyMod", "x" }, asked.OrderBy(a => a, StringComparer.Ordinal));
    }

    [Fact]
    public void SortedByNameThenIdOrdinal()
    {
        var names = new Dictionary<string, string> { ["zzz"] = "Alpha", ["aaa"] = "Zed", ["mm"] = "Same", ["bb"] = "Same", ["Cc"] = "Same" };
        List<(string Code, string Label)> sorted = HandbookModCategories.Sorted(names.Keys, id => names[id], name => name, StringComparer.Ordinal);
        // The name decides first (zzz "Alpha" before aaa "Zed"); the three "Same" by id ordinal: "Cc" < "bb" < "mm".
        Assert.Equal(new[] { "mod:zzz", "mod:Cc", "mod:bb", "mod:mm", "mod:aaa" }, sorted.Select(m => m.Code));
    }

    [Fact]
    public void SortedDefaultComparerIgnoresCase()
    {
        var names = new Dictionary<string, string> { ["x"] = "cherry", ["y"] = "Banana", ["z"] = "apple" };
        Assert.Equal(new[] { "apple", "Banana", "cherry" }, HandbookModCategories.Sorted(names.Keys, id => names[id], n => n).Select(m => m.Label));
    }

    [Fact]
    public void SortedNullArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => HandbookModCategories.Sorted(null!, id => id, n => n));
        Assert.Throws<ArgumentNullException>(() => HandbookModCategories.Sorted(new[] { "a" }, null!, n => n));
        Assert.Throws<ArgumentNullException>(() => HandbookModCategories.Sorted(new[] { "a" }, id => id, null!));
        Assert.Empty(HandbookModCategories.Sorted(Array.Empty<string>(), id => id, n => n));
        Assert.Empty(HandbookModCategories.Sorted(new[] { "game", "Survival", "", null }, id => id, n => n));
    }

    [Fact]
    public void SortedCodesAreModCategories()
    {
        foreach ((string code, _) in HandbookModCategories.Sorted(new[] { "a", "b.c", "d_e" }, id => id, n => n))
        {
            Assert.True(HandbookModCategories.IsModCategory(code));
        }
    }

    // ---- DomainFromPageCode ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("item-mymod:x", "mymod")]
    [InlineData("block-mymod:some/path-with-dashes", "mymod")]
    [InlineData("mymod:x", "mymod")]
    [InlineData("block-game:x", "game")]
    [InlineData("item-game:knife-generic-copper", "game")]
    [InlineData("MyMod:x", "mymod")] // lower-cased
    [InlineData("item-MyMod:X", "mymod")]
    [InlineData("craftinggrid-my_mod.v2:x", "my_mod.v2")]
    [InlineData("a-b-c:x", "c")] // after the last '-'
    [InlineData("mymod:x:y", "mymod")] // before the first ':'
    [InlineData("item- mymod :x", "mymod")] // trimmed
    public void DomainFromPageCode(string code, string expected) => Assert.Equal(expected, HandbookModCategories.DomainFromPageCode(code));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nocolon")] // no ':'
    [InlineData("item-mymod")]
    [InlineData(":x")] // leading ':'
    [InlineData("item-:x")] // blank domain
    [InlineData("item- :x")]
    [InlineData("my mod:x")] // invalid characters
    [InlineData("my/mod:x")]
    [InlineData("item-my+mod:x")]
    [InlineData("my@mod:x")]
    public void DomainFromPageCodeIsNull(string? code) => Assert.Null(HandbookModCategories.DomainFromPageCode(code));
}
