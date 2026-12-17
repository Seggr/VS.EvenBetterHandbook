using System;
using System.IO;
using Xunit;

namespace EvenBetterHandbook.Tests;

/// <summary>Locates the game install and the built mod assembly for tests that load them.</summary>
internal static class ModAssembly
{
    /// <summary>The game install (same rule as Directory.Build.props: VINTAGE_STORY, else the default install).</summary>
    internal static string GameDir => Environment.GetEnvironmentVariable("VINTAGE_STORY") is { Length: > 0 } dir ? dir : @"A:\Vintagestory-1.22.7";

    internal static string GameLibPath => Path.Combine(GameDir, "VintagestoryLib.dll");

    /// <summary>
    /// The built mod assembly (EvenBetterHandbook/bin/&lt;configuration&gt;/Mods/evenbetterhandbook/EvenBetterHandbook.dll, same
    /// configuration as the tests).
    /// </summary>
    internal static string FindModAssembly()
    {
        string configuration = new DirectoryInfo(Path.GetDirectoryName(typeof(ModAssembly).Assembly.Location)!).Name;
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EvenBetterHandbook.sln")))
            {
                string path = Path.Combine(dir.FullName, "EvenBetterHandbook", "bin", configuration, "Mods", "evenbetterhandbook", "EvenBetterHandbook.dll");
                Assert.True(File.Exists(path), $"Mod assembly not built: {path}");
                return path;
            }
        }
        throw new InvalidOperationException("EvenBetterHandbook.sln not found above " + AppContext.BaseDirectory);
    }
}
