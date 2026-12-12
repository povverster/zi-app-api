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
}
