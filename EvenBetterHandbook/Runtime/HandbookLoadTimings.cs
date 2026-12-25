using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using EvenBetterHandbook.Core;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// Load-time measurement (config <c>LogLoadTimings</c>) for one game session, in either mode: <c>ebh</c> (EvenBetterHandbook builds the
/// handbook; <see cref="HandbookBuilder"/> / <see cref="HandbookSession"/> report their milestones) or <c>vanilla</c> (EvenBetterHandbook
/// is disabled; <see cref="Vanilla.VanillaLoadObserver"/> reports when vanilla's page load finished). The reference point is the
/// world's LevelFinalize, taken at the handbook's slot in it (vanilla's handler position: <see cref="MarkLevelFinalize"/> from
/// <see cref="Vanilla.HandbookEarlySetup"/> or the vanilla observer's prefix), else at this class's own LevelFinalize handler. From
/// then until the pages are ready (capped at <see cref="MaxWindowMs"/>) a renderer samples every frame's duration. Every line is a
/// <see cref="HandbookTimingFormat"/> line at Notification level (client-main.log). Measures only: nothing here changes the handbook,
/// and every entry point contains its failures (a warning once).
/// </summary>
internal sealed class HandbookLoadTimings : IRenderer
{
    public const string ModeEbh = "ebh";
    public const string ModeVanilla = "vanilla";

    public const string CacheOff = "off";
    public const string CachePending = "pending";
    public const string CacheCold = "cold";
    public const string CacheWarm = "warm";

    /// <summary>The build goes on from what an unfinished one saved (<see cref="HandbookStoreLoad.GoesOn"/>), whatever else the cache had.</summary>
    public const string CacheResumed = "resumed";

    /// <summary>The longest frame sampling window from LevelFinalize (ms).</summary>
    public const long MaxWindowMs = 180_000;

    private const string RendererName = "evenbetterhandbook-timings";

    private static HandbookLoadTimings? current;

    private readonly ICoreClientAPI capi;
    private readonly ILogger logger;
    private readonly string mode;
    private readonly string version;
    private readonly object gate = new();
    private readonly HashSet<string> reported = new(StringComparer.Ordinal);
    private readonly HandbookFrameSampler frames = new();
    private string cache;
    private long startTicks; // 0: LevelFinalize not reached yet (under gate)
    private int metricsBuild; // the build whose metrics are logged (under gate)
    private bool done; // ready / incomplete logged (under gate)
    private string endReason = "ready"; // under gate
    private long doneTicks; // when done was reached (Volatile; the renderer ends the window at its next frame)
    private volatile bool waiting;
    private bool sampling; // main thread
    private bool rendererRegistered; // main thread
    private long lastFrameTicks; // main thread
    private double firstFrameMs = double.NaN; // main thread
    private bool subscribed;
    private int warned;

    private HandbookLoadTimings(ICoreClientAPI capi, ILogger logger, string mode, string version, string cache)
    {
        this.capi = capi;
        this.logger = logger;
        this.mode = mode;
        this.version = version;
        this.cache = cache;
    }

    /// <summary>
    /// Whether the session should still report its progress (a LevelFinalize was reached and the pages are not ready yet). Cheap: one
    /// static read and one volatile read.
    /// </summary>
    public static bool Waiting => current is { waiting: true };

    public double RenderOrder => 0;

    public int RenderRange => 0;

    /// <summary>
    /// Starts measuring this game session (StartClientSide, main thread): subscribes to LevelFinalize (the fallback reference point) and
    /// LeftWorld. <paramref name="initialCache"/>: <see cref="CacheOff"/> or <see cref="CachePending"/>. Never throws.
    /// </summary>
    public static void Start(ICoreClientAPI capi, ILogger logger, string mode, string version, string initialCache)
    {
        Stop();
        var timings = new HandbookLoadTimings(capi, logger, mode, version, initialCache);
        try
        {
            capi.Event.LevelFinalize += timings.OnLevelFinalize;
            capi.Event.LeftWorld += timings.OnLeftWorld;
            timings.subscribed = true;
            current = timings;
            logger.Notification("[EvenBetterHandbook] load timings on (mode {0}): [EBH-Timing] lines follow from LevelFinalize.", mode);
        }
        catch (Exception ex)
        {
            timings.Warn(ex);
            timings.Unsubscribe();
        }
    }

