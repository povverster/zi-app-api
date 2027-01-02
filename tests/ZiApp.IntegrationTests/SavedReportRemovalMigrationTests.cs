using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Npgsql;

using Testcontainers.PostgreSql;

using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.TaxReports;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class SavedReportRemovalMigrationTests
{
    private static readonly string[] Removed =
        ["annual_preparation_drafts", "configured_tax_reports", "tax_calculation_runs", "tax_lot_match_snapshots"];

    [Fact]
    public async Task UpgradeDeletesSavedReportsAndKeepsTradesAndTaxSettings()
    {
        await using var database = new PostgreSqlBuilder(ApiFixture.PostgresImage).Build();
        await database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        var migrator = db.GetService<IMigrator>();
        const string previous = "20270101225510_AddPersonalization";
        await migrator.MigrateAsync(previous);

        Guid owner = await OlderDatabase.AddOwnerAsync(db), portfolio = Guid.CreateVersion7(), asset = Guid.CreateVersion7();
        Guid draft = Guid.CreateVersion7();
        DateTimeOffset time = new(2025, 1, 2, 12, 0, 0, TimeSpan.Zero);
        InvestmentTransaction Trade(TradeSide side, DateTimeOffset at) => new(Guid.CreateVersion7(), portfolio, asset, null, side, at, 1m, 100m, 1m);
        InvestmentTransaction buy = Trade(TradeSide.Buy, time), sale = Trade(TradeSide.Sell, time.AddDays(1));
        var settings = new TaxSettingsRevision(Guid.CreateVersion7(), owner, 2025, 18m, 5m, 9m, time);
        db.AddRange(new Portfolio(portfolio, owner, "Existing", "USD", time), new Instrument(asset, "DEMO", "Invented", InstrumentType.Stock, "USD"),
            buy, sale, settings);
        await db.SaveChangesAsync();
        string hash = new('A', 64);
        await db.Database.ExecuteSqlAsync($$"""
            INSERT INTO tax_calculation_runs (id, portfolio_id, tax_year, calculation_version, created_at_utc, report_schema_version, input_sha256, snapshot_sha256, snapshot_json)
            VALUES ({{draft}}, {{portfolio}}, 2025, 'test', {{time}}, 'test', {{hash}}, {{hash}}, '{}');
            INSERT INTO tax_lot_match_snapshots (id, tax_calculation_run_id, purchase_transaction_id, sale_transaction_id, matched_quantity,
                purchase_cost_usd, purchase_cost_uah, sale_proceeds_usd, sale_proceeds_uah, purchase_fee_usd, purchase_fee_uah, sale_fee_usd, sale_fee_uah,
                gross_difference_usd, gross_difference_uah, expenses_usd, expenses_uah, profit_usd, profit_uah)
            VALUES ({{Guid.CreateVersion7()}}, {{draft}}, {{buy.Id}}, {{sale.Id}}, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            INSERT INTO configured_tax_reports (id, source_report_id, settings_id, tax_year, created_at_utc, schema_version, snapshot_sha256, snapshot_json)
            VALUES ({{Guid.CreateVersion7()}}, {{draft}}, {{settings.Id}}, 2025, {{time}}, 'test', {{hash}}, '{}');
            INSERT INTO annual_preparation_drafts (id, owner_account_id, tax_year, created_at_utc, schema_version, snapshot_sha256, snapshot_json)
            VALUES ({{Guid.CreateVersion7()}}, {{owner}}, 2025, {{time}}, 'test', {{hash}}, '{}');
            """);
        Assert.Equal(Removed, await TablesAsync());

        await migrator.MigrateAsync();
        Assert.Empty(await TablesAsync());
        await AssertKeptAsync();

        await migrator.MigrateAsync(previous);
        Assert.Equal(Removed, await TablesAsync());
        Assert.Equal([0, 0, 0, 0], await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM annual_preparation_drafts UNION ALL SELECT count(*)::int FROM configured_tax_reports
            UNION ALL SELECT count(*)::int FROM tax_calculation_runs UNION ALL SELECT count(*)::int FROM tax_lot_match_snapshots
            """).ToListAsync());
        await AssertKeptAsync();
        // Older versions have no tax settings, so a longer way back stops before it deletes them.
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync("20261003152645_AddAnnualPreparationDrafts"));
        Assert.Contains("saved configured tax reports or settings", error.MessageText);
        Assert.Equal([1], await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM tax_settings_revisions").ToListAsync());
        await migrator.MigrateAsync();
        Assert.Empty(await TablesAsync());

        async Task<List<string>> TablesAsync() => await db.Database.SqlQuery<string>(
            $"SELECT table_name::text AS \"Value\" FROM information_schema.tables WHERE table_name = ANY({Removed}) ORDER BY 1").ToListAsync();

        async Task AssertKeptAsync()
        {
            db.ChangeTracker.Clear();
            Assert.Equal([buy.Id, sale.Id], await db.InvestmentTransactions.OrderBy(item => item.ExecutedAtUtc).Select(item => item.Id).ToListAsync());
            var saved = await db.TaxSettingsRevisions.SingleAsync();
            Assert.Equal((settings.Id, 18m, 5m, 9m), (saved.Id, saved.InvestmentIncomePercent, saved.MilitaryPercent, saved.DividendIncomePercent));
        }
    }
}
