namespace EdcScraper.Worker.Data;

/// <summary>
/// Pure calculation that turns a raw <see cref="MonthlyAggregate"/> plus a commodity
/// price into a priced <see cref="MonthlySummaryRow"/> (savings, network payment,
/// savings percentage). Kept separate from persistence so it can be unit tested.
/// </summary>
public static class MonthlySummaryCalculator
{
    /// <summary>Applies the given price per kWh to an aggregate and computes the priced summary.</summary>
    public static MonthlySummaryRow Calculate(MonthlyAggregate aggregate, decimal pricePerKwh, DateTime computedAt)
    {
        var denominator = aggregate.SharedKwh + aggregate.OutKwh;
        var savingsPercent = denominator > 0
            ? aggregate.SharedKwh / denominator * 100m
            : 0m;

        return new MonthlySummaryRow
        {
            SharingGroupId = aggregate.SharingGroupId,
            Year = aggregate.Year,
            Month = aggregate.Month,
            Ean = aggregate.Ean,
            Kind = aggregate.Kind,
            InKwh = aggregate.InKwh,
            OutKwh = aggregate.OutKwh,
            SharedKwh = aggregate.SharedKwh,
            PricePerKwh = pricePerKwh,
            SavingsCzk = aggregate.SharedKwh * pricePerKwh,
            NetworkPaymentCzk = aggregate.OutKwh * pricePerKwh,
            SavingsPercent = savingsPercent,
            IntervalCount = aggregate.IntervalCount,
            ComputedAt = computedAt,
        };
    }
}
