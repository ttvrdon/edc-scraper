using EdcScraper.Worker.Configuration;
using EdcScraper.Worker.Services;

namespace EdcScraper.Tests;

public sealed class FetchWindowCalculatorTests
{
    private const int Max = FetchOptions.MaxLookbackDays; // 30

    private static readonly DateTime Today = new(2024, 6, 15);

    [Fact]
    public void ExplicitLookback_UsesRangeEndingYesterday()
    {
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: null, lookbackDays: 3, lastFetchedDate: null, maxLookbackDays: Max);

        Assert.Equal(FetchWindowReason.ExplicitLookback, window.Reason);
        Assert.Equal(new DateTime(2024, 6, 14), window.LastDay); // yesterday
        Assert.Equal(new DateTime(2024, 6, 12), window.FirstDay); // 3 days inclusive
        Assert.Equal(3, window.DayCount);
        Assert.True(window.HasDays);
    }

    [Fact]
    public void ExplicitLookback_ClampsToMax()
    {
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: null, lookbackDays: 100, lastFetchedDate: null, maxLookbackDays: Max);

        Assert.Equal(Max, window.ClampedLookbackDays);
        Assert.Equal(Max, window.DayCount);
    }

    [Fact]
    public void ExplicitLookback_ClampsToOne()
    {
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: null, lookbackDays: 0, lastFetchedDate: null, maxLookbackDays: Max);

        Assert.Equal(1, window.ClampedLookbackDays);
        Assert.Equal(window.FirstDay, window.LastDay);
        Assert.Equal(1, window.DayCount);
    }

    [Fact]
    public void ExplicitLookback_WithLookbackFromDate_UsesHistoricalWindow()
    {
        // Fetch -30..-60 style: end date is explicit, not yesterday.
        var from = new DateTime(2024, 4, 30);
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: from, lookbackDays: 30, lastFetchedDate: null, maxLookbackDays: Max);

        Assert.Equal(from, window.LastDay);
        Assert.Equal(new DateTime(2024, 4, 1), window.FirstDay);
        Assert.Equal(30, window.DayCount);
    }

    [Fact]
    public void NoPreviousFetch_UsesFullHistoryWindow()
    {
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: null, lookbackDays: null, lastFetchedDate: null, maxLookbackDays: Max);

        Assert.Equal(FetchWindowReason.NoPreviousFetch, window.Reason);
        Assert.Equal(new DateTime(2024, 6, 14), window.LastDay);
        Assert.Equal(new DateTime(2024, 5, 16), window.FirstDay); // 30 days inclusive
        Assert.Equal(Max, window.DayCount);
    }

    [Fact]
    public void Resume_StartsDayAfterLastFetched()
    {
        var last = new DateTime(2024, 6, 10);
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: null, lookbackDays: null, lastFetchedDate: last, maxLookbackDays: Max);

        Assert.Equal(FetchWindowReason.Resume, window.Reason);
        Assert.Equal(new DateTime(2024, 6, 11), window.FirstDay);
        Assert.Equal(new DateTime(2024, 6, 14), window.LastDay);
        Assert.Equal(4, window.DayCount);
    }

    [Fact]
    public void Resume_NeverGoesBeforeEarliestAllowed()
    {
        var last = new DateTime(2023, 1, 1); // far in the past
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: null, lookbackDays: null, lastFetchedDate: last, maxLookbackDays: Max);

        Assert.Equal(new DateTime(2024, 5, 16), window.FirstDay); // clamped to earliest allowed
        Assert.Equal(Max, window.DayCount);
    }

    [Fact]
    public void Resume_WhenUpToDate_HasNoDays()
    {
        var last = new DateTime(2024, 6, 14); // yesterday already fetched
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: null, lookbackDays: null, lastFetchedDate: last, maxLookbackDays: Max);

        Assert.False(window.HasDays);
        Assert.Equal(0, window.DayCount);
    }

    [Fact]
    public void DefaultLookbackFromDate_IsYesterday()
    {
        var window = FetchWindowCalculator.Compute(
            today: Today, lookbackFromDate: null, lookbackDays: 1, lastFetchedDate: null, maxLookbackDays: Max);

        Assert.Equal(Today.AddDays(-1), window.LastDay);
    }
}
