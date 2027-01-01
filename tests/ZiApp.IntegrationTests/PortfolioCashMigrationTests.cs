using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Npgsql;
using Testcontainers.PostgreSql;

using ZiApp.Domain.Accounts;
using ZiApp.Domain.Portfolios;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class PortfolioCashMigrationTests
{
    [Fact]
    public async Task UpgradePreservesPortfolioAndDowngradeGuardsEvenAnEmptyConfirmedStatement()
    {
        await using var database = new PostgreSqlBuilder(ApiFixture.PostgresImage).Build();
        await database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        var migrator = db.GetService<IMigrator>();
        const string previous = "20261211202733_AddDailyCloses";
        await migrator.MigrateAsync(previous);
        var now = DateTimeOffset.UtcNow;
        var owner = new UserAccount(Guid.CreateVersion7(), "cash@example.test", "Owner", AccountRole.User, SupportedLanguage.English, now);
        var portfolio = new Portfolio(Guid.CreateVersion7(), owner.Id, "Existing portfolio", "USD", now);
        db.AddRange(owner, portfolio);
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        Assert.Empty(await db.Set<PortfolioCashStatement>().ToListAsync());
        await migrator.MigrateAsync(previous);
        await migrator.MigrateAsync();
        Assert.Equal(portfolio.Id, await db.Portfolios.Select(p => p.Id).SingleAsync());
        db.Add(new PortfolioCashStatement
        {
            PortfolioId = portfolio.Id, Revision = 1, OpeningAtUtc = now,
            OpeningUsd = 0m, DividendsConfirmedThroughUtc = now,
        });
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Contains("erase portfolio cash history", error.MessageText);
        Assert.Equal(1, await db.Set<PortfolioCashStatement>().CountAsync());
    }

    [Fact]
    public async Task ImportColumnsKeepOlderMovementsAndTheirDowngradeProtectsImportedOnes()
    {
        await using var database = new PostgreSqlBuilder(ApiFixture.PostgresImage).Build();
        await database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        var migrator = db.GetService<IMigrator>();
        const string previous = "20261231180051_RemoveExchangeCodes";
        await migrator.MigrateAsync(previous);
        var now = new DateTimeOffset(2025, 7, 1, 10, 0, 0, TimeSpan.Zero);
        var owner = new UserAccount(Guid.CreateVersion7(), "import@example.test", "Owner", AccountRole.User, SupportedLanguage.English, now);
        var portfolio = new Portfolio(Guid.CreateVersion7(), owner.Id, "Existing portfolio", "USD", now);
        var statement = new PortfolioCashStatement { PortfolioId = portfolio.Id, Revision = 1, OpeningAtUtc = now.AddDays(-1), OpeningUsd = 0m };
        db.AddRange(owner, portfolio, statement);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO portfolio_cash_movements (statement_id, line, kind, amount_usd, effective_at_original, effective_at_utc)
            VALUES ({statement.Id}, 1, 'Deposit', 10, '2025-07-01T10:00:00Z', {now});
            """);

        await migrator.MigrateAsync();
        var older = await db.Set<PortfolioCashMovement>().AsNoTracking().SingleAsync();
        Assert.Equal((10m, 0m, null), (older.AmountUsd, older.DeductedUsd, older.BrokerOperationIds));
        await migrator.MigrateAsync(previous);
        await migrator.MigrateAsync();

        async Task<string?> RejectedByAsync(string kind, decimal amount, decimal deducted)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
                INSERT INTO portfolio_cash_movements (statement_id, line, kind, amount_usd, deducted_usd, effective_at_original, effective_at_utc)
                VALUES ({statement.Id}, 2, {kind}, {amount}, {deducted}, '2025-07-01T10:00:00Z', {now});
                """));
            return error.ConstraintName;
        }

        Assert.Equal("ck_portfolio_cash_movement_amount", await RejectedByAsync("Deposit", -1m, 0m));
        Assert.Equal("ck_portfolio_cash_movement_amount", await RejectedByAsync("NetDividend", 0m, 0m));
        Assert.Equal("ck_portfolio_cash_movement_deducted", await RejectedByAsync("Deposit", 1m, -1m));
        Assert.Equal("ck_portfolio_cash_movement_deducted", await RejectedByAsync("Fee", 1m, 1m));
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO portfolio_cash_movements (statement_id, line, kind, amount_usd, deducted_usd, effective_at_original, effective_at_utc, broker_operation_ids)
            VALUES ({statement.Id}, 2, 'NetDividend', 3, -3, '2025-07-01T10:00:00Z', {now}, '1 2');
            """);
        var guard = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Contains("erase imported cash operations", guard.MessageText);
        Assert.Equal(2, await db.Set<PortfolioCashMovement>().CountAsync());
    }

    [Fact]
    public async Task BalanceRecordsStopADowngrade()
    {
        await using var database = new PostgreSqlBuilder(ApiFixture.PostgresImage).Build();
        await database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        var migrator = db.GetService<IMigrator>();
        const string previous = "20270101121348_ImportCashOperations";
        await migrator.MigrateAsync(previous);
        var now = DateTimeOffset.UtcNow;
        var owner = new UserAccount(Guid.CreateVersion7(), "balance@example.test", "Owner", AccountRole.User, SupportedLanguage.English, now);
        var portfolio = new Portfolio(Guid.CreateVersion7(), owner.Id, "Existing portfolio", "USD", now);
        db.AddRange(owner, portfolio);
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        await migrator.MigrateAsync(previous);
        await migrator.MigrateAsync();
        db.Add(new PortfolioBalance { PortfolioId = portfolio.Id, Date = new(2025, 1, 1), BalanceUsd = 1000m, IndexLevel = 5000m });
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous));
        Assert.Contains("erase recorded balances", error.MessageText);
        Assert.Equal(1, await db.Set<PortfolioBalance>().CountAsync());
    }
}