using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Npgsql;

using Testcontainers.PostgreSql;

using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class ExchangeCodeMigrationTests
{
    [Fact]
    public async Task UpgradeKeepsAssetsAndPricesAndStopsWhenAssetsShareASymbol()
    {
        await using var database = new PostgreSqlBuilder(ApiFixture.PostgresImage).Build();
        await database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        var migrator = db.GetService<IMigrator>();
        const string previous = "20261231094627_AllowSplitsWithoutRecorder";
        await migrator.MigrateAsync(previous);
        Guid first = Guid.CreateVersion7(), second = Guid.CreateVersion7();
        var (date, time) = (new DateOnly(2025, 1, 2), new DateTimeOffset(2025, 1, 2, 21, 0, 0, TimeSpan.Zero));
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO instruments (id, symbol, exchange_code, name, type, currency_code)
            VALUES ({first}, 'DEMO', 'NYSE', 'First', 'Stock', 'USD'), ({second}, 'DEMO', 'ARCA', 'Second', 'Stock', 'USD');
            INSERT INTO daily_closes (id, series, instrument_id, venue, currency, source, source_symbol, session_date, closed_at_utc, revision, level)
            VALUES ({Guid.CreateVersion7()}, 'RawSecurity', {first}, 'NYSE', 'USD', 'fixture', 'DEMO', {date}, {time}, 1, 10),
                   ({Guid.CreateVersion7()}, 'Sp500GrossTotalReturn', NULL, 'US', 'USD', 'fixture', 'INDEX', {date}, {time}, 1, 1000);
            """);

        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync());
        Assert.Contains("share one symbol: DEMO.", error.MessageText);
        Assert.Equal(["ARCA", "NYSE"], await CodesAsync("SELECT exchange_code AS \"Value\" FROM instruments"));

        await db.Database.ExecuteSqlAsync($"UPDATE instruments SET symbol = 'OTHER' WHERE id = {second}");
        // Closes that someone added by hand also stop the newest upgrade.
        error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync());
        Assert.Contains("erase daily closes", error.MessageText);
        Assert.Equal(["fixture", "fixture"], await CodesAsync("SELECT source AS \"Value\" FROM daily_closes"));
        await db.Database.ExecuteSqlAsync($"DELETE FROM daily_closes");
        await migrator.MigrateAsync();
        Assert.Equal(["DEMO", "OTHER"], await db.Instruments.OrderBy(item => item.Symbol).Select(item => item.Symbol).ToListAsync());

        await migrator.MigrateAsync(previous);
        Assert.Equal(["UNKNOWN", "UNKNOWN"], await CodesAsync("SELECT exchange_code AS \"Value\" FROM instruments"));
        await migrator.MigrateAsync();

        async Task<List<string>> CodesAsync(string sql) =>
            [.. (await db.Database.SqlQueryRaw<string>(sql).ToListAsync()).Order(StringComparer.Ordinal)];
    }
}
