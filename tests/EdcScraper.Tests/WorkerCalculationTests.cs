using EdcScraper.Worker.Configuration;
using EdcScraper.Worker.Data;

namespace EdcScraper.Tests;

public sealed class PricingOptionsTests
{
    [Fact]
    public void PriceFor_ReturnsPerEanPrice_WhenConfigured()
    {
        var options = new PricingOptions
        {
            DefaultCommodityPricePerKwh = 3.5m,
            Eans = { ["859182400000000001"] = 4.2m },
        };

        Assert.Equal(4.2m, options.PriceFor("859182400000000001"));
    }

    [Fact]
    public void PriceFor_FallsBackToDefault_WhenEanNotConfigured()
    {
        var options = new PricingOptions { DefaultCommodityPricePerKwh = 3.5m };

        Assert.Equal(3.5m, options.PriceFor("unknown"));
    }
}

public sealed class MonthlySummaryCalculatorTests
{
    private static readonly DateTime ComputedAt = new(2024, 6, 15, 10, 0, 0, DateTimeKind.Utc);

    private static MonthlyAggregate Aggregate(decimal inKwh, decimal outKwh, decimal sharedKwh) => new()
    {
        SharingGroupId = 42,
        Year = 2024,
        Month = 6,
        Ean = "859182400000000001",
        Kind = "Consumption",
        InKwh = inKwh,
        OutKwh = outKwh,
        SharedKwh = sharedKwh,
        IntervalCount = 96,
    };

    [Fact]
    public void Calculate_AppliesPriceAndCarriesAggregateFields()
    {
        var result = MonthlySummaryCalculator.Calculate(Aggregate(100m, 40m, 60m), 5m, ComputedAt);

        Assert.Equal(42, result.SharingGroupId);
        Assert.Equal(2024, result.Year);
        Assert.Equal(6, result.Month);
        Assert.Equal("859182400000000001", result.Ean);
        Assert.Equal("Consumption", result.Kind);
        Assert.Equal(100m, result.InKwh);
        Assert.Equal(40m, result.OutKwh);
        Assert.Equal(60m, result.SharedKwh);
        Assert.Equal(5m, result.PricePerKwh);
        Assert.Equal(96, result.IntervalCount);
        Assert.Equal(ComputedAt, result.ComputedAt);
    }

    [Fact]
    public void Calculate_ComputesSavingsAndNetworkPayment()
    {
        var result = MonthlySummaryCalculator.Calculate(Aggregate(100m, 40m, 60m), 5m, ComputedAt);

        Assert.Equal(300m, result.SavingsCzk);        // shared 60 * 5
        Assert.Equal(200m, result.NetworkPaymentCzk); // out 40 * 5
    }

    [Fact]
    public void Calculate_ComputesSavingsPercent()
    {
        var result = MonthlySummaryCalculator.Calculate(Aggregate(100m, 40m, 60m), 5m, ComputedAt);

        // shared / (shared + out) * 100 = 60 / 100 * 100
        Assert.Equal(60m, result.SavingsPercent);
    }

    [Fact]
    public void Calculate_SavingsPercentIsZero_WhenDenominatorIsZero()
    {
        var result = MonthlySummaryCalculator.Calculate(Aggregate(0m, 0m, 0m), 5m, ComputedAt);

        Assert.Equal(0m, result.SavingsPercent);
        Assert.Equal(0m, result.SavingsCzk);
        Assert.Equal(0m, result.NetworkPaymentCzk);
    }
}

public sealed class IntervalTimestampTests
{
    [Fact]
    public void ToUnixSeconds_TreatsWallClockAsUtc()
    {
        var date = new DateTime(2024, 6, 15);
        var timeFrom = new TimeSpan(10, 30, 0);

        var expected = new DateTimeOffset(2024, 6, 15, 10, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        Assert.Equal(expected, IntervalTimestamp.ToUnixSeconds(date, timeFrom));
    }

    [Fact]
    public void ToUnixSeconds_IgnoresTimeComponentOnDate()
    {
        var dateWithTime = new DateTime(2024, 6, 15, 23, 59, 0);
        var timeFrom = new TimeSpan(0, 15, 0);

        var expected = new DateTimeOffset(2024, 6, 15, 0, 15, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        Assert.Equal(expected, IntervalTimestamp.ToUnixSeconds(dateWithTime, timeFrom));
    }
}
