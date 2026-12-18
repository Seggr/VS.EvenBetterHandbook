using System;
using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Deps;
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
/// touched. Skin mods use the public API <see cref="Api.HandbookApi"/>.
/// </summary>
public sealed class EvenBetterHandbookModSystem : ModSystem
{
    public const string ModId = "evenbetterhandbook";

    /// <summary>The only Harmony id EvenBetterHandbook patches under (and unpatches).</summary>
    public const string HarmonyId = "evenbetterhandbook";

    private Harmony? harmony;
    private HandbookRuntime? runtime;

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

    /// <summary>After vanilla's survival handbook mod system (default 0.1).</summary>
    public override double ExecuteOrder() => 0.2;

    public override void StartClientSide(ICoreClientAPI api)
    {
        ILogger logger = Mod.Logger;

        // Which build is loaded: version + git stamp (branch@hash[-dirty], see EvenBetterHandbook.csproj EvenBetterHandbookBuildStamp).
        // Builds from different checkouts share one zip name, so this line is the only way to tell them apart in client-main.log.
        string stamp = typeof(EvenBetterHandbookModSystem).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "EvenBetterHandbook.BuildStamp")?.Value ?? "unknown";
        logger.Notification("[EvenBetterHandbook] EvenBetterHandbook loaded (version {0}, build {1})", Mod.Info?.Version ?? "?", stamp);

        // Lucene.NET ships inside EvenBetterHandbook.dll (resources EvenBetterHandbook.Deps.*.dll); the module initializer already
        // installed the resolver, this binds the logger (a load failure leaves the vanilla handbook in place).
        EmbeddedDependencies.Bind(logger);

        HandbookConfig config = LoadConfig(api, logger);
        if (!config.Enabled)
        {
            logger.Notification("[EvenBetterHandbook] disabled in ModConfig/{0}; the vanilla handbook runs.", HandbookConfig.FileName);
            return;
        }
        try
        {
            harmony = new Harmony(HarmonyId);
            runtime = HandbookRuntime.TryStart(api, logger, config, harmony);
        }
        catch (Exception ex)
        {
            logger.Error("[EvenBetterHandbook] starting failed; the vanilla handbook runs: {0}", ex);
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
                logger.Error("[EvenBetterHandbook] restoring the vanilla handbook build failed: {0}", undoEx);
                HandbookSuppression.Reset();
            }
        }
    }

    private static HandbookConfig LoadConfig(ICoreClientAPI api, ILogger logger)
    {
        try
        {
            HandbookConfig? loaded = api.LoadModConfig<HandbookConfig>(HandbookConfig.FileName);
            if (loaded is not null && HandbookConfig.NeedsNormalizing(loaded))
            {
                logger.Warning("[EvenBetterHandbook] ModConfig/{0}: FrameBudgetMs / IndexBatchSize out of range; using the nearest allowed value.",
                    HandbookConfig.FileName);
            }
            HandbookConfig config = HandbookConfig.Normalized(loaded);
            // Writes the defaults on first start and adds settings that are new in this version.
            api.StoreModConfig(config, HandbookConfig.FileName);
            return config;
        }
        catch (Exception ex)
        {
            logger.Warning("[EvenBetterHandbook] ModConfig/{0} could not be read; using the defaults (the file is left as it is): {1}",
                HandbookConfig.FileName, ex.Message);
            return new HandbookConfig();
        }
    }

    public override void Dispose()
    {
        try
        {
            runtime?.Dispose();
        }
        catch (Exception ex)
        {
            Mod.Logger.Warning("[EvenBetterHandbook] disposing failed: {0}", ex.Message);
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
            Mod.Logger.Warning("[EvenBetterHandbook] clearing the handbook API registrations failed: {0}", ex.Message);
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
                Mod.Logger.Warning("[EvenBetterHandbook] removing EvenBetterHandbook's patches failed: {0}", ex.Message);
            }
            ForeignPagePass.OnUnpatched();
            HandbookSuppression.OnUnpatched();
            harmony = null;
        }
        base.Dispose();
    }
}
