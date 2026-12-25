using System;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Deps;
using EvenBetterHandbook.PageIndex;
using EvenBetterHandbook.Runtime;
using EvenBetterHandbook.Vanilla;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook;

/// <summary>
/// Client entry point. Runs after vanilla's <c>ModSystemSurvivalHandbook</c> (ExecuteOrder 0.2 &gt; 0.1, so vanilla's StartClientSide
/// already registered its hotkeys, link protocols and LevelFinalize handler) and, when <c>ModConfig/evenbetterhandbook.json</c> enables
/// it (default), replaces the vanilla survival handbook for the game session (<see cref="HandbookRuntime"/>). Disabled: nothing is
/// touched, except that <c>LogLoadTimings</c> still observes the vanilla load (<see cref="VanillaLoadObserver"/>) and
/// <c>LogPageTimings</c> vanilla's page opens (<see cref="PageOpenTimings"/>). Skin mods use the public API <see cref="Api.HandbookApi"/>.
/// </summary>
public sealed class EvenBetterHandbookModSystem : ModSystem
{
    public const string ModId = "evenbetterhandbook";

    /// <summary>The only Harmony id EvenBetterHandbook patches under (and unpatches).</summary>
    public const string HarmonyId = "evenbetterhandbook";

    private Harmony? harmony;
    private HandbookRuntime? runtime;

    /// <summary>EvenBetterHandbook's logger (<see cref="HandbookLog"/>: one <c>[EvenBetterHandbook]</c> prefix per line); null before StartClientSide.</summary>
    private HandbookLog? log;

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

    /// <summary>After vanilla's survival handbook mod system (default 0.1).</summary>
    public override double ExecuteOrder() => 0.2;

    public override void StartClientSide(ICoreClientAPI api)
    {
        // The raw client logger wrapped once: Mod.Logger would add its own [evenbetterhandbook] in front of EvenBetterHandbook's prefix.
        ILogger logger = log = new HandbookLog(api.Logger);

        // Which build is loaded: version + git stamp (branch@hash[-dirty], see EvenBetterHandbook.csproj EvenBetterHandbookBuildStamp).
        // Builds from different checkouts share one zip name, so this line is the only way to tell them apart in client-main.log.
        string stamp = typeof(EvenBetterHandbookModSystem).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "EvenBetterHandbook.BuildStamp")?.Value ?? "unknown";
        logger.Notification("EvenBetterHandbook loaded (version {0}, build {1})", Mod.Info?.Version ?? "?", stamp);

        // Lucene.NET ships inside EvenBetterHandbook.dll (resources EvenBetterHandbook.Deps.*.dll); the module initializer already
        // installed the resolver, this binds the logger (a load failure leaves the vanilla handbook in place).
        EmbeddedDependencies.Bind(logger);

