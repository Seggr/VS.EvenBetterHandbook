using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// <see cref="HandbookComponentIndex"/> (recipe components in both directions, de-duplication, the per-direction cap, the searchable text,
/// freezing) and <see cref="HandbookPrefixIndex{T}"/> (prefix lookup, literal prefix of a wildcard code).
/// </summary>
public sealed class HandbookComponentIndexTests
{
    private static (IEnumerable<string?> Pages, string? Name) I(string? name, params string?[] pages) => (pages, name);

    // ---- AddRecipe ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AddRecipeLinksBothDirections()
    {
        var index = new HandbookComponentIndex();
        index.AddRecipe(new[] { "item-pickaxe-iron" }, "Iron pickaxe",
            new[] { I("Iron pickaxe head", "item-pickaxehead-iron"), I("Stick", "item-stick") });

        Assert.Equal(new[] { "Iron pickaxe head", "Stick" }, index.MadeFrom("item-pickaxe-iron"));
        Assert.Empty(index.UsedIn("item-pickaxe-iron"));
        Assert.Equal(new[] { "Iron pickaxe" }, index.UsedIn("item-pickaxehead-iron"));
        Assert.Equal(new[] { "Iron pickaxe" }, index.UsedIn("item-stick"));
        Assert.Empty(index.MadeFrom("item-stick"));
        Assert.Equal(3, index.PageCount);
    }

    [Fact]
    public void AddRecipeWithSeveralOutputPagesAndIngredientPages()
    {
        var index = new HandbookComponentIndex();
        // Two output pages (one repeated, plus null / empty that are skipped); an ingredient matching several pages (a wildcard).
        index.AddRecipe(new[] { "plank-oak", null, "plank-oak", "", "plank-oak-alt" }, "Oak planks",
            new[] { I("Oak log", "log-oak-ud", "log-oak-ns", null, "") });

        Assert.Equal(new[] { "Oak log" }, index.MadeFrom("plank-oak"));
        Assert.Equal(new[] { "Oak log" }, index.MadeFrom("plank-oak-alt"));
        Assert.Equal(new[] { "Oak planks" }, index.UsedIn("log-oak-ud"));
        Assert.Equal(new[] { "Oak planks" }, index.UsedIn("log-oak-ns"));
        Assert.Equal(4, index.PageCount);
    }

    [Fact]
    public void AddRecipeDeduplicatesPerPageAndDirectionOrdinal()
    {
        var index = new HandbookComponentIndex();
        for (int i = 0; i < 3; i++)
        {
            index.AddRecipe(new[] { "out" }, "Output", new[] { I("Stick", "stick"), I("Stick", "stick"), I("stick", "stick2") });
        }
        // "Stick" once, "stick" (other case) kept separately.
        Assert.Equal(new[] { "Stick", "stick" }, index.MadeFrom("out"));
        Assert.Equal(new[] { "Output" }, index.UsedIn("stick"));
        Assert.Equal(new[] { "Output" }, index.UsedIn("stick2"));

        // The same name in the other direction is a different list.
        index.AddUsedIn("out", "Stick");
        Assert.Equal(new[] { "Stick" }, index.UsedIn("out"));
        Assert.Equal(new[] { "Stick", "stick" }, index.MadeFrom("out"));
    }

    [Fact]
    public void NamesKeepFirstSeenOrder()
    {
        var index = new HandbookComponentIndex();
        index.AddMadeFrom("p", "zeta");
        index.AddMadeFrom("p", "alpha");
        index.AddMadeFrom("p", "zeta");
        index.AddMadeFrom("p", "mid");
        Assert.Equal(new[] { "zeta", "alpha", "mid" }, index.MadeFrom("p"));
    }

