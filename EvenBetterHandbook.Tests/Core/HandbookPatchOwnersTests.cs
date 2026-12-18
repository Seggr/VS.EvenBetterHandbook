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
}