        HandbookConfig config = LoadConfig(api, logger);
        string version = Mod.Info?.Version ?? "?";
        if (!config.Enabled)
        {
            logger.Notification("disabled in ModConfig/{0}; the vanilla handbook runs.", HandbookConfig.FileName);
            if (config.LogLoadTimings || config.LogPageTimings)
            {
                StartVanillaTimings(api, logger, config, version);
            }
            return;
        }
        if (config.LogLoadTimings)
        {
            // Before the runtime subscribes to LevelFinalize: the timings' own handler (the fallback reference point) runs first.
            HandbookLoadTimings.Start(api, logger, HandbookLoadTimings.ModeEbh, version,
                config.UseIndexCache ? HandbookLoadTimings.CachePending : HandbookLoadTimings.CacheOff);
        }
        try
        {
            harmony = new Harmony(HarmonyId);
            runtime = HandbookRuntime.TryStart(api, logger, config, harmony);
            if (config.LogPageTimings)
            {
                PageOpenTimings.Start(harmony, logger, runtime is null ? HandbookLoadTimings.ModeVanilla : HandbookLoadTimings.ModeEbh, version);
            }
        }
        catch (Exception ex)
        {
            logger.Error("starting failed; the vanilla handbook runs: {0}", ex);
            runtime = null;
            // Full restore: vanilla's LevelFinalize handler goes back into its slot if the suppression had replaced it (Reset alone would
            // leave vanilla's handbook unbuilt).
            try
            {
                if (api.ModLoader.GetModSystem<Vintagestory.GameContent.ModSystemSurvivalHandbook>() is { } system)
                {
                    HandbookSuppression.Undo(api, system, logger);
                }
                else
                {
                    HandbookSuppression.Reset();
                }
            }
            catch (Exception undoEx)
            {
                logger.Error("restoring the vanilla handbook build failed: {0}", undoEx);
                HandbookSuppression.Reset();
            }
        }
        if (runtime is null && config.LogLoadTimings)
        {
            // EvenBetterHandbook did not start (vanilla builds the handbook): mode=ebh lines would be mislabelled.
            HandbookLoadTimings.Stop();
            logger.Notification("load timings off: EvenBetterHandbook did not start (set Enabled false to measure vanilla).");
        }
    }

    /// <summary>
    /// Disabled but measuring: only the load timings with the vanilla observer's two non-replacing patches
    /// (<see cref="VanillaLoadObserver"/>) and the page timings' (<see cref="PageOpenTimings"/>), each when its switch is on; vanilla's
    /// handbook, hotkeys and links stay untouched. Never throws.
    /// </summary>
    private void StartVanillaTimings(ICoreClientAPI api, ILogger logger, HandbookConfig config, string version)
    {
        try
        {
            harmony = new Harmony(HarmonyId);
            if (config.LogPageTimings)
            {
                PageOpenTimings.Start(harmony, logger, HandbookLoadTimings.ModeVanilla, version);
            }
            if (config.LogLoadTimings)
            {
                HandbookLoadTimings.Start(api, logger, HandbookLoadTimings.ModeVanilla, version, HandbookLoadTimings.CacheOff);
                VanillaLoadObserver.Install(harmony, logger);
            }
        }
        catch (Exception ex)
        {
            logger.Warning("load timings could not start; the vanilla handbook is not affected: {0}", ex.Message);
        }
    }

    private static HandbookConfig LoadConfig(ICoreClientAPI api, ILogger logger)
    {
        try
        {
            HandbookConfig? loaded = api.LoadModConfig<HandbookConfig>(HandbookConfig.FileName);
            if (loaded is not null && HandbookConfig.NeedsNormalizing(loaded))
            {
                logger.Warning("ModConfig/{0}: FrameBudgetMs / IndexBatchSize out of range; using the nearest allowed value.",
                    HandbookConfig.FileName);
            }
            HandbookConfig config = HandbookConfig.Normalized(loaded);
            // Writes the defaults on first start and adds settings that are new in this version.
            api.StoreModConfig(config, HandbookConfig.FileName);
            return config;
        }
        catch (Exception ex)
        {
            logger.Warning("ModConfig/{0} could not be read; using the defaults (the file is left as it is): {1}",
                HandbookConfig.FileName, ex.Message);
            return new HandbookConfig();
        }
    }

    public override void Dispose()
    {
        HandbookLoadTimings.Stop();
        try
        {
            runtime?.Dispose();
        }
        catch (Exception ex)
        {
            log?.Warning("disposing failed: {0}", ex.Message);
        }
        runtime = null;
        // The public API is per game session: registrations, presenters and event subscriptions (Changed included) end with it, also
        // when EvenBetterHandbook was disabled or fell back to vanilla. Other mods register and subscribe again in their StartClientSide.
        try
        {
            HandbookExtensions.Clear();
            HandbookRuntime.ClearChanged();
            HandbookRuntime.Presenters.Clear();
        }
        catch (Exception ex)
        {
            log?.Warning("clearing the handbook API registrations failed: {0}", ex.Message);
        }
        if (harmony is not null)
        {
            try
            {
                // Only EvenBetterHandbook's own id: other mods' patches stay.
                harmony.UnpatchAll(HarmonyId);
            }
            catch (Exception ex)
            {
                log?.Warning("removing EvenBetterHandbook's patches failed: {0}", ex.Message);
            }
            ForeignPagePass.OnUnpatched();
            ForeignPassProbe.OnUnpatched();
            HandbookSuppression.OnUnpatched();
            ItemStackPageHealPatch.OnUnpatched();
            PageOpenTimings.OnUnpatched();
            PageBuilderPatches.OnUnpatched();
            RandomPiePatch.OnUnpatched();
            harmony = null;
        }
        base.Dispose();
    }
}
