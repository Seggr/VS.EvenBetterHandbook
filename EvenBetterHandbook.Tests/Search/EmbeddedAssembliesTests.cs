using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using EvenBetterHandbook.Search;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// The embedded-dependency resolver as the game will run it: the BUILT EvenBetterHandbook.dll (Lucene.NET embedded as
/// <c>EvenBetterHandbook.Deps.*.dll</c> resources) is loaded into a custom <see cref="System.Runtime.Loader.AssemblyLoadContext"/> that, like the game's
/// mod contexts, defers the host's own assemblies to the default context and probes the game
/// folders for the rest - but nothing provides Lucene, so only the resolver can.
/// <para>
/// This runs in a CHILD process (pwsh, compiling a small probe with Add-Type): in the test host Lucene.NET is in the trusted platform
/// assemblies (the tests reference EvenBetterHandbook.Search), so any custom context would silently fall back to the default context's copy and
/// the resolver would never run, and its "already loaded elsewhere in the process" rule would hand out that copy anyway. A fresh
/// process is the only place where "Lucene loaded in the mod's context, not the default one" can be observed.
/// </para>
/// </summary>
public sealed class EmbeddedAssembliesTests
{
    private static readonly string[] ExpectedEmbedded =
    {
        "J2N", "Lucene.Net", "Lucene.Net.Analysis.Common", "Microsoft.Extensions.Configuration.Abstractions", "Microsoft.Extensions.Primitives",
    };

    private const string ProbeContextName = "EvenBetterHandbook.ResolverProbe";

