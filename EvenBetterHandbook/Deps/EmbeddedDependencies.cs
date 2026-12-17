using System.Runtime.CompilerServices;
using System.Threading;
using EvenBetterHandbook.Search;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.Deps;

/// <summary>
/// Lucene.NET and its dependencies ship INSIDE EvenBetterHandbook.dll as resources <c>EvenBetterHandbook.Deps.&lt;name&gt;.dll</c> (the mod must stay
/// one dll; EvenBetterHandbook.csproj target EvenBetterHandbookEmbedDependencies). The resolver (<see cref="EmbeddedAssemblies"/>) is
/// installed by the module initializer, i.e. before any EvenBetterHandbook type runs - and therefore before any Lucene-facing method can be JIT-compiled.
/// <para>
/// Code that uses EvenBetterHandbook.Search's Lucene types must first check <see cref="TryEnable"/> and keep those calls in separate
/// methods/classes, so a failed load only switches the handbook search off.
/// </para>
/// </summary>
internal static class EmbeddedDependencies
{
    private static ILogger? logger;
    private static int failureLogged;

    /// <summary>Installs the resolver as soon as the module loads. Never throws (a throwing module initializer kills the mod).</summary>
#pragma warning disable CA2255 // ModuleInitializer in a library: deliberate, the resolver must exist before any type of this module runs.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize()
    {
        try
        {
            EmbeddedAssemblies.Install(typeof(EmbeddedDependencies).Assembly);
        }
        catch
        {
            // Install never throws by contract; this is the module initializer's last line of defence.
        }
    }

    /// <summary>
    /// Binds the session logger (StartClientSide): logs the resolver state once and any later load failure once per process.
    /// Installs the resolver again if the module initializer did not (idempotent).
    /// </summary>
    internal static void Bind(ILogger log)
    {
        logger = log;
        Initialize();
        EmbeddedAssemblies.Failed -= OnFailed;
        EmbeddedAssemblies.Failed += OnFailed;
        EmbeddedAssemblies.Notice -= OnNotice;
        EmbeddedAssemblies.Notice += OnNotice;
        foreach (string notice in EmbeddedAssemblies.Notices)
        {
            OnNotice(notice);
        }
        if (EmbeddedAssemblies.Failure is { } earlier)
        {
            OnFailed(earlier);
        }
        else
        {
            log.Notification("[EvenBetterHandbook] Embedded dependencies: {0}", string.Join(", ", EmbeddedAssemblies.EmbeddedNames));
        }
    }

    /// <summary>
    /// Loads every embedded dependency once (cached). False: the handbook search stays off; the reason was logged once.
    /// </summary>
    internal static bool TryEnable()
    {
        try
        {
            return EmbeddedAssemblies.TryLoadAll();
        }
        catch (System.Exception ex)
        {
            OnFailed("EvenBetterHandbook: loading the embedded dependencies failed: " + ex);
            return false;
        }
    }

    /// <summary>Foreign copies ignored / reused: one Notification per message per process.</summary>
    private static void OnNotice(string message)
    {
        if (logger is { } log)
        {
            lock (NoticesLogged)
            {
                if (!NoticesLogged.Add(message))
                {
                    return;
                }
            }
            log.Notification("[EvenBetterHandbook] {0}", message);
        }
    }

    private static readonly System.Collections.Generic.HashSet<string> NoticesLogged = new(System.StringComparer.Ordinal);

    private static void OnFailed(string message)
    {
        // Before Bind there is no logger: Bind reports the recorded failure then.
        if (logger is { } log && Interlocked.Exchange(ref failureLogged, 1) == 0)
        {
            log.Error("[EvenBetterHandbook] {0} The Lucene handbook search is disabled for this session.", message);
        }
    }
}
