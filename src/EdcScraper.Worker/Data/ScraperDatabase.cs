using Dapper;
using EdcScraper.Worker.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace EdcScraper.Worker.Data;

/// <summary>
/// SQLite persistence layer (Dapper + Microsoft.Data.Sqlite).
/// Ensures the schema exists and upserts interval rows and daily summaries.
/// </summary>
public sealed class ScraperDatabase
{
    private readonly string _connectionString;

    public ScraperDatabase(IOptions<DatabaseOptions> options)
    {
        var path = options.Value.Path;
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Database:Path is not configured.");

        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>Creates the tables and indexes if they do not already exist.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = OpenConnection();

        const string schema = """
            CREATE TABLE IF NOT EXISTS EnergyIntervals (
                SharingGroupId  INTEGER NOT NULL,
                Date            TEXT    NOT NULL,
                TimeFrom        TEXT    NOT NULL,
                TimeTo          TEXT    NOT NULL,
                Ts              INTEGER NOT NULL DEFAULT 0,
                Ean             TEXT    NOT NULL,
                Suffix          TEXT    NULL,
                Kind            TEXT    NOT NULL,
                "In"            REAL    NOT NULL,
                "Out"           REAL    NOT NULL,
                Shared          REAL    NOT NULL,
                FetchedAt       TEXT    NOT NULL,
                PRIMARY KEY (Date, TimeFrom, Ean)
            );

            CREATE INDEX IF NOT EXISTS IX_EnergyIntervals_Group_Date
                ON EnergyIntervals (SharingGroupId, Date);

            CREATE TABLE IF NOT EXISTS DailySummaries (
                SharingGroupId          INTEGER NOT NULL,
                Date                    TEXT    NOT NULL,
                TotalProducedToGrid     REAL    NOT NULL,
                TotalSoldToProvider     REAL    NOT NULL,
                TotalSharedProduction   REAL    NOT NULL,
                TotalConsumedFromGrid   REAL    NOT NULL,
                TotalTakenFromGrid      REAL    NOT NULL,
                TotalSharedConsumption  REAL    NOT NULL,
                IntervalCount           INTEGER NOT NULL,
                FetchedAt               TEXT    NOT NULL,
                PRIMARY KEY (Date, SharingGroupId)
            );

            CREATE TABLE IF NOT EXISTS MonthlySummaries (
                SharingGroupId    INTEGER NOT NULL,
                Year              INTEGER NOT NULL,
                Month             INTEGER NOT NULL,
                Ean               TEXT    NOT NULL,
                Kind              TEXT    NOT NULL,
                InKwh             REAL    NOT NULL,
                OutKwh            REAL    NOT NULL,
                SharedKwh         REAL    NOT NULL,
                PricePerKwh       REAL    NOT NULL,
                SavingsCzk        REAL    NOT NULL,
                NetworkPaymentCzk REAL    NOT NULL,
                SavingsPercent    REAL    NOT NULL,
                IntervalCount     INTEGER NOT NULL,
                ComputedAt        TEXT    NOT NULL,
                PRIMARY KEY (Year, Month, Ean, SharingGroupId)
            );

            CREATE TABLE IF NOT EXISTS FetchState (
                SharingGroupId  INTEGER NOT NULL,
                LastFetchedDate TEXT    NOT NULL,
                LastFetchedAt   TEXT    NOT NULL,
                PRIMARY KEY (SharingGroupId)
            );
            """;

        await connection.ExecuteAsync(new CommandDefinition(schema, cancellationToken: cancellationToken));

        // Migration: add the indexed Ts (unix epoch seconds) column to pre-existing
        // databases and backfill it from Date + TimeFrom (wall-clock treated as UTC,
        // matching the legacy `unixepoch(datetime(Date || ' ' || TimeFrom))`).
        var columns = await connection.QueryAsync<string>(
            new CommandDefinition("SELECT name FROM pragma_table_info('EnergyIntervals');",
                cancellationToken: cancellationToken));

        if (!columns.Contains("Ts", StringComparer.OrdinalIgnoreCase))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "ALTER TABLE EnergyIntervals ADD COLUMN Ts INTEGER NOT NULL DEFAULT 0;",
                cancellationToken: cancellationToken));
        }

        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE EnergyIntervals SET Ts = unixepoch(datetime(Date || ' ' || TimeFrom)) WHERE Ts = 0;",
            cancellationToken: cancellationToken));

        const string indexes = """
            CREATE INDEX IF NOT EXISTS IX_EnergyIntervals_Ts       ON EnergyIntervals (Ts);
            CREATE INDEX IF NOT EXISTS IX_EnergyIntervals_Ean_Ts   ON EnergyIntervals (Ean, Ts);
            CREATE INDEX IF NOT EXISTS IX_EnergyIntervals_Kind_Ts  ON EnergyIntervals (Kind, Ts);
            """;

        await connection.ExecuteAsync(new CommandDefinition(indexes, cancellationToken: cancellationToken));
    }

    /// <summary>Upserts all interval rows for a day inside a single transaction.</summary>
    public async Task UpsertIntervalsAsync(
        IReadOnlyCollection<EnergyIntervalRow> rows,
        CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0)
            return;

        await using var connection = OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        const string sql = """
            INSERT INTO EnergyIntervals
                (SharingGroupId, Date, TimeFrom, TimeTo, Ts, Ean, Suffix, Kind, "In", "Out", Shared, FetchedAt)
            VALUES
                (@SharingGroupId, @Date, @TimeFrom, @TimeTo, @Ts, @Ean, @Suffix, @Kind, @In, @Out, @Shared, @FetchedAt)
            ON CONFLICT (Date, TimeFrom, Ean) DO UPDATE SET
                SharingGroupId = excluded.SharingGroupId,
                TimeTo         = excluded.TimeTo,
                Ts             = excluded.Ts,
                Suffix         = excluded.Suffix,
                Kind           = excluded.Kind,
                "In"           = excluded."In",
                "Out"          = excluded."Out",
                Shared         = excluded.Shared,
                FetchedAt      = excluded.FetchedAt;
            """;

        var parameters = rows.Select(r => new
        {
            r.SharingGroupId,
            Date = r.Date.ToString("yyyy-MM-dd"),
            TimeFrom = r.TimeFrom.ToString(@"hh\:mm"),
            TimeTo = r.TimeTo.ToString(@"hh\:mm"),
            Ts = IntervalTimestamp.ToUnixSeconds(r.Date, r.TimeFrom),
            r.Ean,
            r.Suffix,
            r.Kind,
            In = (double)r.In,
            Out = (double)r.Out,
            Shared = (double)r.Shared,
            FetchedAt = r.FetchedAt.ToString("O"),
        });

        await connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Upserts a single daily summary row.</summary>
    public async Task UpsertDailySummaryAsync(
        DailySummaryRow row,
        CancellationToken cancellationToken = default)
    {
        await using var connection = OpenConnection();

        const string sql = """
            INSERT INTO DailySummaries
                (SharingGroupId, Date, TotalProducedToGrid, TotalSoldToProvider, TotalSharedProduction,
                 TotalConsumedFromGrid, TotalTakenFromGrid, TotalSharedConsumption, IntervalCount, FetchedAt)
            VALUES
                (@SharingGroupId, @Date, @TotalProducedToGrid, @TotalSoldToProvider, @TotalSharedProduction,
                 @TotalConsumedFromGrid, @TotalTakenFromGrid, @TotalSharedConsumption, @IntervalCount, @FetchedAt)
            ON CONFLICT (Date, SharingGroupId) DO UPDATE SET
                TotalProducedToGrid    = excluded.TotalProducedToGrid,
                TotalSoldToProvider    = excluded.TotalSoldToProvider,
                TotalSharedProduction  = excluded.TotalSharedProduction,
                TotalConsumedFromGrid  = excluded.TotalConsumedFromGrid,
                TotalTakenFromGrid     = excluded.TotalTakenFromGrid,
                TotalSharedConsumption = excluded.TotalSharedConsumption,
                IntervalCount          = excluded.IntervalCount,
                FetchedAt              = excluded.FetchedAt;
            """;

        var parameters = new
        {
            row.SharingGroupId,
            Date = row.Date.ToString("yyyy-MM-dd"),
            TotalProducedToGrid = (double)row.TotalProducedToGrid,
            TotalSoldToProvider = (double)row.TotalSoldToProvider,
            TotalSharedProduction = (double)row.TotalSharedProduction,
            TotalConsumedFromGrid = (double)row.TotalConsumedFromGrid,
            TotalTakenFromGrid = (double)row.TotalTakenFromGrid,
            TotalSharedConsumption = (double)row.TotalSharedConsumption,
            row.IntervalCount,
            FetchedAt = row.FetchedAt.ToString("O"),
        };

        await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
    }

    /// <summary>Returns the last successfully fetched date for a sharing group, or null if none.</summary>
    public async Task<DateTime?> GetLastFetchedDateAsync(
        int sharingGroupId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = OpenConnection();

        const string sql = "SELECT LastFetchedDate FROM FetchState WHERE SharingGroupId = @SharingGroupId;";
        var value = await connection.ExecuteScalarAsync<string?>(
            new CommandDefinition(sql, new { SharingGroupId = sharingGroupId }, cancellationToken: cancellationToken));

        return string.IsNullOrEmpty(value)
            ? null
            : DateTime.ParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Records the last successfully fetched date and timestamp for a sharing group.</summary>
    public async Task UpsertFetchStateAsync(
        FetchStateRow row,
        CancellationToken cancellationToken = default)
    {
        await using var connection = OpenConnection();

        const string sql = """
            INSERT INTO FetchState (SharingGroupId, LastFetchedDate, LastFetchedAt)
            VALUES (@SharingGroupId, @LastFetchedDate, @LastFetchedAt)
            ON CONFLICT (SharingGroupId) DO UPDATE SET
                LastFetchedDate = excluded.LastFetchedDate,
                LastFetchedAt   = excluded.LastFetchedAt;
            """;

        var parameters = new
        {
            row.SharingGroupId,
            LastFetchedDate = row.LastFetchedDate.ToString("yyyy-MM-dd"),
            LastFetchedAt = row.LastFetchedAt.ToString("O"),
        };

        await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
    }

    /// <summary>
    /// Aggregates per-EAN energy for a single month directly from <c>EnergyIntervals</c>.
    /// </summary>
    public async Task<IReadOnlyList<MonthlyAggregate>> GetMonthlyAggregatesAsync(
        int sharingGroupId,
        int year,
        int month,
        CancellationToken cancellationToken = default)
    {
        await using var connection = OpenConnection();

        const string sql = """
            SELECT
                SharingGroupId                              AS SharingGroupId,
                CAST(strftime('%Y', Date) AS INTEGER)       AS Year,
                CAST(strftime('%m', Date) AS INTEGER)       AS Month,
                Ean                                         AS Ean,
                Kind                                        AS Kind,
                SUM("In")                                   AS InKwh,
                SUM("Out")                                  AS OutKwh,
                SUM(Shared)                                 AS SharedKwh,
                COUNT(*)                                    AS IntervalCount
            FROM EnergyIntervals
            WHERE SharingGroupId = @SharingGroupId
              AND strftime('%Y-%m', Date) = @YearMonth
            GROUP BY SharingGroupId, Year, Month, Ean, Kind;
            """;

        var rows = await connection.QueryAsync<MonthlyAggregate>(new CommandDefinition(
            sql,
            new { SharingGroupId = sharingGroupId, YearMonth = $"{year:D4}-{month:D2}" },
            cancellationToken: cancellationToken));

        return rows.ToList();
    }

    /// <summary>
    /// Returns every distinct (Year, Month) present in <c>EnergyIntervals</c> for a
    /// sharing group, ordered chronologically. Used to backfill monthly summaries.
    /// </summary>
    public async Task<IReadOnlyList<(int Year, int Month)>> GetDistinctMonthsAsync(
        int sharingGroupId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = OpenConnection();

        const string sql = """
            SELECT DISTINCT
                CAST(strftime('%Y', Date) AS INTEGER) AS Year,
                CAST(strftime('%m', Date) AS INTEGER) AS Month
            FROM EnergyIntervals
            WHERE SharingGroupId = @SharingGroupId
            ORDER BY Year, Month;
            """;

        var rows = await connection.QueryAsync<(int Year, int Month)>(new CommandDefinition(
            sql,
            new { SharingGroupId = sharingGroupId },
            cancellationToken: cancellationToken));

        return rows.ToList();
    }

    /// <summary>Returns the number of monthly summary rows stored for a sharing group.</summary>
    public async Task<int> CountMonthlySummariesAsync(
        int sharingGroupId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = OpenConnection();

        const string sql = "SELECT COUNT(*) FROM MonthlySummaries WHERE SharingGroupId = @SharingGroupId;";
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            sql,
            new { SharingGroupId = sharingGroupId },
            cancellationToken: cancellationToken));
    }

    /// <summary>Upserts a per-EAN monthly summary row.</summary>
    public async Task UpsertMonthlySummaryAsync(
        MonthlySummaryRow row,
        CancellationToken cancellationToken = default)
    {
        await using var connection = OpenConnection();

        const string sql = """
            INSERT INTO MonthlySummaries
                (SharingGroupId, Year, Month, Ean, Kind, InKwh, OutKwh, SharedKwh,
                 PricePerKwh, SavingsCzk, NetworkPaymentCzk, SavingsPercent, IntervalCount, ComputedAt)
            VALUES
                (@SharingGroupId, @Year, @Month, @Ean, @Kind, @InKwh, @OutKwh, @SharedKwh,
                 @PricePerKwh, @SavingsCzk, @NetworkPaymentCzk, @SavingsPercent, @IntervalCount, @ComputedAt)
            ON CONFLICT (Year, Month, Ean, SharingGroupId) DO UPDATE SET
                Kind              = excluded.Kind,
                InKwh             = excluded.InKwh,
                OutKwh            = excluded.OutKwh,
                SharedKwh         = excluded.SharedKwh,
                PricePerKwh       = excluded.PricePerKwh,
                SavingsCzk        = excluded.SavingsCzk,
                NetworkPaymentCzk = excluded.NetworkPaymentCzk,
                SavingsPercent    = excluded.SavingsPercent,
                IntervalCount     = excluded.IntervalCount,
                ComputedAt        = excluded.ComputedAt;
            """;

        var parameters = new
        {
            row.SharingGroupId,
            row.Year,
            row.Month,
            row.Ean,
            row.Kind,
            InKwh = (double)row.InKwh,
            OutKwh = (double)row.OutKwh,
            SharedKwh = (double)row.SharedKwh,
            PricePerKwh = (double)row.PricePerKwh,
            SavingsCzk = (double)row.SavingsCzk,
            NetworkPaymentCzk = (double)row.NetworkPaymentCzk,
            SavingsPercent = (double)row.SavingsPercent,
            row.IntervalCount,
            ComputedAt = row.ComputedAt.ToString("O"),
        };

        await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
    }
}
