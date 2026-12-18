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
    [InlineData("a-b-c:x", "b-c")] // only the leading type token is dropped
    [InlineData("item-my-mod:x", "my-mod")] // a dashed domain after the type token
    [InlineData("my-mod:x", "mod")] // a dashed domain without a type token needs the known domains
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
    [InlineData("item--x:y")] // "-x": '-' first
    [InlineData("item-mod-:x")] // "mod-": '-' last
    public void DomainFromPageCodeIsNull(string? code) => Assert.Null(HandbookModCategories.DomainFromPageCode(code));

    // ---- DomainFromPageCode with the known domains -------------------------------------------------------------------------------

    /// <summary>A predicate that knows <paramref name="known"/> exactly (ordinal, so it also checks the asked spelling) and records what it is asked.</summary>
    private static Func<string, bool> Known(List<string> asked, params string[] known)
        => candidate => { asked.Add(candidate); return Array.IndexOf(known, candidate) >= 0; };

    [Theory]
    [InlineData("item-my-mod:x", "my-mod", "my-mod")]
    [InlineData("my-mod:x", "my-mod", "my-mod")] // a dashed domain without a type token
    [InlineData("item-mymod:x", "mymod", "mymod")]
    [InlineData("block-my-mod:some/path-with-dashes", "my-mod", "my-mod")]
    [InlineData("item-a-b-c:x", "c", "c")] // the only known candidate
    [InlineData("game:x", "game", "game")]
    public void DomainFromPageCodeFindsAKnownDomain(string code, string known, string expected)
        => Assert.Equal(expected, HandbookModCategories.DomainFromPageCode(code, Known(new List<string>(), known)));

    [Fact]
    public void DomainFromPageCodeTheLongestKnownDomainWins()
    {
        var asked = new List<string>();
        Assert.Equal("my-mod", HandbookModCategories.DomainFromPageCode("item-my-mod:x", Known(asked, "mod", "my-mod")));
        // Tried from the whole head, left to right; stops at the first (longest) known one.
        Assert.Equal(new[] { "item-my-mod", "my-mod" }, asked);

        Assert.Equal("mod", HandbookModCategories.DomainFromPageCode("item-my-mod:x", Known(new List<string>(), "mod")));
        Assert.Equal("item-my-mod", HandbookModCategories.DomainFromPageCode("item-my-mod:x", _ => true));
    }

    [Fact]
    public void DomainFromPageCodeAsksLowerCasedTrimmedCandidates()
    {
        var asked = new List<string>();
        Assert.Equal("mymod", HandbookModCategories.DomainFromPageCode("ITEM-MyMod:x", Known(asked, "mymod")));
        Assert.Equal(new[] { "item-mymod", "mymod" }, asked);

        asked.Clear();
        // "item- mymod" (the whole head) has a space: skipped; " mymod" after the '-' is trimmed.
        Assert.Equal("mymod", HandbookModCategories.DomainFromPageCode(" ITEM- MyMod :x", Known(asked, "mymod")));
        Assert.Equal(new[] { "mymod" }, asked);
    }

    [Theory]
    [InlineData("item-other:x", "other")]
    [InlineData("item-my-mod:x", "my-mod")] // rule 2: after the first '-'
    [InlineData("other:x", "other")]
    [InlineData("my-mod:x", "mod")]
    public void DomainFromPageCodeUnknownFallsBackToTheTypeTokenRule(string code, string expected)
    {
        var asked = new List<string>();
        Assert.Equal(expected, HandbookModCategories.DomainFromPageCode(code, Known(asked, "mymod")));
        Assert.NotEmpty(asked);
        Assert.Equal(HandbookModCategories.DomainFromPageCode(code), HandbookModCategories.DomainFromPageCode(code, Known(new List<string>(), "mymod")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nocolon")]
    [InlineData("item-mymod:x")]
    [InlineData("item-my-mod:x")]
    [InlineData("my-mod:x")]
    [InlineData("a-b-c:x")]
    [InlineData("ITEM-MyMod:x")]
    [InlineData("item--x:y")]
    [InlineData("item-mod-:x")]
    [InlineData("my mod:x")]
    [InlineData(":x")]
    public void DomainFromPageCodeNullPredicateIsTheOneArgumentOverload(string? code)
        => Assert.Equal(HandbookModCategories.DomainFromPageCode(code), HandbookModCategories.DomainFromPageCode(code, null));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nocolon")]
    [InlineData("item-mymod")]
    [InlineData(":x")]
    [InlineData(" :x")] // blank head
    public void DomainFromPageCodeWithoutAHeadIsNullAndAsksNothing(string? code)
    {
        var asked = new List<string>();
        Assert.Null(HandbookModCategories.DomainFromPageCode(code, Known(asked, "mymod", "item-mymod", "nocolon")));
        Assert.Empty(asked);
    }

    [Fact]
    public void DomainFromPageCodeSkipsInvalidCandidatesWithoutAskingThem()
    {
        var asked = new List<string>();
        // "item-my+x-mymod" and "my+x-mymod" have a '+': never asked.
        Assert.Equal("mymod", HandbookModCategories.DomainFromPageCode("item-my+x-mymod:x", Known(asked, "mymod")));
        Assert.Equal(new[] { "mymod" }, asked);

        asked.Clear();
        // "-mymod" starts with '-': skipped; nothing known, so rule 2 gives "-mymod", which is no domain either.
        Assert.Null(HandbookModCategories.DomainFromPageCode("item--mymod:x", Known(asked, "other")));
        Assert.Equal(new[] { "item--mymod", "mymod" }, asked);

        asked.Clear();
        // A space is no separator: "my mod" is the only candidate, invalid, so it is never asked even though the predicate knows it.
        Assert.Null(HandbookModCategories.DomainFromPageCode("my mod:x", Known(asked, "my mod", "mod")));
        Assert.Empty(asked);
    }

    // ---- ResolveDomain -----------------------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Installed = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "survival", "creative", "essentials", "combatoverhaulfork", "overhaulliblegacycompat", "mymod",
    };

    private static bool IsInstalled(string domain) => Installed.Contains(domain);

    private const string Library = "overhaulliblegacycompat";

    private static string Resolve(HandbookPageDomainFacts page) => HandbookModCategories.ResolveDomain(page, IsInstalled);

    [Fact]
    public void ResolveItemPageSubclassWithAStackKeepsTheStacksDomain()
        => Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(IsItemStackPage: true, StackDomain: "mymod", AssemblyModId: Library,
            PageCode: "item-combatoverhaulfork:x")));

    [Fact]
    public void ResolveItemPageSubclassWithoutAStackIsTheAssemblysMod()
    {
        Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(IsItemStackPage: true, AssemblyModId: Library)));
        // An item stack page does not look at its page code for the assembly rule.
        Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(IsItemStackPage: true, AssemblyModId: Library,
            PageCode: "item-combatoverhaulfork:sword-iron")));
    }

    [Fact]
    public void ResolveForeignPageTypeCreditsTheInstalledModItsPageCodeNames()
    {
        Assert.Equal("combatoverhaulfork", Resolve(new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: "item-combatoverhaulfork:sword-iron")));
        Assert.Equal("combatoverhaulfork", Resolve(new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: "ITEM-CombatOverhaulFork:Sword")));
        Assert.Equal("combatoverhaulfork", Resolve(new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: "combatoverhaulfork:x")));
    }

    [Theory]
    [InlineData("item-game:x")]
    [InlineData("game:x")]
    [InlineData("block-survival:x")]
    [InlineData("survival:x")]
    [InlineData("creative:x")]
    [InlineData("item-essentials:x")]
    public void ResolveForeignPageTypeWithAVanillaPageCodeIsTheAssemblysMod(string pageCode)
        => Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: pageCode)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nocolon")]
    [InlineData(":x")]
    public void ResolveForeignPageTypeWithoutAPageCodeDomainIsTheAssemblysMod(string? pageCode)
        => Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: pageCode)));

    [Theory]
    [InlineData("item-othermod:x")]
    [InlineData("othermod:x")]
    [InlineData("item-my-mod:x")] // "my-mod" and "mod" not installed
    public void ResolveForeignPageTypeWithAnUninstalledPageCodeDomainIsTheAssemblysMod(string pageCode)
        => Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: pageCode)));

    [Fact]
    public void ResolveForeignPageTypeWithoutThePredicateIsTheAssemblysMod()
    {
        Assert.Equal(Library, HandbookModCategories.ResolveDomain(
            new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: "item-combatoverhaulfork:sword-iron"), null));
        Assert.Equal(Library, HandbookModCategories.ResolveDomain(
            new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: "mymod:x"), null));
    }

    [Fact]
    public void ResolveForeignPageTypeNeverUsesTheStackDomain()
    {
        Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(StackDomain: "mymod", AssemblyModId: Library)));
        Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(StackDomain: "mymod", AssemblyModId: Library, PageCode: "item-game:x")));
        Assert.Equal("combatoverhaulfork", Resolve(new HandbookPageDomainFacts(StackDomain: "mymod", AssemblyModId: Library,
            PageCode: "item-combatoverhaulfork:x")));
        // Neither the asset domain nor a meal recipe code beats the assembly rule.
        Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(AssemblyModId: Library, AssetDomain: "mymod", IsMealPage: true,
            MealRecipeCode: "mymod:soup", MealCooksIntoDomain: "mymod")));
    }

    [Fact]
    public void ResolveForeignPageTypeWhosePageCodeNamesItsOwnMod()
    {
        Assert.Equal(Library, Resolve(new HandbookPageDomainFacts(AssemblyModId: Library, PageCode: "item-overhaulliblegacycompat:x")));
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(AssemblyModId: "mymod", PageCode: "mymod:x")));
    }

    [Fact]
    public void ResolveAssetDomainBeatsThePageCode()
    {
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(AssetDomain: "mymod", PageCode: "item-game:x")));
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(AssetDomain: "mymod", PageCode: "item-combatoverhaulfork:x")));
    }

    [Fact]
    public void ResolveMealPages()
    {
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(IsMealPage: true, MealRecipeCode: "mymod:soup")));
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(IsMealPage: true, MealRecipeCode: "mymod:soup", MealCooksIntoDomain: "other")));
        // A recipe code without a domain: the CooksInto stack's domain.
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(IsMealPage: true, MealRecipeCode: "soup", MealCooksIntoDomain: "mymod")));
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(IsMealPage: true, MealCooksIntoDomain: "mymod")));
        // Neither: the default domain (the page code is not used for a meal page).
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(IsMealPage: true)));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(IsMealPage: true, MealRecipeCode: "soup", MealCooksIntoDomain: "")));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(IsMealPage: true, PageCode: "item-mymod:x")));
        // The asset domain comes first.
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(IsMealPage: true, AssetDomain: "mymod", MealRecipeCode: "game:soup",
            MealCooksIntoDomain: "other")));
    }

    [Fact]
    public void ResolveCommandPageIsTheDefaultDomain()
    {
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(IsCommandPage: true, PageCode: "mymod:cmd")));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(IsCommandPage: true)));
    }

    [Fact]
    public void ResolvePlainPageUsesItsPageCode()
    {
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(PageCode: "item-mymod:thing")));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(PageCode: "item-game:thing")));
        Assert.Equal("other", Resolve(new HandbookPageDomainFacts(PageCode: "item-other:thing"))); // not installed: rule 2
        Assert.Equal("mymod", HandbookModCategories.ResolveDomain(new HandbookPageDomainFacts(PageCode: "item-mymod:thing"), null));
    }

    [Fact]
    public void ResolveDefaultFactsIsTheDefaultDomain()
    {
        Assert.Equal("game", Resolve(default));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts()));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(PageCode: "nocolon")));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(PageCode: "item-:x")));
        Assert.Equal("game", HandbookModCategories.ResolveDomain(default, null));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(null, "")]
    [InlineData("", "")]
    public void ResolveBlankStackDomainAndAssemblyModIdAreAbsent(string? stackDomain, string? assemblyModId)
    {
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(IsItemStackPage: true, StackDomain: stackDomain, AssemblyModId: assemblyModId,
            PageCode: "item-mymod:x")));
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(StackDomain: stackDomain, AssemblyModId: assemblyModId, AssetDomain: "mymod",
            PageCode: "item-game:x")));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(IsItemStackPage: true, StackDomain: stackDomain, AssemblyModId: assemblyModId)));
    }

    [Fact]
    public void ResolveBlankAssemblyModIdWithAStack()
    {
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(IsItemStackPage: true, StackDomain: "mymod", AssemblyModId: "")));
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(StackDomain: "mymod", AssemblyModId: "", PageCode: "item-other:x")));
    }

    [Fact]
    public void ResolveBlankAssetAndMealDomainsAreAbsent()
    {
        Assert.Equal("mymod", Resolve(new HandbookPageDomainFacts(AssetDomain: "", PageCode: "item-mymod:x")));
        Assert.Equal("game", Resolve(new HandbookPageDomainFacts(IsMealPage: true, MealRecipeCode: "", MealCooksIntoDomain: "")));
    }
}
