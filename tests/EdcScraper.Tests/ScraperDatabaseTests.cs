using EdcScraper.Worker.Configuration;
using EdcScraper.Worker.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace EdcScraper.Tests;

public sealed class ScraperDatabaseTests : IDisposable
{
    private readonly string _dbPath;
    private readonly ScraperDatabase _database;

    public ScraperDatabaseTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"edc-test-{Guid.NewGuid():N}.db");
        _database = new ScraperDatabase(Options.Create(new DatabaseOptions { Path = _dbPath }));
    }

    private static EnergyIntervalRow Interval(
        DateTime date, TimeSpan from, string ean, string kind,
        decimal @in, decimal @out, decimal shared, DateTime fetchedAt) => new()
    {
        SharingGroupId = 42,
        Date = date,
        TimeFrom = from,
        TimeTo = from + TimeSpan.FromMinutes(15),
        Ean = ean,
        Suffix = null,
        Kind = kind,
        In = @in,
        Out = @out,
        Shared = shared,
        FetchedAt = fetchedAt,
    };

    private SqliteConnection OpenRaw()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString());
        connection.Open();
        return connection;
    }

    [Fact]
    public async Task InitializeAsync_CreatesExpectedTables()
    {
        await _database.InitializeAsync();

        using var connection = OpenRaw();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;";
        var tables = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            tables.Add(reader.GetString(0));

        Assert.Contains("EnergyIntervals", tables);
        Assert.Contains("DailySummaries", tables);
        Assert.Contains("MonthlySummaries", tables);
        Assert.Contains("FetchState", tables);
    }

    [Fact]
    public async Task UpsertIntervals_SetsTsColumn()
    {
        await _database.InitializeAsync();

        var date = new DateTime(2024, 6, 1);
        var from = new TimeSpan(10, 0, 0);
        await _database.UpsertIntervalsAsync(new[]
        {
            Interval(date, from, "EAN1", "Consumption", 1m, 2m, 3m, DateTime.UtcNow),
        });

        using var connection = OpenRaw();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Ts FROM EnergyIntervals WHERE Ean = 'EAN1';";
        var ts = (long)command.ExecuteScalar()!;

        Assert.Equal(IntervalTimestamp.ToUnixSeconds(date, from), ts);
    }

    [Fact]
    public async Task UpsertIntervals_IsIdempotent_OnSamePrimaryKey()
    {
        await _database.InitializeAsync();

        var date = new DateTime(2024, 6, 1);
        var from = new TimeSpan(10, 0, 0);

        await _database.UpsertIntervalsAsync(new[]
        {
            Interval(date, from, "EAN1", "Consumption", 1m, 2m, 3m, DateTime.UtcNow),
        });
        // Re-run with updated values (same Date, TimeFrom, Ean).
        await _database.UpsertIntervalsAsync(new[]
        {
            Interval(date, from, "EAN1", "Consumption", 10m, 20m, 30m, DateTime.UtcNow),
        });

        using var connection = OpenRaw();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*), MAX(\"In\") FROM EnergyIntervals WHERE Ean = 'EAN1';";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));      // single row, not duplicated
        Assert.Equal(10d, reader.GetDouble(1));   // updated value
    }

    [Fact]
    public async Task GetMonthlyAggregates_SumsPerEanAndKind()
    {
        await _database.InitializeAsync();

        var day1 = new DateTime(2024, 6, 1);
        var day2 = new DateTime(2024, 6, 2);
        var fetchedAt = DateTime.UtcNow;

        await _database.UpsertIntervalsAsync(new[]
        {
            Interval(day1, new TimeSpan(0, 0, 0), "EAN1", "Consumption", 1m, 2m, 3m, fetchedAt),
            Interval(day1, new TimeSpan(0, 15, 0), "EAN1", "Consumption", 1m, 2m, 3m, fetchedAt),
            Interval(day2, new TimeSpan(0, 0, 0), "EAN1", "Consumption", 1m, 2m, 3m, fetchedAt),
            Interval(day1, new TimeSpan(0, 0, 0), "EAN2", "Production", 5m, 6m, 7m, fetchedAt),
        });

        var aggregates = await _database.GetMonthlyAggregatesAsync(42, 2024, 6);

        Assert.Equal(2, aggregates.Count);

        var ean1 = aggregates.Single(a => a.Ean == "EAN1");
        Assert.Equal(2024, ean1.Year);
        Assert.Equal(6, ean1.Month);
        Assert.Equal("Consumption", ean1.Kind);
        Assert.Equal(3d, (double)ean1.InKwh, 3);
        Assert.Equal(6d, (double)ean1.OutKwh, 3);
        Assert.Equal(9d, (double)ean1.SharedKwh, 3);
        Assert.Equal(3, ean1.IntervalCount);

        var ean2 = aggregates.Single(a => a.Ean == "EAN2");
        Assert.Equal("Production", ean2.Kind);
        Assert.Equal(1, ean2.IntervalCount);
    }

    [Fact]
    public async Task GetMonthlyAggregates_ExcludesOtherMonths()
    {
        await _database.InitializeAsync();
        var fetchedAt = DateTime.UtcNow;

        await _database.UpsertIntervalsAsync(new[]
        {
            Interval(new DateTime(2024, 6, 30), new TimeSpan(23, 45, 0), "EAN1", "Consumption", 1m, 1m, 1m, fetchedAt),
            Interval(new DateTime(2024, 7, 1), new TimeSpan(0, 0, 0), "EAN1", "Consumption", 1m, 1m, 1m, fetchedAt),
        });

        var june = await _database.GetMonthlyAggregatesAsync(42, 2024, 6);

        var ean1 = Assert.Single(june);
        Assert.Equal(1, ean1.IntervalCount);
    }

    [Fact]
    public async Task FetchState_RoundTrips()
    {
        await _database.InitializeAsync();

        Assert.Null(await _database.GetLastFetchedDateAsync(42));

        await _database.UpsertFetchStateAsync(new FetchStateRow
        {
            SharingGroupId = 42,
            LastFetchedDate = new DateTime(2024, 6, 10),
            LastFetchedAt = DateTime.UtcNow,
        });

        Assert.Equal(new DateTime(2024, 6, 10), await _database.GetLastFetchedDateAsync(42));

        // Upsert updates the same row.
        await _database.UpsertFetchStateAsync(new FetchStateRow
        {
            SharingGroupId = 42,
            LastFetchedDate = new DateTime(2024, 6, 12),
            LastFetchedAt = DateTime.UtcNow,
        });

        Assert.Equal(new DateTime(2024, 6, 12), await _database.GetLastFetchedDateAsync(42));
    }

    [Fact]
    public async Task UpsertMonthlySummary_IsIdempotent()
    {
        await _database.InitializeAsync();

        var aggregate = new MonthlyAggregate
        {
            SharingGroupId = 42,
            Year = 2024,
            Month = 6,
            Ean = "EAN1",
            Kind = "Consumption",
            InKwh = 100m,
            OutKwh = 40m,
            SharedKwh = 60m,
            IntervalCount = 96,
        };

        await _database.UpsertMonthlySummaryAsync(MonthlySummaryCalculator.Calculate(aggregate, 5m, DateTime.UtcNow));
        await _database.UpsertMonthlySummaryAsync(MonthlySummaryCalculator.Calculate(aggregate, 6m, DateTime.UtcNow));

        using var connection = OpenRaw();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*), MAX(SavingsCzk) FROM MonthlySummaries WHERE Ean = 'EAN1';";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));       // single row
        Assert.Equal(360d, reader.GetDouble(1), 3); // 60 * 6 after re-price
    }

    [Fact]
    public async Task GetDistinctMonths_ReturnsChronologicalMonths()
    {
        await _database.InitializeAsync();
        var fetchedAt = DateTime.UtcNow;

        await _database.UpsertIntervalsAsync(new[]
        {
            Interval(new DateTime(2024, 5, 31), new TimeSpan(0, 0, 0), "EAN1", "Consumption", 1m, 1m, 1m, fetchedAt),
            Interval(new DateTime(2024, 6, 1), new TimeSpan(0, 0, 0), "EAN1", "Consumption", 1m, 1m, 1m, fetchedAt),
            Interval(new DateTime(2024, 6, 2), new TimeSpan(0, 0, 0), "EAN1", "Consumption", 1m, 1m, 1m, fetchedAt),
            Interval(new DateTime(2024, 7, 15), new TimeSpan(0, 0, 0), "EAN1", "Consumption", 1m, 1m, 1m, fetchedAt),
        });

        var months = await _database.GetDistinctMonthsAsync(42);

        Assert.Equal(new[] { (2024, 5), (2024, 6), (2024, 7) }, months);
    }

    [Fact]
    public async Task CountMonthlySummaries_ReflectsStoredRows()
    {
        await _database.InitializeAsync();

        Assert.Equal(0, await _database.CountMonthlySummariesAsync(42));

        await _database.UpsertMonthlySummaryAsync(MonthlySummaryCalculator.Calculate(
            new MonthlyAggregate
            {
                SharingGroupId = 42,
                Year = 2024,
                Month = 6,
                Ean = "EAN1",
                Kind = "Consumption",
                InKwh = 1m,
                OutKwh = 1m,
                SharedKwh = 1m,
                IntervalCount = 1,
            },
            5m, DateTime.UtcNow));

        Assert.Equal(1, await _database.CountMonthlySummariesAsync(42));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (File.Exists(_dbPath))
                File.Delete(_dbPath);
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp database file.
        }
    }
}
