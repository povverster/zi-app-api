using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

using Testcontainers.PostgreSql;

using ZiApp.Domain.Accounts;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class PersonalizationMigrationTests
{
    [Fact]
    public async Task ExistingAccountsStartWithoutSettingsAndNewOnesAreOneJsonDocument()
    {
        await using var database = new PostgreSqlBuilder(ApiFixture.PostgresImage).Build();
        await database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var db = new ApplicationDbContext(options);
        var migrator = db.GetService<IMigrator>();
        const string previous = "20270101200520_AllowAnnualSummariesForAnyYear";
        await migrator.MigrateAsync(previous);
        Guid owner = await OlderDatabase.AddOwnerAsync(db);

        await migrator.MigrateAsync();
        UserAccount account = await db.UserAccounts.SingleAsync();
        Assert.Equal((owner, null), (account.Id, account.Personalization));

        account.Personalize(new(ColorMode.Dark, "blue", null));
        await db.SaveChangesAsync();
        Assert.Equal(("Dark", "blue", null), await StoredAsync());
        account.Personalize(new(null, "custom", 320));
        await db.SaveChangesAsync();
        Assert.Equal((null, "custom", "320"), await StoredAsync());

        // A setting of a newer version does not stop an older one from reading the account.
        await db.Database.ExecuteSqlAsync($"UPDATE user_accounts SET personalization = {"""{"theme":"blue","later":{"value":1}}"""}::jsonb");
        db.ChangeTracker.Clear();
        Assert.Equal(new Personalization(null, "blue", null), (await db.UserAccounts.SingleAsync()).Personalization);

        await migrator.MigrateAsync(previous);
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.Null((await db.UserAccounts.SingleAsync()).Personalization);

        async Task<(string?, string?, string?)> StoredAsync()
        {
            var row = await db.Database.SqlQuery<StoredSettings>($"""
                SELECT personalization ->> 'mode' AS "Mode", personalization ->> 'theme' AS "Theme", personalization ->> 'hue' AS "Hue"
                FROM user_accounts
                """).SingleAsync();
            return (row.Mode, row.Theme, row.Hue);
        }
    }

    private sealed record StoredSettings(string? Mode, string? Theme, string? Hue);
}