    private const string ProbeSource = """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.IO;
        using System.Linq;
        using System.Reflection;
        using System.Runtime.Loader;

        public static class EvenBetterHandbookResolverProbe
        {
            private static void Emit(string key, object value) =>
                Console.WriteLine("PROBE " + key + "=" + (value?.ToString() ?? "<null>").Replace("\r", " ").Replace("\n", " "));

            private static object Get(Type t, string p) => t.GetProperty(p).GetValue(null);

            // Stands in for another mod's load context (foreign copies of the dependencies loaded before EvenBetterHandbook).
            private static readonly AssemblyLoadContext Other = new AssemblyLoadContext("EvenBetterHandbook.ProbeOtherMod");

            public static void Run(string mod, string game, string foreign, string foreignIn)
            {
                foreach (string path in (foreign ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    Assembly f = foreignIn == "default" ? Assembly.LoadFrom(path) : Other.LoadFromAssemblyPath(path);
                    Emit("foreign:" + f.GetName().Name, AssemblyLoadContext.GetLoadContext(f)?.Name);
                }
                var ctx = new ProbeContext(game);
                Assembly asm = ctx.LoadFromAssemblyPath(mod);
                Type res = asm.GetType("EvenBetterHandbook.Search.EmbeddedAssemblies", true);
                Emit("installed", Get(res, "IsInstalled"));
                Emit("embedded", string.Join(",", (IEnumerable<string>)Get(res, "EmbeddedNames")));
                Emit("tryLoadAll", res.GetMethod("TryLoadAll").Invoke(null, null));
                Emit("tryLoadAllCached", res.GetMethod("TryLoadAll").Invoke(null, null));
                Emit("failure", Get(res, "Failure"));
                Emit("notices", string.Join(" | ", (IEnumerable<string>)Get(res, "Notices")));
                Emit("shared", string.Join(",", ((IEnumerable<string>)Get(res, "EmbeddedNames"))
                    .Where(n => (bool)res.GetMethod("IsShared").Invoke(null, new object[] { n }))));
                Emit("ctxAssemblies", string.Join(",", ctx.Assemblies.Select(a => a.GetName().Name).OrderBy(n => n, StringComparer.Ordinal)));
                Emit("defaultDeps", string.Join(",", AssemblyLoadContext.Default.Assemblies.Select(a => a.GetName().Name)
                    .Where(n => n.StartsWith("Lucene", StringComparison.Ordinal) || n == "J2N" || n.StartsWith("Microsoft.Extensions.Configuration", StringComparison.Ordinal)
                        || n == "Microsoft.Extensions.Primitives")));

                Type entryT = asm.GetType("EvenBetterHandbook.Search.HandbookEntry", true);
                Type queryT = asm.GetType("EvenBetterHandbook.Search.HandbookQuery", true);
                Type indexT = asm.GetType("EvenBetterHandbook.Search.HandbookIndex", true);
                Type writerT = indexT.GetField("writer", BindingFlags.NonPublic | BindingFlags.Instance).FieldType;
                Emit("luceneContext", AssemblyLoadContext.GetLoadContext(writerT.Assembly)?.Name);
                Emit("luceneVersion", writerT.Assembly.GetName().Version);
                if (!string.IsNullOrEmpty(foreign))
                {
                    Emit("done", true);
                    return;
                }

                object Mk(string key, string title, string body, int order)
                {
                    object e = Activator.CreateInstance(entryT);
                    entryT.GetProperty("Key").SetValue(e, key);
                    entryT.GetProperty("Title").SetValue(e, title);
                    entryT.GetProperty("Body").SetValue(e, body);
                    entryT.GetProperty("Order").SetValue(e, order);
                    return e;
                }
                Array batch = Array.CreateInstance(entryT, 3);
                batch.SetValue(Mk("item-ingot-iron", "Iron ingot", "Smelted from iron ore", 0), 0);
                batch.SetValue(Mk("item-ore-iron", "Iron ore", "Mined; found in core samples", 1), 1);
                batch.SetValue(Mk("guide-smith", "Smithing", "Use an anvil and an ingot", 2), 2);
                using var index = (IDisposable)Activator.CreateInstance(indexT);
                indexT.GetMethod("Upsert").Invoke(index, new object[] { batch, 0L, true });
                foreach (string text in new[] { "ingot", "ore", "smithnig" })
                {
                    object q = Activator.CreateInstance(queryT);
                    queryT.GetProperty("Text").SetValue(q, text);
                    object r = text == "smithnig"
                        ? indexT.GetMethod("Suggest").Invoke(index, new object[] { q, 10 })
                        : indexT.GetMethod("Search").Invoke(index, new object[] { q, int.MaxValue, false });
                    var hits = (IEnumerable)r.GetType().GetProperty("Hits").GetValue(r);
                    Emit("search:" + text, r.GetType().GetProperty("Path").GetValue(r) + ":"
                        + string.Join(",", hits.Cast<object>().Select(h => h.GetType().GetProperty("Key").GetValue(h))));
                }
                Emit("done", true);
            }
        }

        public sealed class ProbeContext : AssemblyLoadContext
        {
            private static readonly HashSet<string> Trusted = new HashSet<string>(
                ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator)
                    .Select(Path.GetFileNameWithoutExtension).Where(n => n != null), StringComparer.OrdinalIgnoreCase);

            private readonly string[] probe;

            public ProbeContext(string game) : base("EvenBetterHandbook.ResolverProbe")
            {
                probe = new[] { game, Path.Combine(game, "Lib"), Path.Combine(game, "Mods") };
            }

            protected override Assembly Load(AssemblyName name)
            {
                if (name.Name == null || Trusted.Contains(name.Name))
                {
                    return null;
                }
                foreach (string dir in probe)
                {
                    string path = Path.Combine(dir, name.Name + ".dll");
                    if (File.Exists(path))
                    {
                        return LoadFromAssemblyPath(path);
                    }
                }
                return null;
            }
        }
        """;

    private const string ProbeScript = """
        param([string]$Mod, [string]$Game, [string]$Source, [string]$Foreign = '', [string]$ForeignIn = 'other')
        $ErrorActionPreference = 'Stop'
        Add-Type -Path $Source -IgnoreWarnings
        [EvenBetterHandbookResolverProbe]::Run($Mod, $Game, $Foreign, $ForeignIn)
        """;