    /// <summary>Ends measuring (the mod system's Dispose): the renderer and the event handlers go. Never throws.</summary>
    public static void Stop()
    {
        if (Interlocked.Exchange(ref current, null) is not { } timings)
        {
            return;
        }
        timings.waiting = false;
        timings.UnregisterRenderer();
        timings.Unsubscribe();
    }

    /// <summary>
    /// The reference point: the world's LevelFinalize reached the handbook's slot (main thread). Only the first call per game session
    /// counts; it logs <c>metric=levelFinalize</c> and starts the frame sampling. Never throws.
    /// </summary>
    public static void MarkLevelFinalize(string source) => current?.Mark(source);

    /// <summary>The index cache state for the following lines (<see cref="CacheWarm"/>, <see cref="CacheCold"/>, ...). Never throws.</summary>
    public static void SetCache(string state)
    {
        if (current is { } timings)
        {
            lock (timings.gate)
            {
                timings.cache = state;
            }
        }
    }

    /// <summary>
    /// Logs <paramref name="metric"/> of build <paramref name="build"/> once: <paramref name="sinceBuildMs"/> since that build started
    /// (null: none), <paramref name="pages"/> (null: none). Before the pages are ready a newer build takes over (its metrics are logged
    /// again; the summary script keeps the last value); afterwards only the ready build's metrics are logged. <paramref name="durationMs"/>:
    /// the time the measured work itself took (<c>durMs=</c>; null: left out). Any thread. Never throws.
    /// </summary>
    public static void Metric(int build, string metric, long? sinceBuildMs, int? pages, long? durationMs = null)
        => current?.Log(build, metric, sinceBuildMs, pages, end: null, durationMs);

    /// <summary>Logs the page index's counts (<c>metric=pageIndex</c>) of build <paramref name="build"/> once. Any thread. Never throws.</summary>
    public static void PageIndex(int build, long? sinceBuildMs, HandbookPageIndexCounts counts)
    {
        if (current is { } t)
        {
            t.Log(build, "pageIndex", sinceBuildMs, null, end: null, line: ms => HandbookTimingFormat.PageIndex(t.mode, t.version, t.cache, ms, sinceBuildMs, counts));
        }
    }

    /// <summary>Logs how much of build <paramref name="build"/> came from disk (<c>metric=resume</c>) once. Any thread. Never throws.</summary>
    public static void Resume(int build, long? sinceBuildMs, HandbookResumeCounts counts)
    {
        if (current is { } t)
        {
            t.Log(build, "resume", sinceBuildMs, null, end: null, line: ms => HandbookTimingFormat.Resume(t.mode, t.version, t.cache, ms, sinceBuildMs, counts));
        }
    }

    /// <summary>Whether load timings are measured in this game session (config <c>LogLoadTimings</c>). Cheap.</summary>
    public static bool Active => current is not null;

    /// <summary>Every page is ready (<c>metric=ready</c>, ends the frame window). Once per game session. Any thread. Never throws.</summary>
    public static void Ready(int build, long? sinceBuildMs, int? pages) => current?.Log(build, "ready", sinceBuildMs, pages, end: "ready");

    /// <summary>The build was settled after a failure (<c>metric=incomplete</c>, ends the frame window). Any thread. Never throws.</summary>
    public static void Incomplete(int build, long? sinceBuildMs, int? pages)
        => current?.Log(build, "incomplete", sinceBuildMs, pages, end: "incomplete");

    /// <summary>A measuring hook failed (logged once per game session as a warning). Never throws.</summary>
    public static void Failed(Exception ex) => current?.Warn(ex);

    private void Mark(string source)
    {
        try
        {
            lock (gate)
            {
                if (startTicks != 0)
                {
                    return;
                }
                startTicks = Stopwatch.GetTimestamp();
                waiting = true;
                Write(HandbookTimingFormat.Metric(mode, version, cache, "levelFinalize", 0, null, null, source));
            }
            frames.Clear();
            lastFrameTicks = 0;
            firstFrameMs = double.NaN;
            sampling = true;
            if (!rendererRegistered)
            {
                capi.Event.RegisterRenderer(this, EnumRenderStage.Before, RendererName);
                rendererRegistered = true;
            }
        }
        catch (Exception ex)
        {
            sampling = false;
            Warn(ex);
        }
    }

