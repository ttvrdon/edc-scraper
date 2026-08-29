namespace EdcScraper.Worker.Services;

/// <summary>
/// Describes how the fetch window was selected, so callers can log an accurate message.
/// </summary>
public enum FetchWindowReason
{
    /// <summary>An explicit <c>LookbackDays</c> value was configured.</summary>
    ExplicitLookback,

    /// <summary>No previous fetch was recorded; the full history window is used.</summary>
    NoPreviousFetch,

    /// <summary>Resuming after the last successfully fetched day.</summary>
    Resume,
}

/// <summary>
/// The inclusive day range to fetch on a run, or an indication that the data is
/// already up to date.
/// </summary>
public readonly record struct FetchWindow(DateTime FirstDay, DateTime LastDay, FetchWindowReason Reason, int ClampedLookbackDays)
{
    /// <summary>True when there is at least one day to fetch (<see cref="FirstDay"/> &lt;= <see cref="LastDay"/>).</summary>
    public bool HasDays => FirstDay <= LastDay;

    /// <summary>Number of days in the inclusive window (0 when up to date).</summary>
    public int DayCount => HasDays ? (LastDay.Date - FirstDay.Date).Days + 1 : 0;
}

/// <summary>
/// Pure logic that decides which days to fetch, based on the configured fetch options
/// and the last successfully fetched date. Extracted from the worker so it can be
/// tested deterministically without a host or database.
/// </summary>
public static class FetchWindowCalculator
{
    /// <summary>
    /// Computes the inclusive fetch window.
    /// </summary>
    /// <param name="today">The reference "today" (only used when <paramref name="lookbackFromDate"/> is null).</param>
    /// <param name="lookbackFromDate">Optional explicit end date; defaults to yesterday relative to <paramref name="today"/>.</param>
    /// <param name="lookbackDays">Optional explicit number of days to fetch (clamped to 1..maxLookbackDays).</param>
    /// <param name="lastFetchedDate">The last successfully fetched date, or null when none.</param>
    /// <param name="maxLookbackDays">The maximum number of days that may be fetched in the past.</param>
    public static FetchWindow Compute(
        DateTime today,
        DateTime? lookbackFromDate,
        int? lookbackDays,
        DateTime? lastFetchedDate,
        int maxLookbackDays)
    {
        var lastDay = (lookbackFromDate ?? today.AddDays(-1)).Date;
        var earliestAllowed = lastDay.AddDays(-(maxLookbackDays - 1));

        if (lookbackDays.HasValue)
        {
            var clamped = Math.Clamp(lookbackDays.Value, 1, maxLookbackDays);
            var firstDay = lastDay.AddDays(-(clamped - 1));
            return new FetchWindow(firstDay, lastDay, FetchWindowReason.ExplicitLookback, clamped);
        }

        DateTime start;
        FetchWindowReason reason;
        if (lastFetchedDate is null)
        {
            start = earliestAllowed;
            reason = FetchWindowReason.NoPreviousFetch;
        }
        else
        {
            start = lastFetchedDate.Value.Date.AddDays(1);
            reason = FetchWindowReason.Resume;
        }

        // Never go further back than the allowed window.
        if (start < earliestAllowed)
            start = earliestAllowed;

        return new FetchWindow(start, lastDay, reason, maxLookbackDays);
    }
}
