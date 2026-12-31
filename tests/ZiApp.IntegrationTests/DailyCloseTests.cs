using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Npgsql;
using Testcontainers.PostgreSql;

using ZiApp.Domain.Instruments;
using ZiApp.Domain.MarketData;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class DailyCloseTests
{
    private static readonly DateOnly Session = new(2025, 2, 5);
    private static readonly DateTimeOffset Close = new(2025, 2, 5, 16, 0, 0, TimeSpan.FromHours(-5));

    [Fact]
    public async Task RevisionsRoundTripAndDowngradePreservesHistory()
    {
        await using var database = new PostgreSqlBuilder(ApiFixture.PostgresImage).Build();
        await database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        var migrator = db.GetService<IMigrator>();
        const string previous = "20261004144649_AddConfiguredTaxReports";
        await migrator.MigrateAsync(previous);
        Guid id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO instruments (id, symbol, exchange_code, name, type, currency_code)
            VALUES ({id}, 'SYN', 'XNYS', 'Synthetic equity', 'Stock', 'USD')
            """);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync(previous);
        await migrator.MigrateAsync();

        var store = new DailyCloseStore(db);
        DailyClose Security(int revision, decimal level) =>
            new(CloseSeries.RawSecurity, id, "USD", "fixture", "SYN", Session, Close, revision, level);
        var current = await store.RecordAsync(Security(2, 55.500000000001m));
        var original = await store.RecordAsync(Security(1, 54m));
        Assert.Equal(original.Id, (await store.RecordAsync(Security(1, 54m))).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RecordAsync(Security(1, 53m)));
        Assert.Equal(current.Id, (await store.FindLatestAsync(CloseSeries.RawSecurity, id, "fixture", Session))!.Id);
        Assert.Equal(55.500000000001m, current.Level);
        Assert.Equal(Close.ToUniversalTime(), current.ClosedAtUtc);
        Assert.Null(await store.FindLatestAsync(CloseSeries.RawSecurity, id, "fixture", Session.AddDays(1)));
        Assert.Null(await store.FindLatestAsync(CloseSeries.RawSecurity, id, "other-source", Session));
        await Assert.ThrowsAsync<ArgumentException>(() => store.RecordAsync(
            new(CloseSeries.RawSecurity, Guid.CreateVersion7(), "USD", "fixture", "SYN", Session, Close, 1, 100m)));

        Guid otherId = Guid.CreateVersion7();
        db.Instruments.Add(new Instrument(otherId, "SECOND", "Another asset", InstrumentType.Stock, "USD"));
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RecordAsync(
            new(CloseSeries.RawSecurity, otherId, "USD", "fixture", "SYN", Session, Close, 1, 54m)));

        DailyClose Index(CloseSeries series, decimal level) =>
            new(series, null, "USD", "fixture", "INDEX", Session, Close, 1, level);
        async Task<Guid> ConcurrentImport()
        {
            await using var writer = new ApplicationDbContext(options);
            var result = await new DailyCloseStore(writer).RecordAsync(Index(CloseSeries.Sp500GrossTotalReturn, 1050m));
            return result.Id;
        }

        Guid[] ids = await Task.WhenAll(ConcurrentImport(), ConcurrentImport());
        Assert.Equal(ids[0], ids[1]);
        Assert.Null(await store.FindLatestAsync(CloseSeries.Sp500Price, null, "fixture", Session));
        await store.RecordAsync(Index(CloseSeries.Sp500Price, 1000m));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RecordAsync(Index(CloseSeries.Sp500GrossTotalReturn, 1000m)));
        Assert.Equal(4, await db.Set<DailyClose>().CountAsync());
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Contains("daily close history", error.MessageText);
        Assert.Equal(4, await db.Set<DailyClose>().CountAsync());
    }
}