    private static readonly Dictionary<string, Dictionary<string, string>> ProbeResults = new(StringComparer.Ordinal);
    private static readonly object ProbeGate = new();

    /// <summary>Where the foreign copies of the dependencies are loaded before EvenBetterHandbook in a probe run.</summary>
    private enum ForeignCopies
    {
        /// <summary>None: a clean process.</summary>
        None,

        /// <summary>In another mod's load context (not visible to the default binding): the resolver must ignore Lucene / J2N.</summary>
        OtherContext,

        /// <summary>In the default context, where the mod context's fallback binding finds them before the resolver: a shadow.</summary>
        DefaultContext,
    }

    /// <summary>The test host's own (NuGet) copies of Lucene.Net, J2N and Microsoft.Extensions.Primitives: the "other mod's" copies.</summary>
    private static string ForeignPaths() => string.Join(";", new[]
    {
        typeof(Lucene.Net.Index.IndexWriter).Assembly.Location,
        typeof(J2N.Character).Assembly.Location,
        typeof(Microsoft.Extensions.Primitives.StringValues).Assembly.Location,
    });

    /// <summary>
    /// Runs the probe once per scenario and test run (it compiles with Add-Type, a few seconds) and returns its PROBE key=value lines.
    /// </summary>
    private static Dictionary<string, string> Probe(ForeignCopies foreign = ForeignCopies.None)
    {
        lock (ProbeGate)
        {
            if (ProbeResults.TryGetValue(foreign.ToString(), out Dictionary<string, string>? cached))
            {
                return cached;
            }
            string mod = ModAssembly.FindModAssembly();
            string dir = Path.Combine(Path.GetTempPath(), "evenbetterhandbook-resolver-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string source = Path.Combine(dir, "Probe.cs");
                string script = Path.Combine(dir, "probe.ps1");
                File.WriteAllText(source, ProbeSource);
                File.WriteAllText(script, ProbeScript);

                var start = new ProcessStartInfo(PwshFactAttribute.PwshPath!)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-Mod", mod, "-Game", ModAssembly.GameDir, "-Source", source })
                {
                    start.ArgumentList.Add(arg);
                }
                if (foreign != ForeignCopies.None)
                {
                    foreach (string arg in new[] { "-Foreign", ForeignPaths(), "-ForeignIn", foreign == ForeignCopies.DefaultContext ? "default" : "other" })
                    {
                        start.ArgumentList.Add(arg);
                    }
                }
                using Process process = Process.Start(start)!;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
                {
                    process.Kill(entireProcessTree: true);
                    Assert.Fail("The resolver probe (pwsh) did not finish within 2 minutes.");
                }
                process.WaitForExit();
                var lines = stdout.Result.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("PROBE ", StringComparison.Ordinal));
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string line in lines)
                {
                    int eq = line.IndexOf('=');
                    result[line.Substring(6, eq - 6)] = line.Substring(eq + 1);
                }
                string error = stderr.Result.Trim();
                Assert.True(process.ExitCode == 0 && result.ContainsKey("done"),
                    $"The resolver probe failed (exit {process.ExitCode}): {(error.Length > 600 ? error.Substring(0, 600) + "..." : error)}");
                ProbeResults[foreign.ToString()] = result;
                return result;
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    [PwshFact]
    public void ModuleInitializerInstallsTheResolver()
    {
        Assert.Equal("True", Probe()["installed"]);
    }

    [PwshFact]
    public void EmbeddedNamesListTheFiveLuceneDependencies()
    {
        Assert.Equal(string.Join(",", ExpectedEmbedded), Probe()["embedded"]);
    }

    [PwshFact]
    public void TryLoadAllSucceedsWithoutFailureAndIsCached()
    {
        Dictionary<string, string> probe = Probe();
        Assert.Equal("True", probe["tryLoadAll"]);
        Assert.Equal("True", probe["tryLoadAllCached"]);
        Assert.Equal("<null>", probe["failure"]);
    }

    [PwshFact]
    public void LuceneLoadsIntoTheModsContextNotTheDefaultOne()
    {
        Dictionary<string, string> probe = Probe();
        string[] inContext = probe["ctxAssemblies"].Split(',');
        Assert.Contains("EvenBetterHandbook", inContext);
        foreach (string name in ExpectedEmbedded)
        {
            Assert.Contains(name, inContext);
        }
        Assert.Equal("", probe["defaultDeps"]);
        Assert.Equal(ProbeContextName, probe["luceneContext"]);
        Assert.Equal(typeof(Lucene.Net.Index.IndexWriter).Assembly.GetName().Version!.ToString(), probe["luceneVersion"]);
    }

    [PwshFact]
    public void SearchWorksThroughTheEmbeddedLucene()
    {
        Dictionary<string, string> probe = Probe();
        Assert.Equal("Lucene:item-ingot-iron,guide-smith", probe["search:ingot"]);
        Assert.Equal("Lucene:item-ore-iron,item-ingot-iron", probe["search:ore"]);
        Assert.Equal("Lucene:guide-smith", probe["search:smithnig"]);
    }

    [PwshFact]
    public void CleanProcessHasNoNoticesAndOnlyMicrosoftExtensionsAreShared()
    {
        Dictionary<string, string> probe = Probe();
        Assert.Equal("", probe["notices"]);
        Assert.Equal("Microsoft.Extensions.Configuration.Abstractions,Microsoft.Extensions.Primitives", probe["shared"]);
    }

    [PwshFact]
    public void ForeignLuceneAndJ2NInAnotherContextAreIgnoredWithANotice()
    {
        // Another mod loaded the same Lucene.NET 4.8 beta (AssemblyVersion 4.0.0.0) and J2N before EvenBetterHandbook: never reused.
        Dictionary<string, string> probe = Probe(ForeignCopies.OtherContext);
        Assert.Equal("EvenBetterHandbook.ProbeOtherMod", probe["foreign:Lucene.Net"]);
        Assert.Equal("EvenBetterHandbook.ProbeOtherMod", probe["foreign:J2N"]);
        Assert.Equal("True", probe["tryLoadAll"]);
        Assert.Equal("<null>", probe["failure"]);
        Assert.Equal(ProbeContextName, probe["luceneContext"]);
        string[] inContext = probe["ctxAssemblies"].Split(',');
        Assert.Contains("Lucene.Net", inContext);
        Assert.Contains("J2N", inContext);
        Assert.Contains("Lucene.Net.Analysis.Common", inContext);
        string[] notices = probe["notices"].Split(" | ");
        Assert.Contains(notices, n => n.Contains("another copy of Lucene.Net ", StringComparison.Ordinal) && n.Contains("it is ignored", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Contains("another copy of J2N ", StringComparison.Ordinal) && n.Contains("it is ignored", StringComparison.Ordinal));
    }

    [PwshFact]
    public void ForeignMicrosoftExtensionsOfASufficientVersionIsReusedWithANotice()
    {
        // The host's Microsoft.Extensions.Primitives is the version Lucene.NET was built against, so it satisfies the request.
        Dictionary<string, string> probe = Probe(ForeignCopies.OtherContext);
        Assert.Equal("EvenBetterHandbook.ProbeOtherMod", probe["foreign:Microsoft.Extensions.Primitives"]);
        Assert.DoesNotContain("Microsoft.Extensions.Primitives", probe["ctxAssemblies"].Split(','));
        Assert.Contains("Microsoft.Extensions.Configuration.Abstractions", probe["ctxAssemblies"].Split(','));
        string[] notices = probe["notices"].Split(" | ");
        Assert.Contains(notices, n => n.Contains("reusing the already loaded Microsoft.Extensions.Primitives ", StringComparison.Ordinal));
        Assert.Equal(3, notices.Length); // one per name: Lucene.Net, J2N, Microsoft.Extensions.Primitives
    }

    [PwshFact]
    public void ForeignCopyShadowingTheModsContextFailsTheDependencies()
    {
        // Copies in the default context win the mod context's fallback binding before the resolver runs: TryLoadAll must notice
        // that a non-shared name is bound to someone else's copy and turn the search off instead of mixing versions.
        Dictionary<string, string> probe = Probe(ForeignCopies.DefaultContext);
        Assert.Equal("Default", probe["foreign:Lucene.Net"]);
        Assert.Equal("False", probe["tryLoadAll"]);
        Assert.Equal("False", probe["tryLoadAllCached"]);
        Assert.Contains("in EvenBetterHandbook's load context is another mod's copy", probe["failure"]);
        Assert.Contains("the handbook search stays off", probe["failure"]);
        Assert.Equal("Default", probe["luceneContext"]);
    }

    [Theory]
    [InlineData("Microsoft.Extensions.Primitives", true)]
    [InlineData("Microsoft.Extensions.Configuration.Abstractions", true)]
    [InlineData("microsoft.extensions.primitives", true)]
    [InlineData("Microsoft.Extensions.", true)]
    [InlineData("Lucene.Net", false)]
    [InlineData("Lucene.Net.Analysis.Common", false)]
    [InlineData("J2N", false)]
    [InlineData("Microsoft.Extensions", false)]
    [InlineData("Microsoft.CSharp", false)]
    [InlineData(" Microsoft.Extensions.Primitives", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSharedOnlyForTheMicrosoftExtensionsPrefix(string? name, bool expected)
    {
        Assert.Equal("Microsoft.Extensions.", EmbeddedAssemblies.SharedPrefix);
        Assert.Equal(expected, EmbeddedAssemblies.IsShared(name));
    }

    [Theory]
    [InlineData("8.0.0.0", "8.0.0.0", true)]
    [InlineData("8.0.0.1", "8.0.0.0", true)]
    [InlineData("9.0.0.0", "8.0.0.0", true)]
    [InlineData("8.0.0.0", "8.0.0.1", false)]
    [InlineData("7.9.9.9", "8.0.0.0", false)]
    [InlineData("8.0", "8.0.0.0", false)] // Version(8,0) has undefined build/revision (-1), which sorts below 0
    [InlineData("8.0.0.0", null, true)]
    [InlineData(null, null, true)]
    [InlineData(null, "8.0.0.0", false)]
    public void IsAtLeastComparesVersionsNullRequestedAcceptsNullAvailableFails(string? available, string? requested, bool expected)
    {
        Version? a = available is null ? null : Version.Parse(available);
        Version? r = requested is null ? null : Version.Parse(requested);
        Assert.Equal(expected, EmbeddedAssemblies.IsAtLeast(a, r));
    }

    [Fact]
    public void NamesInIgnoresOtherResources()
    {
        // The test assembly embeds no EvenBetterHandbook.Deps.*.dll resources.
        Assert.Empty(EmbeddedAssemblies.NamesIn(typeof(EmbeddedAssembliesTests).Assembly));
        Assert.Throws<ArgumentNullException>(() => EmbeddedAssemblies.NamesIn(null!));
        Assert.Equal("EvenBetterHandbook.Deps.", EmbeddedAssemblies.ResourcePrefix);
    }
}

/// <summary>A fact that skips when PowerShell 7 (pwsh) is not available or the game install (needed to build the mod) is missing.</summary>
public sealed class PwshFactAttribute : FactAttribute
{
    public static readonly string? PwshPath = FindPwsh();

    public PwshFactAttribute()
    {
        if (PwshPath is null)
        {
            Skip = "PowerShell 7 (pwsh) not found on PATH: the embedded-resolver probe needs a separate process.";
        }
        else if (!File.Exists(ModAssembly.GameLibPath))
        {
            Skip = $"Vintage Story not installed: {ModAssembly.GameLibPath} missing (set VINTAGE_STORY to the game folder).";
        }
    }

    private static string? FindPwsh()
    {
        string exe = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
            }
        }
        string programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", exe);
        return File.Exists(programFiles) ? programFiles : null;
    }
}
