using System;

namespace EvenBetterHandbook.Core;

/// <summary>
/// The mod's config file <c>ModConfig/evenbetterhandbook.json</c> (read by the game's <c>LoadModConfig</c>; public settable properties
/// with defaults). Pure: no game or JSON library reference; <see cref="Normalized"/> clamps whatever the file holds.
/// </summary>
public sealed class HandbookConfig
{
    /// <summary>The file name under <c>ModConfig/</c>.</summary>
    public const string FileName = "evenbetterhandbook.json";

    /// <summary>Default <see cref="FrameBudgetMs"/>.</summary>
    public const double DefaultFrameBudgetMs = 3.0;

    /// <summary>Smallest accepted <see cref="FrameBudgetMs"/>.</summary>
    public const double MinFrameBudgetMs = 0.5;

    /// <summary>Largest accepted <see cref="FrameBudgetMs"/>.</summary>
    public const double MaxFrameBudgetMs = 50.0;

    /// <summary>Default <see cref="IndexBatchSize"/>.</summary>
    public const int DefaultIndexBatchSize = 500;

    /// <summary>Smallest accepted <see cref="IndexBatchSize"/>.</summary>
    public const int MinIndexBatchSize = 25;

    /// <summary>Largest accepted <see cref="IndexBatchSize"/>.</summary>
    public const int MaxIndexBatchSize = 5000;

    /// <summary>
    /// Master switch (default true). False: EvenBetterHandbook does nothing at all and the vanilla handbook stays exactly as it is
    /// (no suppression, no hotkey or link changes); only <see cref="LogLoadTimings"/> and
    /// <see cref="LogPageTimings"/>, when on, still observe the vanilla load and page opens.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Other mods' patches on vanilla's page list builder (<c>ModSystemSurvivalHandbook.onCreatePagesAsync</c>, e.g. mods that add
    /// recipe pages or group item pages): when true (default) the builder is called once after EvenBetterHandbook built its pages, with
    /// EvenBetterHandbook's list as the result, so those mods' postfixes can change it. False: their changes are left out (logged).
    /// </summary>
    public bool RunForeignPagePatches { get; set; } = true;

    /// <summary>Main-thread time per frame spent building and indexing pages, in milliseconds (default 3).</summary>
    public double FrameBudgetMs { get; set; } = DefaultFrameBudgetMs;

    /// <summary>Pages per batch handed to the background indexer (default 500).</summary>
    public int IndexBatchSize { get; set; } = DefaultIndexBatchSize;

    /// <summary>Register <c>.debug reloadhandbook</c> (rebuilds every page, like vanilla's command). Default true.</summary>
    public bool RegisterReloadCommand { get; set; } = true;

    /// <summary>
    /// Keep the indexed pages on disk (<c>Cache/evenbetterhandbook/ctx-*/</c> under the game's data folder: per context one shard per
    /// mod domain, each page with a fingerprint of its inputs) and load them at world load, so the full text of every unchanged page is
    /// searchable at once while the pages are rebuilt. False: nothing is loaded or written (and no fingerprints are computed). Default
    /// true.
    /// </summary>
    public bool UseIndexCache { get; set; } = true;

    /// <summary>
    /// With <see cref="UseIndexCache"/> on: an item page whose fingerprint is unchanged is made from its cached text without running
    /// vanilla's item page constructor (whose item description is the slow part of the handbook build); it is a genuine vanilla item page
    /// and its description is rendered live when it is opened. Turned off for the session (logged) when the page classes are not the
    /// known ones or another mod patches the item page constructor. False: every item page is built by the constructor (the cache still
    /// shows unchanged pages while the build runs). Default true.
    /// </summary>
    public bool ReuseUnchangedPages { get; set; } = true;

    /// <summary>
    /// Log load-time measurements to client-main.log (<c>[EBH-Timing]</c> lines, <see cref="HandbookTimingFormat"/>; summarized by
    /// <c>tools/Get-LoadTimings.ps1</c>): milestones in ms since the world's LevelFinalize and the frame times until every page is ready.
    /// Default false. Also works with <see cref="Enabled"/> false: EvenBetterHandbook then only observes the vanilla handbook's load
    /// (two non-replacing Harmony patches and a frame-time sampler) and changes nothing.
    /// </summary>
    public bool LogLoadTimings { get; set; }