    [Fact]
    public void EachDirectionIsCappedOnItsOwn()
    {
        Assert.Equal(1000, HandbookComponentIndex.MaxNamesPerDirection);
        var index = new HandbookComponentIndex();
        for (int i = 0; i < HandbookComponentIndex.MaxNamesPerDirection + 50; i++)
        {
            index.AddUsedIn("chisel", "Use " + i);
        }
        Assert.Equal(HandbookComponentIndex.MaxNamesPerDirection, index.UsedIn("chisel").Count);
        Assert.Equal("Use 0", index.UsedIn("chisel")[0]);
        Assert.Equal("Use 999", index.UsedIn("chisel")[^1]);
        Assert.DoesNotContain("Use 1000", index.UsedIn("chisel"));

        // The full "used in" list does not stop "made from" names, nor other pages.
        index.AddMadeFrom("chisel", "Iron chisel head");
        index.AddUsedIn("other", "Use 1000");
        Assert.Equal(new[] { "Iron chisel head" }, index.MadeFrom("chisel"));
        Assert.Equal(new[] { "Use 1000" }, index.UsedIn("other"));
        // The text holds every kept name, made from first.
        string[] lines = index.Text("chisel").Split('\n');
        Assert.Equal(1 + HandbookComponentIndex.MaxNamesPerDirection, lines.Length);
        Assert.Equal("Iron chisel head", lines[0]);
    }

    [Fact]
    public void NullOrEmptyPagesAndNamesAreSkipped()
    {
        var index = new HandbookComponentIndex();
        index.AddMadeFrom(null, "Stick");
        index.AddMadeFrom("", "Stick");
        index.AddMadeFrom("p", null);
        index.AddMadeFrom("p", "");
        index.AddMadeFrom("p", "   ");
        index.AddUsedIn(null, "Stick");
        index.AddUsedIn("q", null);
        index.AddUsedIn("q", "\t");
        Assert.Equal(0, index.PageCount);
        Assert.Empty(index.MadeFrom("p"));
        Assert.Empty(index.UsedIn("q"));
        Assert.Empty(index.MadeFrom(null!));
        Assert.Empty(index.UsedIn(null!));
        Assert.Equal("", index.Text("p"));
    }

    [Fact]
    public void AddRecipeWithUnnamedParts()
    {
        var index = new HandbookComponentIndex();
        // An ingredient without a name still links its pages to the output; an output without a name still gets its ingredients.
        index.AddRecipe(new[] { "out" }, "Output", new[] { I(null, "unnamed-part"), I("Named", "named-part") });
        index.AddRecipe(new[] { "nameless-out" }, null, new[] { I("Glue", "glue") });
        index.AddRecipe(new[] { "out2" }, "Output 2", new (IEnumerable<string?> Pages, string? Name)[] { (null!, "No pages") });

        Assert.Equal(new[] { "Named" }, index.MadeFrom("out"));
        Assert.Equal(new[] { "Output" }, index.UsedIn("unnamed-part"));
        Assert.Equal(new[] { "Output" }, index.UsedIn("named-part"));
        Assert.Equal(new[] { "Glue" }, index.MadeFrom("nameless-out"));
        Assert.Empty(index.UsedIn("glue"));
        Assert.Equal(new[] { "No pages" }, index.MadeFrom("out2"));
    }

    [Fact]
    public void AddRecipeWithoutIngredientsOrOutputs()
    {
        var index = new HandbookComponentIndex();
        index.AddRecipe(new[] { "out" }, "Output", Array.Empty<(IEnumerable<string?>, string?)>());
        index.AddRecipe(Array.Empty<string?>(), "Output", new[] { I("Stick", "stick") });
        Assert.Empty(index.MadeFrom("out"));
        Assert.Equal(new[] { "Output" }, index.UsedIn("stick")); // the ingredient side does not need an output page
        Assert.Equal(1, index.PageCount);

        Assert.Throws<ArgumentNullException>(() => index.AddRecipe(null!, "x", Array.Empty<(IEnumerable<string?>, string?)>()));
        Assert.Throws<ArgumentNullException>(() => index.AddRecipe(new[] { "a" }, "x", null!));
    }

