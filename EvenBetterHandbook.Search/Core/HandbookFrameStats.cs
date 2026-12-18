using System;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Frame-time statistics of a load window (<see cref="HandbookFrameSampler.Summarize"/>, <see cref="HandbookFrameStats.Summarize"/>).
/// </summary>
/// <param name="Count">Frames sampled.</param>
/// <param name="P50">Median frame time (ms, nearest rank).</param>
/// <param name="P95">95th percentile frame time (ms, nearest rank).</param>
/// <param name="P99">99th percentile frame time (ms, nearest rank).</param>
/// <param name="Max">Longest frame (ms).</param>
/// <param name="Over33">Frames longer than <see cref="HandbookFrameStats.SlowFrameMs"/> (strictly).</param>
/// <param name="Over50">Frames longer than <see cref="HandbookFrameStats.VerySlowFrameMs"/> (strictly).</param>
public readonly record struct HandbookFrameSummary(int Count, double P50, double P95, double P99, double Max, int Over33, int Over50);

/// <summary>Percentiles and slow-frame counts over frame-time samples (pure, allocation free).</summary>
public static class HandbookFrameStats
{
    /// <summary>A frame longer than this (ms) missed 30 fps.</summary>
    public const double SlowFrameMs = 33.0;

    /// <summary>A frame longer than this (ms) missed 20 fps.</summary>
    public const double VerySlowFrameMs = 50.0;

    /// <summary>
    /// The nearest-rank <paramref name="percentile"/> (0..100, clamped; NaN counts as 0) of <paramref name="sorted"/> (ascending): the
    /// value at rank <c>ceil(p / 100 * n)</c>, at least rank 1. 0 when there are no samples.
    /// </summary>
    public static double Percentile(ReadOnlySpan<float> sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }
        double p = double.IsNaN(percentile) ? 0 : Math.Clamp(percentile, 0, 100);
        int rank = (int)Math.Ceiling(p / 100.0 * sorted.Length);
        rank = Math.Clamp(rank, 1, sorted.Length);
        return sorted[rank - 1];
    }

    /// <summary>
    /// The summary of <paramref name="samples"/> (frame times in ms), which are SORTED IN PLACE (ascending). Every sample counts, also
    /// negative or non-finite ones (callers filter; <see cref="HandbookFrameSampler.Add"/> does).
    /// </summary>
    public static HandbookFrameSummary Summarize(Span<float> samples)
    {
        if (samples.Length == 0)
        {
            return default;
        }
        samples.Sort();
        int over33 = 0;
        int over50 = 0;
        for (int i = samples.Length - 1; i >= 0 && samples[i] > SlowFrameMs; i--)
        {
            over33++;
            if (samples[i] > VerySlowFrameMs)
            {
                over50++;
            }
        }
        ReadOnlySpan<float> sorted = samples;
        return new HandbookFrameSummary(samples.Length, Percentile(sorted, 50), Percentile(sorted, 95), Percentile(sorted, 99),
            samples[^1], over33, over50);
    }
}

/// <summary>
/// Collects frame times (ms) with negligible per-frame cost: running count / max / slow-frame counters plus a growing sample buffer
/// (doubling, so allocations are rare) for the percentiles, capped at <see cref="MaxStored"/> samples (later frames still count in
/// <see cref="Count"/>, max and the slow-frame counters, but not in the percentiles). Pure; not thread-safe (one thread adds).
/// </summary>
public sealed class HandbookFrameSampler
{
    /// <summary>Default initial buffer size (samples).</summary>
    public const int DefaultCapacity = 8192;

    /// <summary>Default <see cref="MaxStored"/>: about 4 MB of samples, enough for 180 s at over 5000 fps.</summary>
    public const int DefaultMaxStored = 1 << 20;

    private float[] samples;
    private int stored;
    private int count;
    private double max;
    private int over33;
    private int over50;

    /// <summary>A sampler starting with <paramref name="initialCapacity"/> slots (at least 16) keeping at most
    /// <paramref name="maxStored"/> samples (at least 1) for the percentiles.</summary>
    public HandbookFrameSampler(int initialCapacity = DefaultCapacity, int maxStored = DefaultMaxStored)
    {
        MaxStored = Math.Max(1, maxStored);
        samples = new float[Math.Clamp(initialCapacity, 16, Math.Max(16, MaxStored))];
    }

    /// <summary>The most samples kept for the percentiles.</summary>
    public int MaxStored { get; }

    /// <summary>Frames added (also those beyond <see cref="MaxStored"/>).</summary>
    public int Count => count;

    /// <summary>Samples kept for the percentiles.</summary>
    public int Stored => stored;

    /// <summary>Adds one frame time in ms; a negative or non-finite value is ignored.</summary>
    public void Add(double ms)
    {
        if (!double.IsFinite(ms) || ms < 0)
        {
            return;
        }
        count++;
        if (ms > max)
        {
            max = ms;
        }
        if (ms > HandbookFrameStats.SlowFrameMs)
        {
            over33++;
            if (ms > HandbookFrameStats.VerySlowFrameMs)
            {
                over50++;
            }
        }
        if (stored < MaxStored)
        {
            if (stored == samples.Length)
            {
                Array.Resize(ref samples, (int)Math.Min((long)samples.Length * 2, MaxStored));
            }
            samples[stored++] = (float)ms;
        }
    }

    /// <summary>
    /// The summary: count, max and slow-frame counts over every frame added, percentiles over the kept samples (sorted in place; adding
    /// afterwards is fine). All zero when nothing was added.
    /// </summary>
    public HandbookFrameSummary Summarize()
    {
        if (count == 0)
        {
            return default;
        }
        Span<float> kept = samples.AsSpan(0, stored);
        kept.Sort();
        ReadOnlySpan<float> sorted = kept;
        return new HandbookFrameSummary(count, HandbookFrameStats.Percentile(sorted, 50), HandbookFrameStats.Percentile(sorted, 95),
            HandbookFrameStats.Percentile(sorted, 99), max, over33, over50);
    }

    /// <summary>Forgets every sample (keeps the buffer).</summary>
    public void Clear()
    {
        stored = 0;
        count = 0;
        max = 0;
        over33 = 0;
        over50 = 0;
    }
}
