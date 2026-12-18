namespace EvenBetterHandbook.Core;

/// <summary>
/// When EvenBetterHandbook's own window re-filters its list after the session changed (pure). Re-filtering runs the search over every
/// page, so while a build runs (the session changes every 250 ms) it is throttled to <see cref="BuildingIntervalMs"/>; a phase change,
/// a bookmark change and the end of the build (the phase changes to ready) re-filter at once; afterwards <see cref="IdleIntervalMs"/>.
/// Tab and search text changes re-filter directly (not through this policy).
/// </summary>
public static class HandbookRefilter
{
    /// <summary>Least time between re-filters while the build runs (ms).</summary>
    public const long BuildingIntervalMs = 2000;

    /// <summary>Least time between re-filters when no build runs (ms).</summary>
    public const long IdleIntervalMs = 500;

    /// <summary>
    /// Whether to re-filter now. <paramref name="changed"/>: the session's revision changed since the last filter;
    /// <paramref name="phaseChanged"/>: the build status phase differs from the last filter's; <paramref name="bookmarksChanged"/>: the
    /// bookmarks changed; <paramref name="building"/>: a build runs; <paramref name="sinceLastMs"/>: time since the last filter.
    /// </summary>
    public static bool Due(bool changed, bool phaseChanged, bool bookmarksChanged, bool building, long sinceLastMs)
    {
        if (phaseChanged || bookmarksChanged)
        {
            return true;
        }
        if (!changed)
        {
            return false;
        }
        return sinceLastMs >= (building ? BuildingIntervalMs : IdleIntervalMs);
    }
}
