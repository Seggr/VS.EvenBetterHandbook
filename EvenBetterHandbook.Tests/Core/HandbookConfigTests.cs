using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary><see cref="HandbookConfig.Normalized"/> and <see cref="HandbookConfig.NeedsNormalizing"/>: defaults, clamping, flags.</summary>
public sealed class HandbookConfigTests
{
    [Fact]
    public void DefaultsAreTheDocumentedOnes()
    {
        var config = new HandbookConfig();
        Assert.True(config.Enabled);
        Assert.True(config.RunForeignPagePatches);
        Assert.True(config.RegisterReloadCommand);
        Assert.True(config.UseIndexCache);
        Assert.False(config.LogLoadTimings);
        Assert.False(config.LogComponentKeyDump);
        Assert.Equal(HandbookConfig.DefaultFrameBudgetMs, config.FrameBudgetMs);
        Assert.Equal(HandbookConfig.DefaultIndexBatchSize, config.IndexBatchSize);
        Assert.Equal("evenbetterhandbook.json", HandbookConfig.FileName);
        Assert.False(HandbookConfig.NeedsNormalizing(config));
    }

    [Fact]
    public void NullGivesDefaults()
    {
        HandbookConfig n = HandbookConfig.Normalized(null);
        Assert.True(n.Enabled);
        Assert.True(n.RunForeignPagePatches);
        Assert.True(n.RegisterReloadCommand);
        Assert.True(n.UseIndexCache);
        Assert.False(n.LogLoadTimings);
        Assert.False(n.LogComponentKeyDump);
        Assert.Equal(3.0, n.FrameBudgetMs);
        Assert.Equal(500, n.IndexBatchSize);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteBudgetBecomesTheDefault(double budget)
    {
        var config = new HandbookConfig { FrameBudgetMs = budget };
        Assert.Equal(HandbookConfig.DefaultFrameBudgetMs, HandbookConfig.Normalized(config).FrameBudgetMs);
        Assert.True(HandbookConfig.NeedsNormalizing(config));
    }

    [Theory]
    [InlineData(-1.0, 0.5)]
    [InlineData(0.0, 0.5)]
    [InlineData(0.49, 0.5)]
    [InlineData(0.5, 0.5)]
    [InlineData(7.25, 7.25)]
    [InlineData(50.0, 50.0)]
    [InlineData(50.01, 50.0)]
    [InlineData(1e9, 50.0)]
    public void BudgetIsClampedToItsBounds(double budget, double expected)
    {
        var config = new HandbookConfig { FrameBudgetMs = budget };
        Assert.Equal(expected, HandbookConfig.Normalized(config).FrameBudgetMs);
        Assert.Equal(budget != expected, HandbookConfig.NeedsNormalizing(config));
    }

    [Theory]
    [InlineData(int.MinValue, 25)]
    [InlineData(0, 25)]
    [InlineData(24, 25)]
    [InlineData(25, 25)]
    [InlineData(1234, 1234)]
    [InlineData(5000, 5000)]
    [InlineData(5001, 5000)]
    [InlineData(int.MaxValue, 5000)]
    public void BatchSizeIsClampedToItsBounds(int size, int expected)
    {
        var config = new HandbookConfig { IndexBatchSize = size };
        Assert.Equal(expected, HandbookConfig.Normalized(config).IndexBatchSize);
        Assert.Equal(size != expected, HandbookConfig.NeedsNormalizing(config));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlagsAreCopied(bool value)
    {
        var config = new HandbookConfig
        {
            Enabled = value,
            RunForeignPagePatches = value,
            RegisterReloadCommand = value,
            UseIndexCache = value,
            LogLoadTimings = value,
            LogComponentKeyDump = value,
        };
        HandbookConfig n = HandbookConfig.Normalized(config);
        Assert.NotSame(config, n);
        Assert.Equal(value, n.Enabled);
        Assert.Equal(value, n.RunForeignPagePatches);
        Assert.Equal(value, n.RegisterReloadCommand);
        Assert.Equal(value, n.UseIndexCache);
        Assert.Equal(value, n.LogLoadTimings);
        Assert.Equal(value, n.LogComponentKeyDump);
        // Flags never need rewriting the file.
        Assert.False(HandbookConfig.NeedsNormalizing(config));
    }

    [Fact]
    public void NormalizedDoesNotChangeTheInput()
    {
        var config = new HandbookConfig { FrameBudgetMs = double.NaN, IndexBatchSize = 1 };
        HandbookConfig.Normalized(config);
        Assert.True(double.IsNaN(config.FrameBudgetMs));
        Assert.Equal(1, config.IndexBatchSize);
    }

    [Fact]
    public void NeedsNormalizingNullThrows()
        => Assert.Throws<System.ArgumentNullException>(() => HandbookConfig.NeedsNormalizing(null!));

    // ---- LogPageTimings, RegisterDebugCommands -------------------------------------------------------------------------------------

    [Fact]
    public void PageTimingsAreOffAndDebugCommandsOnByDefault()
    {
        Assert.False(new HandbookConfig().LogPageTimings);
        Assert.True(new HandbookConfig().RegisterDebugCommands);
        Assert.False(HandbookConfig.Normalized(null).LogPageTimings);
        Assert.True(HandbookConfig.Normalized(null).RegisterDebugCommands);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PageTimingsAndDebugCommandsSurviveNormalized(bool value)
    {
        var config = new HandbookConfig { LogPageTimings = value, RegisterDebugCommands = !value };
        Assert.Equal(value, HandbookConfig.Normalized(config).LogPageTimings);
        Assert.Equal(!value, HandbookConfig.Normalized(config).RegisterDebugCommands);
        Assert.False(HandbookConfig.NeedsNormalizing(config));
    }

    // ---- ReuseUnchangedPages -------------------------------------------------------------------------------------------------------

    [Fact]
    public void ReuseUnchangedPagesDefaultsToTrue()
    {
        Assert.True(new HandbookConfig().ReuseUnchangedPages);
        Assert.True(HandbookConfig.Normalized(null).ReuseUnchangedPages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReuseUnchangedPagesSurvivesNormalizedAndNeverNeedsNormalizing(bool value)
    {
        var config = new HandbookConfig { ReuseUnchangedPages = value };
        Assert.Equal(value, HandbookConfig.Normalized(config).ReuseUnchangedPages);
        Assert.False(HandbookConfig.NeedsNormalizing(config));
        // Alongside a value that does need normalizing, it is still copied.
        var bad = new HandbookConfig { ReuseUnchangedPages = value, IndexBatchSize = 0 };
        Assert.True(HandbookConfig.NeedsNormalizing(bad));
        Assert.Equal(value, HandbookConfig.Normalized(bad).ReuseUnchangedPages);
    }

    [Fact]
    public void ReuseUnchangedPagesIsIndependentOfUseIndexCache()
    {
        // Normalized copies the flag as is; the UseIndexCache dependency is the guard's job, not the config's.
        var config = new HandbookConfig { UseIndexCache = false, ReuseUnchangedPages = true };
        HandbookConfig n = HandbookConfig.Normalized(config);
        Assert.False(n.UseIndexCache);
        Assert.True(n.ReuseUnchangedPages);
    }

    // ---- LogComponentKeyDump -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LogComponentKeyDumpIsCopiedAloneAndAlongsideANormalizedValue(bool value)
    {
        // Each flag on its own: copying one flag must not depend on another flag being set the same way.
        var config = new HandbookConfig { LogComponentKeyDump = value, LogLoadTimings = !value };
        HandbookConfig n = HandbookConfig.Normalized(config);
        Assert.Equal(value, n.LogComponentKeyDump);
        Assert.Equal(!value, n.LogLoadTimings);
        Assert.False(HandbookConfig.NeedsNormalizing(config));
        var bad = new HandbookConfig { LogComponentKeyDump = value, FrameBudgetMs = double.NaN };
        Assert.True(HandbookConfig.NeedsNormalizing(bad));
        Assert.Equal(value, HandbookConfig.Normalized(bad).LogComponentKeyDump);
    }

    // ---- the page index ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePageIndexIsOnAndItsKeyDumpOffByDefault()
    {
        foreach (HandbookConfig config in new[] { new HandbookConfig(), HandbookConfig.Normalized(null) })
        {
            Assert.True(config.UsePageIndex);
            Assert.False(config.LogPageIndexKeyDump);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ThePageIndexFlagsAreCopiedEachOnItsOwn(bool use, bool dump)
    {
        var config = new HandbookConfig { UsePageIndex = use, LogPageIndexKeyDump = dump };
        HandbookConfig n = HandbookConfig.Normalized(config);
        Assert.Equal((use, dump), (n.UsePageIndex, n.LogPageIndexKeyDump));
        Assert.False(HandbookConfig.NeedsNormalizing(config));
    }
}