    /// <summary>
    /// Log what opening each handbook page takes to client-main.log (<c>[EBH-Page]</c> lines, <see cref="HandbookTimingFormat.PageOpen"/>):
    /// building its content, placing the text and drawing it; a second line (<see cref="HandbookPagePartsLine"/>) tells which section and which
    /// mod the time went to (its patches on items count for the section; the line names such mods) and why a page was built from full lists.
    /// Default false: nothing is patched for it. Counts every window that shows handbook pages (EvenBetterHandbook's, a skin's such as BetterUIX)
    /// and, with <see cref="Enabled"/> false, vanilla's.
    /// </summary>
    public bool LogPageTimings { get; set; }

    /// <summary>
    /// Register the diagnostics commands <c>.ebh debug ...</c> (<c>comparepages</c>: builds a sample of item pages in two ways and reports
    /// what differs; it runs only when called). Default true.
    /// </summary>
    public bool RegisterDebugCommands { get; set; } = true;

    /// <summary>
    /// Diagnostics of the recipe component cache (TODO-0036): with <see cref="UseIndexCache"/> on, write the per-section and per-entry
    /// trace of the component cache key to <c>components-key.txt</c> in the context's cache folder (the one before kept as
    /// <c>components-key.prev.txt</c>), so a cache miss's log line names the sections that differ and the two files can be diffed.
    /// The trace makes the key slower (every collectible's fingerprint is made again, part by part). Default false: no trace is made and
    /// the context's earlier dump files are deleted.
    /// </summary>
    public bool LogComponentKeyDump { get; set; }

    /// <summary>
    /// The page index: what every item turns into, fits into and is crafted from, made once and kept on disk
    /// (<c>Cache/evenbetterhandbook/page-index/</c>), so opening an item's page need not ask every item in the game. False: nothing is made,
    /// loaded or written and every page is built from the full lists, as in vanilla. Default true.
    /// </summary>
    public bool UsePageIndex { get; set; } = true;

    /// <summary>
    /// Diagnostics of the page index: write what every item's fingerprint was made from to <c>page-index-key.txt</c> in its cache folder
    /// (the one before kept as <c>page-index-key.prev.txt</c>), so an item whose facts are read again at every load can be traced to the
    /// input that differs. Default false: nothing is written and earlier dumps are deleted.
    /// </summary>
    public bool LogPageIndexKeyDump { get; set; }

    /// <summary>
    /// A copy with every value in range: a non-finite or out-of-range <see cref="FrameBudgetMs"/> / <see cref="IndexBatchSize"/>
    /// becomes the default (non-finite) or the nearest bound (out of range). Never throws; null gives the defaults.
    /// </summary>
    public static HandbookConfig Normalized(HandbookConfig? config)
    {
        var result = new HandbookConfig();
        if (config is null)
        {
            return result;
        }
        result.Enabled = config.Enabled;
        result.RunForeignPagePatches = config.RunForeignPagePatches;
        result.RegisterReloadCommand = config.RegisterReloadCommand;
        result.UseIndexCache = config.UseIndexCache;
        result.ReuseUnchangedPages = config.ReuseUnchangedPages;
        result.LogLoadTimings = config.LogLoadTimings;
        result.LogPageTimings = config.LogPageTimings;
        result.RegisterDebugCommands = config.RegisterDebugCommands;
        result.LogComponentKeyDump = config.LogComponentKeyDump;
        result.UsePageIndex = config.UsePageIndex;
        result.LogPageIndexKeyDump = config.LogPageIndexKeyDump;
        double budget = config.FrameBudgetMs;
        result.FrameBudgetMs = double.IsFinite(budget) ? Math.Clamp(budget, MinFrameBudgetMs, MaxFrameBudgetMs) : DefaultFrameBudgetMs;
        result.IndexBatchSize = Math.Clamp(config.IndexBatchSize, MinIndexBatchSize, MaxIndexBatchSize);
        return result;
    }

    /// <summary>Whether <paramref name="config"/> differs from its <see cref="Normalized"/> copy (the file should be rewritten).</summary>
    public static bool NeedsNormalizing(HandbookConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        HandbookConfig n = Normalized(config);
        return !n.FrameBudgetMs.Equals(config.FrameBudgetMs) || n.IndexBatchSize != config.IndexBatchSize;
    }
}
