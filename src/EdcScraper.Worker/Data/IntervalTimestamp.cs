namespace EdcScraper.Worker.Data;

/// <summary>
/// Converts an interval's wall-clock <c>Date</c> + <c>TimeFrom</c> into the indexed
/// unix epoch seconds value stored in the <c>Ts</c> column. The wall-clock time is
/// treated as UTC, matching the legacy <c>unixepoch(datetime(Date || ' ' || TimeFrom))</c>
/// backfill used by the migration.
/// </summary>
public static class IntervalTimestamp
{
    /// <summary>Returns unix epoch seconds for the given date and start time (treated as UTC).</summary>
    public static long ToUnixSeconds(DateTime date, TimeSpan timeFrom) =>
        new DateTimeOffset(DateTime.SpecifyKind(date.Date + timeFrom, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
