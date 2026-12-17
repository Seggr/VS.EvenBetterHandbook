using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace EvenBetterHandbook.Search;

/// <summary>
/// Loads dependency assemblies embedded as manifest resources named <c>EvenBetterHandbook.Deps.&lt;simple name&gt;.dll</c> in a host
/// assembly (EvenBetterHandbook.dll embeds Lucene.NET and its dependencies this way: the mod must stay ONE dll).
/// <para>
/// <see cref="Install"/> hooks the host's <see cref="AssemblyLoadContext"/>.Resolving (and, as a fallback,
/// <see cref="AppDomain.AssemblyResolve"/> for requests from the host or the loaded dependencies). A request for an embedded name
/// gets the assembly this resolver already loaded, else:
/// <list type="bullet">
/// <item>Lucene.NET, its analyzers and J2N (every embedded name outside <see cref="SharedPrefix"/>): ALWAYS our embedded copy,
/// <c>LoadFromStream</c> into the host's context. A same-named copy loaded by someone else (another context, the AppDomain, another
/// mod) is never reused: every Lucene.NET 4.8 beta reports AssemblyVersion 4.0.0.0 (J2N 2.0.0.0), so versions say nothing about
/// compatibility. Its presence is reported once (<see cref="Notice"/>). <see cref="TryLoadAll"/> then checks that the host's context
/// binds each of these names to OUR copy; if a foreign copy shadows one there, the dependencies count as failed.</item>
/// <item><see cref="SharedPrefix"/> (Microsoft.Extensions.*): a copy already loaded in the host's context or the process is reused
/// only when its AssemblyVersion is at least the requested one; otherwise our embedded copy is loaded.</item>
/// </list>
/// Loads run outside the global lock, serialised per name. Never <c>Assembly.Load(byte[])</c>. Other names are left alone (null).
/// </para>
/// <para>
/// Must not reference any embedded type itself (JIT would need it before the resolver exists); install it before any code that
/// touches those types is JIT-compiled. Thread-safe; failures are recorded once in <see cref="Failure"/>, never thrown.
/// </para>
/// </summary>
public static class EmbeddedAssemblies
{
    /// <summary>Prefix of the embedded dependency resource names.</summary>
    public const string ResourcePrefix = "EvenBetterHandbook.Deps.";

    /// <summary>Embedded names with this prefix may reuse a copy already loaded elsewhere (version-checked); all others never do.</summary>
    public const string SharedPrefix = "Microsoft.Extensions.";

    private const string ResourceSuffix = ".dll";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Assembly> Loaded = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, object> NameGates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Noticed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> NoticeLog = new();
    private static Assembly? host;
    private static AssemblyLoadContext? context;
    private static HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    private static string? failure;
    private static bool? allLoaded;

    /// <summary>Raised once with the first failure message (from whichever thread hit it).</summary>
    public static event Action<string>? Failed;

    /// <summary>Raised once per name with an informational message (a foreign copy that was ignored or reused).</summary>
    public static event Action<string>? Notice;

    /// <summary>Every <see cref="Notice"/> message so far (for a logger bound later).</summary>
    public static IReadOnlyList<string> Notices
    {
        get
        {
            lock (Gate)
            {
                return NoticeLog.ToArray();
            }
        }
    }