    // ---- Text --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TextIsMadeFromThenUsedInOnePerLineSearchFriendly()
    {
        var index = new HandbookComponentIndex();
        index.AddUsedIn("p", "Épée (bronze)");
        index.AddMadeFrom("p", "Café «crème»");
        index.AddMadeFrom("p", "Stick");
        index.AddUsedIn("p", "Naïve \"thing\"");

        Assert.Equal("Cafe  creme \nStick\nEpee  bronze \nNaive  thing ", index.Text("p"));
        foreach (string line in index.Text("p").Split('\n'))
        {
            Assert.Equal(HandbookSearchText.ToSearchFriendly(line), line);
        }
        // The raw names stay as given.
        Assert.Equal(new[] { "Café «crème»", "Stick" }, index.MadeFrom("p"));
    }

    [Fact]
    public void TextOfUnknownNullOrEmptyPageIsEmpty()
    {
        var index = new HandbookComponentIndex();
        index.AddMadeFrom("p", "Stick");
        Assert.Equal("", index.Text("unknown"));
        Assert.Equal("", index.Text(null));
        Assert.Equal("", index.Text(""));
        Assert.Equal("Stick", index.Text("p")); // no trailing newline
    }

    [Fact]
    public void TextIsSearchableWithVanillasRanking()
    {
        var index = new HandbookComponentIndex();
        index.AddRecipe(new[] { "pickaxe" }, "Iron pickaxe", new[] { I("Iron pickaxe head", "head"), I("Stick", "stick") });
        var entry = new HandbookEntry { Key = "stick", Title = "Stick", Components = index.Text("stick") };
        Assert.Equal(1, new HandbookRanking("pickaxe").ComponentMatches(entry));
        Assert.Equal(0, new HandbookRanking("pickaxe").Match(entry).TitleMatches);
    }

    // ---- Freeze ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void FreezePrecomputesTheSameTexts()
    {
        var index = new HandbookComponentIndex();
        index.AddRecipe(new[] { "pickaxe" }, "Iron pickaxe", new[] { I("Iron pickaxe head", "head"), I("Stick", "stick") });
        index.AddUsedIn("pickaxe", "Tool rack");
        string[] pages = { "pickaxe", "head", "stick", "unknown" };
        string[] before = pages.Select(index.Text).ToArray();

        Assert.False(index.IsFrozen);
        Assert.Same(index, index.Freeze());
        Assert.True(index.IsFrozen);
        Assert.Equal(before, pages.Select(index.Text).ToArray());
        Assert.Equal("Iron pickaxe head\nStick\nTool rack", index.Text("pickaxe"));
        Assert.Equal("", index.Text(null));
        Assert.Equal(3, index.PageCount);
        Assert.Equal(new[] { "Iron pickaxe head", "Stick" }, index.MadeFrom("pickaxe"));

        Assert.Same(index, index.Freeze()); // idempotent
        Assert.Equal(before, pages.Select(index.Text).ToArray());
    }

    [Fact]
    public void AddingAfterFreezeThrows()
    {
        var index = new HandbookComponentIndex();
        index.AddMadeFrom("p", "Stick");
        index.Freeze();
        Assert.Throws<InvalidOperationException>(() => index.AddMadeFrom("p", "Other"));
        Assert.Throws<InvalidOperationException>(() => index.AddUsedIn("p", "Other"));
        Assert.Throws<InvalidOperationException>(() => index.AddMadeFrom(null, null)); // even what would be skipped
        Assert.Throws<InvalidOperationException>(() => index.AddRecipe(new[] { "p" }, "Out", new[] { I("Glue", "glue") }));
        Assert.Equal("Stick", index.Text("p"));
        Assert.Equal(new[] { "Stick" }, index.MadeFrom("p"));
    }

    [Fact]
    public void FrozenIndexReadsFromManyThreads()
    {
        var index = new HandbookComponentIndex();
        for (int i = 0; i < 500; i++)
        {
            index.AddRecipe(new[] { "out" + i }, "Out " + i, new[] { I("Part " + i, "part" + (i % 7)) });
        }
        index.Freeze();
        Parallel.For(0, 2000, i =>
        {
            int n = i % 500;
            Assert.Equal("Part " + n, index.Text("out" + n));
            Assert.StartsWith("Out ", index.Text("part" + (n % 7)));
        });
    }

    // ---- HandbookPrefixIndex -----------------------------------------------------------------------------------------------------

