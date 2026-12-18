using System.Linq;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookPatchOwners"/> (foreign Harmony owners, foreign pass decision) and <see cref="HandbookOnceLog"/>.</summary>
public sealed class HandbookPatchOwnersTests
{
    private const string Own = "evenbetterhandbook";

    [Fact]
    public void ForeignFiltersOwnIdNullAndEmpty()
    {
        Assert.Equal(new[] { "othermod" }, HandbookPatchOwners.Foreign(new[] { Own, null, "", "othermod", Own }, Own));
        Assert.Empty(HandbookPatchOwners.Foreign(new[] { Own, Own }, Own));
        Assert.Empty(HandbookPatchOwners.Foreign(null, Own));
        Assert.Empty(HandbookPatchOwners.Foreign(new string?[0], Own));
    }

    [Fact]
    public void ForeignIsDistinctAndSortedOrdinal()
    {
        string?[] owners = { "zeta", "Alpha", "alpha", "zeta", "beta", "Alpha" };
        Assert.Equal(new[] { "Alpha", "alpha", "beta", "zeta" }, HandbookPatchOwners.Foreign(owners, Own));
    }

    [Fact]
    public void OwnIdIsMatchedOrdinal()
    {
        // Another casing is another Harmony id.
        Assert.Equal(new[] { "EvenBetterHandbook" }, HandbookPatchOwners.Foreign(new[] { "EvenBetterHandbook", Own }, Own));
    }

    [Fact]
    public void NeedsForeignPassForAForeignPostfixOrFinalizer()
    {
        Assert.True(HandbookPatchOwners.NeedsForeignPass(new[] { "othermod" }, null, Own));
        Assert.True(HandbookPatchOwners.NeedsForeignPass(null, new[] { "othermod" }, Own));
        Assert.True(HandbookPatchOwners.NeedsForeignPass(new[] { Own, "othermod" }, new[] { Own }, Own));
    }

    [Fact]
    public void NoForeignPassForOwnOrNoPatches()
    {
        Assert.False(HandbookPatchOwners.NeedsForeignPass(null, null, Own));
        Assert.False(HandbookPatchOwners.NeedsForeignPass(new[] { Own }, new[] { Own, "", null }, Own));
    }

    [Fact]
    public void PrefixOnlyModsDoNotNeedTheForeignPass()
    {
        // A mod with only a prefix or a transpiler shows up in neither list: the pass skips vanilla's body anyway.
        string?[] prefixOwners = { "prefixmod" };
        Assert.NotEmpty(HandbookPatchOwners.Foreign(prefixOwners, Own));
        Assert.False(HandbookPatchOwners.NeedsForeignPass(postfixOwners: new string?[0], finalizerOwners: new string?[0], Own));
    }

    [Fact]
    public void OnceLogIsTrueOncePerKeyUntilCleared()
    {
        var log = new HandbookOnceLog();
        Assert.True(log.First("a"));
        Assert.False(log.First("a"));
        Assert.True(log.First("A")); // ordinal
        Assert.True(log.First("b"));

        Assert.True(log.First(null!)); // null counts as ""
        Assert.False(log.First(""));

        log.Clear();
        Assert.True(log.First("a"));
        Assert.True(log.First(""));
    }

    [Fact]
    public void OnceLogIsThreadSafe()
    {
        var log = new HandbookOnceLog();
        int firsts = 0;
        Parallel.For(0, 10_000, i =>
        {
            if (log.First("key" + (i % 100)))
            {
                System.Threading.Interlocked.Increment(ref firsts);
            }
        });
        Assert.Equal(100, firsts);
        Assert.All(Enumerable.Range(0, 100), i => Assert.False(log.First("key" + i)));
    }

    // ---- CompilerGeneratedSource ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("<>c", "<FilterItems>b__51_0", "FilterItems")] // a lambda
    [InlineData("<>c", "<.ctor>b__20_0", ".ctor")] // a lambda in a constructor
    [InlineData(null, "<Foo>g__Bar|3_0", "Foo")] // a local function
    [InlineData("<LoadAsync>d__12", "MoveNext", "LoadAsync")] // an async / iterator state machine
    [InlineData("<>c__DisplayClass51_0", "<FilterItems>b__0", "FilterItems")] // a closure's lambda
    public void CompilerGeneratedSourceNamesTheSourceMethod(string? type, string? method, string expected)
        => Assert.Equal(expected, HandbookPatchOwners.CompilerGeneratedSource(type, method));