    /// <summary>Whether <paramref name="simpleName"/> may reuse a copy loaded by someone else (<see cref="SharedPrefix"/>).</summary>
    public static bool IsShared(string? simpleName)
        => simpleName is not null && simpleName.StartsWith(SharedPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first load failure, or null.</summary>
    public static string? Failure
    {
        get
        {
            lock (Gate)
            {
                return failure;
            }
        }
    }

    /// <summary>Whether <see cref="Install"/> ran.</summary>
    public static bool IsInstalled
    {
        get
        {
            lock (Gate)
            {
                return host is not null;
            }
        }
    }

    /// <summary>The simple names embedded in the installed host (empty before <see cref="Install"/>).</summary>
    public static IReadOnlyList<string> EmbeddedNames
    {
        get
        {
            lock (Gate)
            {
                return names.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            }
        }
    }

    /// <summary>The simple names of the <c>EvenBetterHandbook.Deps.*.dll</c> resources in <paramref name="assembly"/>.</summary>
    public static IReadOnlyList<string> NamesIn(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetManifestResourceNames()
            .Where(r => r.StartsWith(ResourcePrefix, StringComparison.Ordinal) && r.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Substring(ResourcePrefix.Length, r.Length - ResourcePrefix.Length - ResourceSuffix.Length))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Hooks the resolver for <paramref name="hostAssembly"/>'s embedded dependencies. Idempotent for the same host; a second,
    /// different host is ignored (returns false). Never throws.
    /// </summary>
    public static bool Install(Assembly hostAssembly)
    {
        ArgumentNullException.ThrowIfNull(hostAssembly);
        lock (Gate)
        {
            if (host is not null)
            {
                return ReferenceEquals(host, hostAssembly);
            }
            try
            {
                AssemblyLoadContext? ctx = AssemblyLoadContext.GetLoadContext(hostAssembly);
                if (ctx is null)
                {
                    RecordFailure("EvenBetterHandbook: no AssemblyLoadContext for " + hostAssembly.GetName().Name);
                    return false;
                }
                host = hostAssembly;
                context = ctx;
                names = new HashSet<string>(NamesIn(hostAssembly), StringComparer.OrdinalIgnoreCase);
                ctx.Resolving += OnResolving;
                AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
                return true;
            }
            catch (Exception ex)
            {
                RecordFailure("EvenBetterHandbook: installing the dependency resolver failed: " + ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Loads every embedded dependency through the host's load context (so the regular binding runs first and the resolver second).
    /// The result is cached: true when all loaded, false (with <see cref="Failure"/>) otherwise or when not installed.
    /// </summary>
    public static bool TryLoadAll()
    {
        AssemblyLoadContext? ctx;
        string[] all;
        lock (Gate)
        {
            if (allLoaded is bool known)
            {
                return known;
            }
            if (context is null)
            {
                RecordFailure("EvenBetterHandbook: the dependency resolver is not installed.");
                return false;
            }
            ctx = context;
            all = names.ToArray();
        }

        bool ok = all.Length > 0;
        if (!ok)
        {
            RecordFailure("EvenBetterHandbook: the host assembly embeds no dependencies (" + ResourcePrefix + "*" + ResourceSuffix + ").");
        }
        foreach (string name in all)
        {
            try
            {
                Assembly bound = ctx.LoadFromAssemblyName(new AssemblyName(name));
                if (!IsShared(name))
                {
                    Assembly? ours;
                    lock (Gate)
                    {
                        Loaded.TryGetValue(name, out ours);
                    }
                    if (!ReferenceEquals(bound, ours))
                    {
                        // The host's context resolved the name without us: someone else's copy shadows ours there.
                        RecordFailure("EvenBetterHandbook: '" + name + "' in EvenBetterHandbook's load context is another mod's copy ("
                            + Describe(bound) + "), not EvenBetterHandbook's embedded one; the handbook search stays off to avoid a version mix.");
                        ok = false;
                    }
                }
            }
            catch (Exception ex)
            {
                RecordFailure("EvenBetterHandbook: loading embedded dependency '" + name + "' failed: " + ex.Message);
                ok = false;
            }
        }
        lock (Gate)
        {
            allLoaded ??= ok;
            return allLoaded.Value;
        }
    }

    private static Assembly? OnResolving(AssemblyLoadContext requester, AssemblyName name) => Resolve(name);

    private static Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
    {
        Assembly? requesting = args.RequestingAssembly;
        lock (Gate)
        {
            // Only for our own requests (or anonymous ones): never hand our copies to unrelated mods.
            if (requesting is not null && !ReferenceEquals(requesting, host) && !Loaded.Values.Contains(requesting))
            {
                return null;
            }
        }
        return Resolve(new AssemblyName(args.Name));
    }

    private static Assembly? Resolve(AssemblyName name)
    {
        string? simple = name.Name;
        if (simple is null)
        {
            return null;
        }
        Assembly hostAssembly;
        AssemblyLoadContext ctx;
        object? nameGate;
        lock (Gate)
        {
            if (host is null || context is null || !names.Contains(simple))
            {
                return null;
            }
            if (Loaded.TryGetValue(simple, out Assembly? done))
            {
                return done;
            }
            hostAssembly = host;
            ctx = context;
            if (!NameGates.TryGetValue(simple, out nameGate))
            {
                nameGate = new object();
                NameGates[simple] = nameGate;
            }
        }

        // Serialised per name, but never under the global lock: a load may raise Resolving again (another thread / name).
        lock (nameGate)
        {
            lock (Gate)
            {
                if (Loaded.TryGetValue(simple, out Assembly? done))
                {
                    return done;
                }
            }
            try
            {
                Assembly? assembly = IsShared(simple) ? FindShared(ctx, simple, name.Version) : null;
                if (assembly is null)
                {
                    if (!IsShared(simple))
                    {
                        ReportForeignCopies(simple);
                    }
                    using Stream? stream = hostAssembly.GetManifestResourceStream(ResourcePrefix + simple + ResourceSuffix);
                    if (stream is null)
                    {
                        RecordFailure("EvenBetterHandbook: embedded dependency resource for '" + simple + "' is missing.");
                        return null;
                    }
                    assembly = ctx.LoadFromStream(stream);
                }
                lock (Gate)
                {
                    Loaded[simple] = assembly;
                }
                return assembly;
            }
            catch (Exception ex)
            {
                RecordFailure("EvenBetterHandbook: loading embedded dependency '" + simple + "' failed: " + ex);
                return null;
            }
        }
    }

    /// <summary>
    /// A Microsoft.Extensions.* copy already loaded in the host's context or the process whose AssemblyVersion is at least
    /// <paramref name="requested"/> (null = any), or null. The version check applies to both places.
    /// </summary>
    private static Assembly? FindShared(AssemblyLoadContext ctx, string simple, Version? requested)
    {
        foreach (Assembly a in ctx.Assemblies.Concat(AppDomain.CurrentDomain.GetAssemblies()))
        {
            AssemblyName n = a.GetName();
            if (string.Equals(n.Name, simple, StringComparison.OrdinalIgnoreCase) && !a.IsDynamic && IsAtLeast(n.Version, requested))
            {
                AddNotice(simple, "EvenBetterHandbook: reusing the already loaded " + Describe(a) + " for the handbook search.");
                return a;
            }
        }
        return null;
    }

    /// <summary>Whether <paramref name="available"/> satisfies <paramref name="requested"/> (null requested: anything; null available: no).</summary>
    public static bool IsAtLeast(Version? available, Version? requested)
        => requested is null || (available is not null && available >= requested);

    /// <summary>Reports (once per name) a same-named non-shared dependency loaded by someone else, which is ignored.</summary>
    private static void ReportForeignCopies(string simple)
    {
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(a.GetName().Name, simple, StringComparison.OrdinalIgnoreCase))
            {
                AddNotice(simple, "EvenBetterHandbook: another copy of " + Describe(a) + " is loaded (another mod?); it is ignored, the handbook "
                    + "search loads its own embedded copy.");
                return;
            }
        }
    }

    private static string Describe(Assembly a)
    {
        string location;
        try
        {
            location = string.IsNullOrEmpty(a.Location) ? "in memory" : a.Location;
        }
        catch (Exception)
        {
            location = "unknown location";
        }
        string contextName;
        try
        {
            contextName = AssemblyLoadContext.GetLoadContext(a)?.Name ?? "?";
        }
        catch (Exception)
        {
            contextName = "?";
        }
        return a.GetName().Name + " " + a.GetName().Version + " (" + location + ", context '" + contextName + "')";
    }

    private static void AddNotice(string simple, string message)
    {
        Action<string>? handler;
        lock (Gate)
        {
            if (!Noticed.Add(simple))
            {
                return;
            }
            NoticeLog.Add(message);
            handler = Notice;
        }
        try
        {
            handler?.Invoke(message);
        }
        catch
        {
            // A logging callback must not break assembly resolution.
        }
    }

    private static void RecordFailure(string message)
    {
        Action<string>? handler = null;
        lock (Gate)
        {
            if (failure is null)
            {
                failure = message;
                handler = Failed;
            }
        }
        try
        {
            handler?.Invoke(message);
        }
        catch
        {
            // A logging callback must not break assembly resolution.
        }
    }
}
