namespace EdcScraper.Worker.Data;

/// <summary>
/// One row per 15-minute interval per EAN. Primary key is
/// (Date, TimeFrom, Ean) so re-runs upsert instead of duplicating.
/// </summary>
public sealed class EnergyIntervalRow
{
    public int SharingGroupId { get; init; }
    public DateTime Date { get; init; }
    public TimeSpan TimeFrom { get; init; }
    public TimeSpan TimeTo { get; init; }
    public string Ean { get; init; } = string.Empty;
    public string? Suffix { get; init; }
    public string Kind { get; init; } = string.Empty;
    public decimal In { get; init; }
    public decimal Out { get; init; }
    public decimal Shared { get; init; }
    public DateTime FetchedAt { get; init; }
}

/// <summary>
/// One aggregated row per day per sharing group. Primary key is
/// (Date, SharingGroupId).
/// </summary>
public sealed class DailySummaryRow
{
    public int SharingGroupId { get; init; }
    public DateTime Date { get; init; }
    public decimal TotalProducedToGrid { get; init; }
    public decimal TotalSoldToProvider { get; init; }
    public decimal TotalSharedProduction { get; init; }
    public decimal TotalConsumedFromGrid { get; init; }
    public decimal TotalTakenFromGrid { get; init; }
    public decimal TotalSharedConsumption { get; init; }
    public int IntervalCount { get; init; }
    public DateTime FetchedAt { get; init; }
}

/// <summary>
/// Tracks the last successful fetch for a sharing group so that subsequent runs
/// can resume and fetch only the missing days.
/// </summary>
public sealed class FetchStateRow
{
    public int SharingGroupId { get; init; }

    /// <summary>The most recent day (date) that was successfully fetched and stored.</summary>
    public DateTime LastFetchedDate { get; init; }

    /// <summary>UTC timestamp of when the last successful fetch completed.</summary>
    public DateTime LastFetchedAt { get; init; }
}

/// <summary>
/// Raw per-EAN monthly aggregate computed from <c>EnergyIntervals</c> (before pricing).
/// </summary>
public sealed class MonthlyAggregate
{
    public int SharingGroupId { get; init; }
    public int Year { get; init; }
    public int Month { get; init; }
    public string Ean { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public decimal InKwh { get; init; }
    public decimal OutKwh { get; init; }
    public decimal SharedKwh { get; init; }
    public int IntervalCount { get; init; }
}

/// <summary>
/// Per-EAN monthly summary with commodity pricing applied. Primary key is
/// (Year, Month, Ean, SharingGroupId). Recomputed from daily interval data on every run.
/// </summary>
public sealed class MonthlySummaryRow
{
    public int SharingGroupId { get; init; }
    public int Year { get; init; }
    public int Month { get; init; }
    public string Ean { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;

    /// <summary>Total IN energy in kWh (consumption: consumed from grid; production: sent to grid).</summary>
    public decimal InKwh { get; init; }

    /// <summary>Total OUT energy in kWh (consumption: taken from grid; production: sold to provider).</summary>
    public decimal OutKwh { get; init; }

    /// <summary>Total shared energy in kWh (consumption: covered by sharing; production: provided to group).</summary>
    public decimal SharedKwh { get; init; }

    /// <summary>Commodity price in CZK per kWh applied to this EAN.</summary>
    public decimal PricePerKwh { get; init; }

    /// <summary>Money saved thanks to sharing: <c>SharedKwh * PricePerKwh</c>.</summary>
    public decimal SavingsCzk { get; init; }

    /// <summary>Commodity cost still paid for energy taken from the grid: <c>OutKwh * PricePerKwh</c>.</summary>
    public decimal NetworkPaymentCzk { get; init; }

    /// <summary>Share of consumption covered by sharing in percent: <c>SharedKwh / (SharedKwh + OutKwh) * 100</c>.</summary>
    public decimal SavingsPercent { get; init; }

    public int IntervalCount { get; init; }
    public DateTime ComputedAt { get; init; }
}