    private static HandbookPrefixIndex<int> Prefixes() => new(new (string, int)[]
    {
        ("plank-oak", 1), ("plank-birch", 2), ("log-oak", 3), ("plank-oak", 4), (null!, 5), ("plank", 6), ("Plank-pine", 7),
    });

    [Fact]
    public void PrefixIndexSkipsNullKeys()
    {
        Assert.Equal(6, Prefixes().Count);
        Assert.Equal(0, new HandbookPrefixIndex<int>(Array.Empty<(string, int)>()).Count);
        Assert.Throws<ArgumentNullException>(() => new HandbookPrefixIndex<int>(null!));
    }

    [Fact]
    public void WithPrefixReturnsMatchingValuesInKeyOrderStableForEqualKeys()
    {
        HandbookPrefixIndex<int> index = Prefixes();
        Assert.Equal(new[] { 2, 1, 4 }, index.WithPrefix("plank-"));
        Assert.Equal(new[] { 6, 2, 1, 4 }, index.WithPrefix("plank"));
        Assert.Equal(new[] { 1, 4 }, index.WithPrefix("plank-oak"));
        Assert.Equal(new[] { 3 }, index.WithPrefix("log"));
        Assert.Equal(new[] { 7 }, index.WithPrefix("Plank")); // ordinal, case-sensitive
    }

    [Fact]
    public void WithEmptyOrNullPrefixReturnsEverythingInKeyOrder()
    {
        HandbookPrefixIndex<int> index = Prefixes();
        // Ordinal: "Plank-pine" < "log-oak" < "plank" < "plank-birch" < "plank-oak" (x2, input order).
        Assert.Equal(new[] { 7, 3, 6, 2, 1, 4 }, index.WithPrefix(""));
        Assert.Equal(new[] { 7, 3, 6, 2, 1, 4 }, index.WithPrefix(null));
        Assert.Empty(new HandbookPrefixIndex<int>(Array.Empty<(string, int)>()).WithPrefix(""));
    }

    [Theory]
    [InlineData("zzz")]
    [InlineData("a")]
    [InlineData("plank-oak-x")]
    [InlineData("plankz")]
    [InlineData("PLANK")]
    public void WithPrefixWithoutAMatchIsEmpty(string prefix) => Assert.Empty(Prefixes().WithPrefix(prefix));

    [Fact]
    public void WithPrefixKeepsInputOrderForManyEqualKeys()
    {
        var items = Enumerable.Range(0, 200).Select(i => (i % 3 == 0 ? "b" : "a", i)).ToArray();
        var index = new HandbookPrefixIndex<int>(items);
        Assert.Equal(items.Where(t => t.Item1 == "a").Select(t => t.i), index.WithPrefix("a"));
        Assert.Equal(items.Where(t => t.Item1 == "b").Select(t => t.i), index.WithPrefix("b"));
    }

    [Theory]
    [InlineData("plank-*", "plank-")]
    [InlineData("plank-{wood}", "plank-")]
    [InlineData("plank-?", "plank-")]
    [InlineData("ingot-(iron|copper)", "ingot-")]
    [InlineData("a[bc]", "a")]
    [InlineData("a|b", "a")]
    [InlineData("a\\b", "a")]
    [InlineData("a+b", "a")]
    [InlineData("a.b", "a")]
    [InlineData("*-oak", "")]
    [InlineData("@plank-.*", "")]
    [InlineData("@", "")]
    [InlineData("plank-oak", "plank-oak")]
    [InlineData("game:plank-*", "game:plank-")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void LiteralPrefix(string? pattern, string expected)
        => Assert.Equal(expected, HandbookPrefixIndex<int>.LiteralPrefix(pattern));

    [Fact]
    public void LiteralPrefixLookupFindsEveryWildcardMatch()
    {
        string[] codes = { "plank-oak", "plank-birch", "planks-pile", "log-oak", "plank", "plank-oak-aged" };
        var index = new HandbookPrefixIndex<string>(codes.Select(c => (c, c)));
        string prefix = HandbookPrefixIndex<string>.LiteralPrefix("plank-*");
        Assert.Equal(new[] { "plank-birch", "plank-oak", "plank-oak-aged" }, index.WithPrefix(prefix));
    }
}
