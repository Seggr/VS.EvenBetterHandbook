using System.Linq;
using System.Reflection;
using EvenBetterHandbook.Deps;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook;

/// <summary>
/// Client entry point. Scaffold stub: reports which build is loaded and binds the embedded-dependency resolver's logger.
/// The handbook replacement itself arrives in a later phase.
/// </summary>
public sealed class EvenBetterHandbookModSystem : ModSystem
{
    public const string ModId = "evenbetterhandbook";

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

    public override void StartClientSide(ICoreClientAPI api)
    {
        ILogger logger = Mod.Logger;

        // Which build is loaded: version + git stamp (branch@hash[-dirty], see EvenBetterHandbook.csproj EvenBetterHandbookBuildStamp).
        // Builds from different checkouts share one zip name, so this line is the only way to tell them apart in client-main.log.
        string stamp = typeof(EvenBetterHandbookModSystem).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "EvenBetterHandbook.BuildStamp")?.Value ?? "unknown";
        logger.Notification("[EvenBetterHandbook] EvenBetterHandbook loaded (version {0}, build {1})", Mod.Info?.Version ?? "?", stamp);

        // Lucene.NET ships inside EvenBetterHandbook.dll (resources EvenBetterHandbook.Deps.*.dll); the module initializer already
        // installed the resolver, this binds the logger (a load failure only disables the Lucene handbook search).
        EmbeddedDependencies.Bind(logger);
    }
}
