using EdcScraper.Worker.Configuration;
using EdcScraper.Worker.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace EdcScraper.Tests;

public sealed class ScraperDatabaseMigrationTests : IDisposable
{
    private readonly string _dbPath;

    public ScraperDatabaseMigrationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"edc-migrate-{Guid.NewGuid():N}.db");
    }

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
    public async Task InitializeAsync_AddsAndBackfillsTs_ForLegacyTable()
    {
        // Arrange: create a legacy EnergyIntervals table WITHOUT the Ts column.
        using (var connection = OpenRaw())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE EnergyIntervals (
                    SharingGroupId  INTEGER NOT NULL,
                    Date            TEXT    NOT NULL,
                    TimeFrom        TEXT    NOT NULL,
                    TimeTo          TEXT    NOT NULL,
                    Ean             TEXT    NOT NULL,
                    Suffix          TEXT    NULL,
                    Kind            TEXT    NOT NULL,
                    "In"            REAL    NOT NULL,
                    "Out"           REAL    NOT NULL,
                    Shared          REAL    NOT NULL,
                    FetchedAt       TEXT    NOT NULL,
                    PRIMARY KEY (Date, TimeFrom, Ean)
                );
                INSERT INTO EnergyIntervals
                    (SharingGroupId, Date, TimeFrom, TimeTo, Ean, Suffix, Kind, "In", "Out", Shared, FetchedAt)
                VALUES
                    (42, '2024-06-15', '10:30', '10:45', 'EAN1', NULL, 'Consumption', 1, 2, 3, '2024-06-16T00:00:00.0000000Z');
                """;
            command.ExecuteNonQuery();
        }

        var database = new ScraperDatabase(Options.Create(new DatabaseOptions { Path = _dbPath }));

        // Act
        await database.InitializeAsync();

        // Assert: Ts column exists and is backfilled to unix epoch of Date + TimeFrom (as UTC).
        using (var connection = OpenRaw())
        {
            using var columnCheck = connection.CreateCommand();
            columnCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('EnergyIntervals') WHERE name = 'Ts';";
            Assert.Equal(1L, (long)columnCheck.ExecuteScalar()!);

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Ts FROM EnergyIntervals WHERE Ean = 'EAN1';";
            var ts = (long)command.ExecuteScalar()!;

            var expected = IntervalTimestamp.ToUnixSeconds(new DateTime(2024, 6, 15), new TimeSpan(10, 30, 0));
            Assert.Equal(expected, ts);
        }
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