    [Theory]
    [InlineData("<>c__DisplayClass51_0", ".ctor")] // a display class's own constructor
    [InlineData("<>c", ".cctor")]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("", null)]
    [InlineData("GuiDialogHandbook", "FilterItems")] // not compiler generated
    [InlineData(null, "<")]
    [InlineData(null, "<>")]
    [InlineData(null, "<unterminated")]
    public void CompilerGeneratedSourceIsNullWhenNothingNamesOne(string? type, string? method)
        => Assert.Null(HandbookPatchOwners.CompilerGeneratedSource(type, method));

    // ---- PrefixSkippedWhenOriginalSkipped ------------------------------------------------------------------------------------------

    private static (string? Name, bool IsByRef, bool IsValueType) Param(string? name, bool byRef = false, bool valueType = false)
        => (name, byRef, valueType);

    [Fact]
    public void BoolPrefixIsSkipped()
    {
        Assert.True(HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(true, null));
        Assert.True(HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(true, new[] { Param("__instance") }));
    }

    [Fact]
    public void VoidPrefixWithOnlySpecialParametersRuns()
        => Assert.False(HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(false,
            new[] { Param("__instance"), Param("__state", byRef: true), Param("__originalMethod") }));

    [Fact]
    public void VoidPrefixWithAValueTypeParameterRuns()
    {
        Assert.False(HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(false, new[] { Param("__runOriginal", valueType: true) }));
        Assert.False(HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(false,
            new[] { Param("__instance"), Param("index", valueType: true), Param("___count", valueType: true) }));
    }

    [Theory]
    [InlineData("__result", true, false)] // ref __result (reference type)
    [InlineData("__result", true, true)] // ref __result (value type)
    [InlineData("__args", false, false)] // object[]
    [InlineData("___pages", false, false)] // a reference-type field
    [InlineData("___count", true, true)] // ref ___count
    [InlineData("api", false, false)] // a reference-type argument of the original
    public void VoidPrefixAffectingTheOriginalIsSkipped(string name, bool byRef, bool valueType)
        => Assert.True(HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(false, new[] { Param("__instance"), Param(name, byRef, valueType) }));

    [Fact]
    public void NoParametersAreNotSkipped()
    {
        Assert.False(HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(false, null));
        Assert.False(HandbookPatchOwners.PrefixSkippedWhenOriginalSkipped(false, System.Array.Empty<(string?, bool, bool)>()));
    }

    // ---- HasOwn --------------------------------------------------------------------------------------------------------------------

    private sealed class Patch(string name)
    {
        public string Name { get; } = name;
    }

    private static readonly Patch Ours = new("Ours");
    private static readonly Patch Theirs = new("Theirs");

    private static bool IsOursPatch(Patch patch) => ReferenceEquals(patch, Ours);

    [Fact]
    public void HasOwnFindsOurPatchAmongOthers()
    {
        (string?, Patch?)[] patches = { ("othermod", Theirs), (null, null), (Own, Ours), ("othermod", Ours) };
        Assert.True(HandbookPatchOwners.HasOwn(patches, Own, IsOursPatch));
    }

    [Fact]
    public void HasOwnOfANullOrEmptyListIsFalse()
    {
        int calls = 0;
        Assert.False(HandbookPatchOwners.HasOwn<Patch>(null, Own, _ => { calls++; return true; }));
        Assert.False(HandbookPatchOwners.HasOwn(System.Array.Empty<(string?, Patch?)>(), Own, _ => { calls++; return true; }));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void HasOwnSkipsANullPatchMethodWithoutCallingThePredicate()
    {
        int calls = 0;
        (string?, Patch?)[] patches = { (Own, null), (Own, null) };
        Assert.False(HandbookPatchOwners.HasOwn(patches, Own, _ => { calls++; return true; }));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("othermod")]
    [InlineData("EvenBetterHandbook")] // another casing is another Harmony id
    [InlineData("evenbetterhandbook ")]
    [InlineData("")]
    [InlineData(null)]
    public void HasOwnIgnoresOurMethodUnderAnotherOwner(string? owner)
    {
        int calls = 0;
        (string?, Patch?)[] patches = { (owner, Ours) };
        Assert.False(HandbookPatchOwners.HasOwn(patches, Own, p => { calls++; return IsOursPatch(p); }));
        Assert.Equal(0, calls); // the owner is checked before the predicate
    }

    [Fact]
    public void HasOwnNeedsThePredicateToAcceptTheMethod()
    {
        // Our Harmony id, but another of our patches (e.g. a different method of ours on the same original).
        (string?, Patch?)[] patches = { (Own, Theirs), (Own, new Patch("Ours")) };
        Assert.False(HandbookPatchOwners.HasOwn(patches, Own, IsOursPatch));
        Assert.True(HandbookPatchOwners.HasOwn(patches, Own, p => p.Name == "Ours"));
    }

    [Fact]
    public void HasOwnStopsAtTheFirstMatch()
    {
        var seen = new System.Collections.Generic.List<string>();
        (string?, Patch?)[] patches = { (Own, Theirs), (Own, Ours), (Own, new Patch("After")) };
        Assert.True(HandbookPatchOwners.HasOwn(patches, Own, p => { seen.Add(p.Name); return IsOursPatch(p); }));
        Assert.Equal(new[] { "Theirs", "Ours" }, seen);
    }

    [Fact]
    public void HasOwnEnumeratesALazySequence()
    {
        static System.Collections.Generic.IEnumerable<(string?, Patch?)> Lazy()
        {
            yield return ("othermod", Ours);
            yield return (Own, Ours);
        }
        Assert.True(HandbookPatchOwners.HasOwn(Lazy(), Own, IsOursPatch));
    }

    [Fact]
    public void HasOwnRejectsANullPredicate()
    {
        Assert.Throws<System.ArgumentNullException>(() => HandbookPatchOwners.HasOwn(new (string?, Patch?)[] { (Own, Ours) }, Own, null!));
        Assert.Throws<System.ArgumentNullException>(() => HandbookPatchOwners.HasOwn<Patch>(null, Own, null!));
    }
}