    private void Log(int build, string metric, long? sinceBuildMs, int? pages, string? end, long? durationMs = null,
        System.Func<long, string>? line = null)
    {
        try
        {
            lock (gate)
            {
                if (startTicks == 0)
                {
                    return;
                }
                if (done)
                {
                    if (build != metricsBuild || end is not null)
                    {
                        return;
                    }
                }
                else if (build > metricsBuild)
                {
                    metricsBuild = build;
                    reported.Clear();
                }
                else if (build < metricsBuild)
                {
                    return;
                }
                if (!reported.Add(metric))
                {
                    return;
                }
                long now = Stopwatch.GetTimestamp();
                Write(line is null
                    ? HandbookTimingFormat.Metric(mode, version, cache, metric, ToMs(now - startTicks), sinceBuildMs, pages, durationMs: durationMs)
                    : line(ToMs(now - startTicks)));
                if (end is not null)
                {
                    done = true;
                    waiting = false;
                    endReason = end;
                    Volatile.Write(ref doneTicks, now);
                }
            }
        }
        catch (Exception ex)
        {
            Warn(ex);
        }
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (!sampling)
        {
            return;
        }
        try
        {
            long now = Stopwatch.GetTimestamp();
            long start = Volatile.Read(ref startTicks);
            double frameMs = ToMsExact(now - (lastFrameTicks != 0 ? lastFrameTicks : start));
            if (lastFrameTicks == 0)
            {
                firstFrameMs = frameMs;
            }
            frames.Add(frameMs);
            lastFrameTicks = now;
            if (Volatile.Read(ref doneTicks) != 0)
            {
                string reason;
                lock (gate)
                {
                    reason = endReason;
                }
                EndWindow(now, reason, unregisterLater: true);
            }
            else if (ToMs(now - start) >= MaxWindowMs)
            {
                EndWindow(now, "cap", unregisterLater: true);
            }
        }
        catch (Exception ex)
        {
            sampling = false;
            Warn(ex);
        }
    }

    /// <summary>Logs the frame line and stops sampling. Main thread.</summary>
    private void EndWindow(long now, string reason, bool unregisterLater)
    {
        sampling = false;
        HandbookFrameSummary summary = frames.Summarize();
        lock (gate)
        {
            Write(HandbookTimingFormat.Frames(mode, version, cache, ToMs(now - startTicks), summary, firstFrameMs, reason));
        }
        if (unregisterLater)
        {
            // Not from inside the render loop that is calling this renderer.
            capi.Event.EnqueueMainThreadTask(UnregisterRenderer, "evenbetterhandbook-timings-end");
        }
        else
        {
            UnregisterRenderer();
        }
    }

    private void OnLevelFinalize() => Mark("event");

    private void OnLeftWorld()
    {
        try
        {
            waiting = false;
            if (sampling)
            {
                EndWindow(Stopwatch.GetTimestamp(), "left", unregisterLater: false);
            }
            else
            {
                UnregisterRenderer();
            }
        }
        catch (Exception ex)
        {
            Warn(ex);
        }
    }

    private void UnregisterRenderer()
    {
        if (!rendererRegistered)
        {
            return;
        }
        rendererRegistered = false;
        try
        {
            capi.Event.UnregisterRenderer(this, EnumRenderStage.Before);
        }
        catch (Exception ex)
        {
            Warn(ex);
        }
    }

    private void Unsubscribe()
    {
        if (!subscribed)
        {
            return;
        }
        subscribed = false;
        try
        {
            capi.Event.LevelFinalize -= OnLevelFinalize;
            capi.Event.LeftWorld -= OnLeftWorld;
        }
        catch (Exception)
        {
        }
    }

    private void Write(string line) => logger.Notification("{0}", line);

    private void Warn(Exception ex)
    {
        if (Interlocked.Exchange(ref warned, 1) == 0)
        {
            try
            {
                logger.Warning("[EvenBetterHandbook] load timing measurement failed (the handbook is not affected; timings may be missing): {0}", ex);
            }
            catch (Exception)
            {
            }
        }
    }

    private static long ToMs(long ticks) => ticks * 1000 / Stopwatch.Frequency;

    private static double ToMsExact(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    public void Dispose()
    {
    }
}
