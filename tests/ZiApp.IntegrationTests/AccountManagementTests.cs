using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ZiApp.Application.Accounts;
using ZiApp.Domain.Accounts;
using ZiApp.Domain.ExchangeRates;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Tax;
using ZiApp.Domain.TaxReports;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class AccountManagementTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private const string Password = "Original!Password123";

    private const string NewPassword = "Replacement!Password456";

    [Fact]
    public async Task OwnNameChangesWithoutPasswordAndKeepsEverySession()
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient client = await SignInAsync(user.Email);
        using HttpClient other = await SignInAsync(user.Email);

        await ExpectAsync(client, HttpMethod.Put, "/api/account",
            new { displayName = "  Renamed Investor ", email = user.Email }, HttpStatusCode.OK);

        Assert.Equal("Renamed Investor", (await MeAsync(client)).GetProperty("displayName").GetString());
        Assert.Equal("Renamed Investor", (await MeAsync(other)).GetProperty("displayName").GetString());
    }

    [Theory]
    [InlineData(AccountRole.User)]
    [InlineData(AccountRole.SuperAdmin)]
    public async Task OwnLanguageChangesWithoutPasswordAndKeepsEverySession(AccountRole role)
    {
        TestAccount user = await CreateAccountAsync(role);
        using HttpClient client = await SignInAsync(user.Email);
        using HttpClient other = await SignInAsync(user.Email);

        await CheckLanguageAsync(client, "/api/account", user.Email, role);

        Assert.Equal("Ukrainian", Language(await MeAsync(client)));
        Assert.Equal("Ukrainian", Language(await MeAsync(other)));
    }

    [Fact]
    public async Task AdministratorChangesTheLanguageOfAnotherPersonWithoutEndingTheSession()
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        using HttpClient client = await SignInAsync(user.Email);
        string path = $"/api/admin/accounts/{user.Id}";

        await CheckLanguageAsync(admin, path, user.Email, AccountRole.User);

        Assert.Equal("Ukrainian", Language(await ExpectAsync(admin, HttpMethod.Get, path, null, HttpStatusCode.OK)));
        Assert.Equal("Ukrainian", Language(await MeAsync(client)));
        Assert.Equal("English", Language(await MeAsync(admin)));
    }

    [Theory]
    [InlineData(AccountRole.User)]
    [InlineData(AccountRole.SuperAdmin)]
    public async Task OwnPersonalSettingsAreKeptWithTheAccountAndStayPrivate(AccountRole role)
    {
        TestAccount user = await CreateAccountAsync(role);
        using HttpClient client = await SignInAsync(user.Email);
        using HttpClient other = await SignInAsync(user.Email);
        Assert.Equal((null, null, null), Settings(await MeAsync(client)));
        Assert.Null(await StoredAsync());

        JsonElement saved = await ExpectAsync(client, HttpMethod.Put, "/api/account/personalization",
            new { mode = "Dark", theme = "blue" }, HttpStatusCode.OK);

        // Another device keeps its session and sees the same settings.
        Assert.Equal(("Dark", "blue", null), Settings(saved));
        Assert.Equal(("Dark", "blue", null), Settings(await MeAsync(other)));
        Assert.Equal(new Personalization(ColorMode.Dark, "blue", null), await StoredAsync());

        // Other changes of the account keep them.
        Assert.Equal(("Dark", "blue", null), Settings(await ExpectAsync(client, HttpMethod.Put, "/api/account",
            new { displayName = "Renamed", email = user.Email }, HttpStatusCode.OK)));

        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        Assert.Equal((null, null, null), Settings(await MeAsync(admin)));
        JsonElement seen = await ExpectAsync(admin, HttpMethod.Get, $"/api/admin/accounts/{user.Id}", null, HttpStatusCode.OK);
        Assert.False(seen.TryGetProperty("personalization", out _));

        // A missing setting is no longer set.
        Assert.Equal((null, "custom", 0), Settings(await ExpectAsync(client, HttpMethod.Put, "/api/account/personalization",
            new { theme = "custom", hue = 0 }, HttpStatusCode.OK)));
        Assert.Equal((null, null, null), Settings(await ExpectAsync(client, HttpMethod.Put, "/api/account/personalization",
            new { }, HttpStatusCode.OK)));

        async Task<Personalization?> StoredAsync()
        {
            await using var scope = fixture.Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().UserAccounts
                .AsNoTracking().SingleAsync(account => account.Id == user.Id)).Personalization;
        }
    }

    [Fact]
    public async Task WrongPersonalSettingsAreRefused()
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient client = await SignInAsync(user.Email);
        const string path = "/api/account/personalization";
        await ExpectAsync(client, HttpMethod.Put, path, new { mode = "Light", theme = "green", hue = 359 }, HttpStatusCode.OK);

        foreach (object body in new object[]
        {
            new { mode = "Blue" }, new { mode = 7 }, new { theme = "" }, new { theme = "Blue" }, new { theme = "a b" },
            new { theme = "blue\n" }, new { theme = new string('a', 33) },
            new { hue = -1 }, new { hue = 360 }, new { hue = 1.5 },
        })
        {
            await ExpectAsync(client, HttpMethod.Put, path, body, HttpStatusCode.BadRequest);
        }

        await ExpectAsync(client, HttpMethod.Put, path, new { theme = "red" }, HttpStatusCode.BadRequest, csrf: false);
        using HttpClient anonymous = CreateClient();
        await ExpectAsync(anonymous, HttpMethod.Put, path, new { theme = "red" }, HttpStatusCode.Unauthorized);
        Assert.Equal(("Light", "green", 359), Settings(await MeAsync(client)));
    }

    [Fact]
    public async Task OwnEmailChangeNeedsPasswordAndEndsOtherSessions()
    {
        TestAccount user = await CreateAccountAsync();
        string newEmail = NewEmail();
        using HttpClient client = await SignInAsync(user.Email);
        using HttpClient other = await SignInAsync(user.Email);

        await ExpectAsync(client, HttpMethod.Put, "/api/account",
            new { displayName = "Investor", email = newEmail }, HttpStatusCode.BadRequest, "WrongPassword");
        await ExpectAsync(client, HttpMethod.Put, "/api/account",
            new { displayName = "Investor", email = newEmail, currentPassword = "Wrong!Password123" },
            HttpStatusCode.BadRequest, "WrongPassword");
        Assert.Equal(user.Email, (await MeAsync(client)).GetProperty("email").GetString());

        await ExpectAsync(client, HttpMethod.Put, "/api/account",
            new { displayName = "Investor", email = $" {newEmail} ", currentPassword = Password }, HttpStatusCode.OK);

        Assert.Equal(newEmail, (await MeAsync(client)).GetProperty("email").GetString());
        await AssertSignedOutAsync(other);
        Assert.Equal(HttpStatusCode.Unauthorized, await TrySignInAsync(user.Email, Password));
        Assert.Equal(HttpStatusCode.OK, await TrySignInAsync(newEmail, Password));
        // The previous address is free again.
        await CreateAccountAsync(email: user.Email);
    }

    [Fact]
    public async Task OccupiedEmailIsRefusedRegardlessOfCaseSpacesOrAccountStatus()
    {
        TestAccount owner = await CreateAccountAsync();
        TestAccount user = await CreateAccountAsync();
        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        await ExpectAsync(admin, HttpMethod.Post, $"/api/admin/accounts/{owner.Id}/disable", null, HttpStatusCode.OK);
        using HttpClient client = await SignInAsync(user.Email);
        string occupied = $"  {owner.Email.ToUpperInvariant()} ";

        await ExpectAsync(client, HttpMethod.Put, "/api/account",
            new { displayName = "Not Saved", email = occupied, currentPassword = Password },
            HttpStatusCode.Conflict, "EmailTaken");
        await ExpectAsync(admin, HttpMethod.Put, $"/api/admin/accounts/{user.Id}",
            new { displayName = "Not Saved", email = occupied, role = "User" },
            HttpStatusCode.Conflict, "EmailTaken");

        JsonElement me = await MeAsync(client);
        Assert.Equal(user.Email, me.GetProperty("email").GetString());
        Assert.Equal("Test Investor", me.GetProperty("displayName").GetString());

        // Changing only the letter case of your own address is not a conflict.
        await ExpectAsync(client, HttpMethod.Put, "/api/account",
            new { displayName = "Test Investor", email = user.Email.ToUpperInvariant(), currentPassword = Password },
            HttpStatusCode.OK);
    }

    [Fact]
    public async Task DatabaseRefusesDuplicateEmailInBothAccountTables()
    {
        TestAccount first = await CreateAccountAsync();
        TestAccount second = await CreateAccountAsync();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string normalized = first.Email.ToUpperInvariant();

        PostgresException account = await Assert.ThrowsAsync<PostgresException>(() => db.UserAccounts
            .Where(item => item.Id == second.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.NormalizedEmail, normalized)));
        PostgresException login = await Assert.ThrowsAsync<PostgresException>(() => db.Users
            .Where(item => item.AccountId == second.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.NormalizedUserName, normalized)));

        Assert.Equal("ux_user_accounts_normalized_email", account.ConstraintName);
        Assert.Equal("ux_auth_users_normalized_user_name", login.ConstraintName);
    }

    [Fact]
    public async Task ConcurrentChangesToTheSameEmailLetOneAccountWin()
    {
        TestAccount[] users = [await CreateAccountAsync(), await CreateAccountAsync()];
        using HttpClient first = await SignInAsync(users[0].Email);
        using HttpClient second = await SignInAsync(users[1].Email);
        string wanted = NewEmail();
        object body = new { displayName = "Investor", email = wanted, currentPassword = Password };

        HttpStatusCode[] results = await Task.WhenAll(
            StatusAsync(first, HttpMethod.Put, "/api/account", body),
            StatusAsync(second, HttpMethod.Put, "/api/account", body));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Order());
    }

    [Fact]
    public async Task OwnPasswordChangeNeedsCurrentPasswordAndEndsOtherSessions()
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient client = await SignInAsync(user.Email);
        using HttpClient other = await SignInAsync(user.Email);

        await ExpectAsync(client, HttpMethod.Post, "/api/account/password",
            new { currentPassword = "Wrong!Password123", newPassword = NewPassword },
            HttpStatusCode.BadRequest, "WrongPassword");
        await ExpectAsync(client, HttpMethod.Post, "/api/account/password",
            new { currentPassword = Password, newPassword = "too-weak" },
            HttpStatusCode.BadRequest, "InvalidPassword");
        await MeAsync(other);

        await ExpectAsync(client, HttpMethod.Post, "/api/account/password",
            new { currentPassword = Password, newPassword = NewPassword }, HttpStatusCode.OK);

        await MeAsync(client);
        await AssertSignedOutAsync(other);
        Assert.Equal(HttpStatusCode.Unauthorized, await TrySignInAsync(user.Email, Password));
        Assert.Equal(HttpStatusCode.OK, await TrySignInAsync(user.Email, NewPassword));
    }

    [Fact]
    public async Task WrongCurrentPasswordsLockTheAccountUntilAnAdministratorResetsIt()
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient client = await SignInAsync(user.Email);
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            await ExpectAsync(client, HttpMethod.Post, "/api/account/password",
                new { currentPassword = "Wrong!Password123", newPassword = NewPassword },
                HttpStatusCode.BadRequest, "WrongPassword");
        }

        foreach (string attempted in new[] { "Wrong!Password123", Password })
        {
            await ExpectAsync(client, HttpMethod.Post, "/api/account/password",
                new { currentPassword = attempted, newPassword = NewPassword },
                HttpStatusCode.TooManyRequests, "TooManyAttempts");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await TrySignInAsync(user.Email, Password));

        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        string path = $"/api/admin/accounts/{user.Id}/password";
        await ExpectAsync(admin, HttpMethod.Post, path,
            new { newPassword = "too-weak" }, HttpStatusCode.BadRequest, "InvalidPassword");
        await MeAsync(client);
        await ExpectAsync(admin, HttpMethod.Post, path, new { newPassword = NewPassword }, HttpStatusCode.OK);

        await AssertSignedOutAsync(client);
        Assert.Equal(HttpStatusCode.OK, await TrySignInAsync(user.Email, NewPassword));
    }

    [Fact]
    public async Task ListShowsOtherAccountsInPagesWithoutPortfolioData()
    {
        TestAccount user = await CreateAccountAsync();
        await CreateAccountAsync();
        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);

        JsonElement all = await ExpectAsync(
            admin, HttpMethod.Get, "/api/admin/accounts?pageSize=100", null, HttpStatusCode.OK);
        JsonElement[] items = [.. all.GetProperty("items").EnumerateArray()];
        Assert.DoesNotContain(items, item => item.GetProperty("email").GetString() == ApiFixture.AdminEmail);
        JsonElement listed = Assert.Single(items, item => item.GetProperty("id").GetGuid() == user.Id);
        Assert.Equal(
            ["createdAtUtc", "displayName", "email", "id", "isActive", "preferredLanguage", "role"],
            listed.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

        JsonElement page = await ExpectAsync(
            admin, HttpMethod.Get, "/api/admin/accounts?page=2&pageSize=1", null, HttpStatusCode.OK);
        Assert.Equal(items.Length, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(items[1].GetProperty("id").GetGuid(),
            Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        await ExpectAsync(admin, HttpMethod.Get, "/api/admin/accounts?page=0", null, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RoleChangeEndsSessionsAndKeepsPortfolios()
    {
        TestAccount user = await CreateAccountAsync();
        Guid portfolioId = Guid.CreateVersion7();
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Portfolios.Add(new Portfolio(portfolioId, user.Id, "Kept portfolio", "USD", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        using HttpClient client = await SignInAsync(user.Email);
        string path = $"/api/admin/accounts/{user.Id}";
        await ExpectAsync(admin, HttpMethod.Put, path,
            new { displayName = "Renamed", email = user.Email, role = "User" }, HttpStatusCode.OK);
        Assert.Equal("Renamed", (await MeAsync(client)).GetProperty("displayName").GetString());

        await ExpectAsync(admin, HttpMethod.Put, path,
            new { displayName = "Renamed", email = user.Email, role = "SuperAdmin" }, HttpStatusCode.OK);
        await AssertSignedOutAsync(client);
        using (HttpClient promoted = await SignInAsync(user.Email))
        {
            await ExpectAsync(promoted, HttpMethod.Get, "/api/admin/accounts", null, HttpStatusCode.OK);
            await ExpectAsync(promoted, HttpMethod.Get, "/api/portfolios", null, HttpStatusCode.Forbidden);
        }

        await ExpectAsync(admin, HttpMethod.Put, path,
            new { displayName = "Renamed", email = user.Email, role = "User" }, HttpStatusCode.OK);
        using HttpClient restored = await SignInAsync(user.Email);
        await ExpectAsync(restored, HttpMethod.Get, "/api/admin/accounts", null, HttpStatusCode.Forbidden);
        await ExpectAsync(restored, HttpMethod.Get, $"/api/portfolios/{portfolioId}", null, HttpStatusCode.OK);

        await ExpectAsync(admin, HttpMethod.Put, path,
            new { displayName = "Renamed", email = user.Email }, HttpStatusCode.BadRequest, "InvalidDetails");
    }

    [Fact]
    public async Task DisabledAccountIsSignedOutAndCanBeEnabledAgain()
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        using HttpClient client = await SignInAsync(user.Email);

        for (int repeat = 0; repeat < 2; repeat++)
        {
            JsonElement disabled = await ExpectAsync(
                admin, HttpMethod.Post, $"/api/admin/accounts/{user.Id}/disable", null, HttpStatusCode.OK);
            Assert.False(disabled.GetProperty("isActive").GetBoolean());
        }

        await AssertSignedOutAsync(client);
        Assert.Equal(HttpStatusCode.Unauthorized, await TrySignInAsync(user.Email, Password));

        await ExpectAsync(admin, HttpMethod.Post, $"/api/admin/accounts/{user.Id}/enable", null, HttpStatusCode.OK);
        await AssertSignedOutAsync(client);
        Assert.Equal(HttpStatusCode.OK, await TrySignInAsync(user.Email, Password));
    }

    [Fact]
    public async Task DeletingRemovesTheAccountAndAllItsRecordsAndNothingElse()
    {
        TestAccount kept = await CreateAccountAsync();
        Guid instrumentId = Guid.CreateVersion7();
        ExchangeRate rate = new(Guid.CreateVersion7(), "USD", new(2024, 1, 2), 40m, $"test-{instrumentId:N}", DateTimeOffset.UtcNow);
        await SaveAsync(rate, new Instrument(instrumentId, instrumentId.ToString("N")[..20], "Shared stock", InstrumentType.Stock, "USD"));
        await SeedRecordsAsync(kept.Id, instrumentId, rate);
        Dictionary<string, long> before = await RowCountsAsync();

        TestAccount removed = await CreateAccountAsync();
        await SeedRecordsAsync(removed.Id, instrumentId, rate);
        Guid first = Guid.CreateVersion7(), second = Guid.CreateVersion7();
        DateTimeOffset splitTime = new(2024, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var original = new StockSplit(first, instrumentId, splitTime, 3m, 1m, null,
            "2024-01-05T12:00:00Z", removed.Id, splitTime, "Notice");
        original.Supersede();
        await SaveAsync(original);
        await SaveAsync(new StockSplit(second, instrumentId, splitTime, 2m, 1m, first,
            "2024-01-05T12:00:00Z", removed.Id, splitTime, "Corrected notice", first, "Wrong ratio"));
        Dictionary<string, long> seeded = await RowCountsAsync();
        // Guards the check below: a new table with personal data must be seeded here too.
        Assert.Equal(
            ["auth_role_claims", "auth_roles", "auth_user_claims", "auth_user_logins", "auth_user_tokens",
                "daily_closes", "exchange_rates", "instruments"],
            before.Keys.Where(table => seeded[table] == before[table]).Order(StringComparer.Ordinal));

        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        using HttpClient client = await SignInAsync(removed.Email);
        string path = $"/api/admin/accounts/{removed.Id}";
        await ExpectAsync(admin, HttpMethod.Post, path + "/delete",
            new { confirmName = "Test Investor" }, HttpStatusCode.NoContent);

        before["stock_splits"] += 2;
        Assert.Equal(before.OrderBy(item => item.Key), (await RowCountsAsync()).OrderBy(item => item.Key));
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            StockSplit split = await db.StockSplits.SingleAsync(item => item.Id == second);
            Assert.Null(split.RecordedByAccountId);
            Assert.Equal("Corrected notice", split.SourceReference);
            Assert.Equal(2m, split.Numerator);
            Assert.True(await db.Portfolios.AnyAsync(item => item.OwnerAccountId == kept.Id));
        }

        await AssertSignedOutAsync(client);
        Assert.Equal(HttpStatusCode.Unauthorized, await TrySignInAsync(removed.Email, Password));
        await ExpectAsync(admin, HttpMethod.Get, path, null, HttpStatusCode.NotFound);
        await ExpectAsync(admin, HttpMethod.Get, $"/api/instruments/{instrumentId}/splits?includeSuperseded=true", null, HttpStatusCode.OK);
        // The email address is free again, and the new account starts empty.
        await CreateAccountAsync(email: removed.Email);
        using HttpClient replacement = await SignInAsync(removed.Email);
        JsonElement portfolios = await ExpectAsync(replacement, HttpMethod.Get, "/api/portfolios", null, HttpStatusCode.OK);
        Assert.Equal(0, portfolios.GetProperty("totalCount").GetInt32());
    }

    [Theory]
    [InlineData("test investor", "NameMismatch")]
    [InlineData("Test", "NameMismatch")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public async Task DeletingNeedsTheExactAccountName(string? typed, string? code)
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        using HttpClient client = await SignInAsync(user.Email);

        await ExpectAsync(admin, HttpMethod.Post, $"/api/admin/accounts/{user.Id}/delete",
            new { confirmName = typed }, HttpStatusCode.BadRequest, code);

        await MeAsync(client);
    }

    [Fact]
    public async Task DeletingUsesTheCurrentNameAndIgnoresRepeatedSpaces()
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        string path = $"/api/admin/accounts/{user.Id}";
        await ExpectAsync(admin, HttpMethod.Put, path,
            new { displayName = "Олена  Example", email = user.Email, role = "User" }, HttpStatusCode.OK);

        await ExpectAsync(admin, HttpMethod.Post, path + "/delete",
            new { confirmName = "Test Investor" }, HttpStatusCode.BadRequest, "NameMismatch");
        await ExpectAsync(admin, HttpMethod.Post, path + "/delete",
            new { confirmName = " Олена Example " }, HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task DeletingWaitsForAPortfolioBeingSavedAndRemovesItToo()
    {
        TestAccount user = await CreateAccountAsync();
        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var saving = await db.Database.BeginTransactionAsync();
        db.Portfolios.Add(new Portfolio(Guid.CreateVersion7(), user.Id, "Late portfolio", "USD", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        Task<HttpStatusCode> deleting = StatusAsync(
            admin, HttpMethod.Post, $"/api/admin/accounts/{user.Id}/delete", new { confirmName = "Test Investor" });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE NOT granted")
            .SingleAsync(timeout.Token) == 0)
        {
            await Task.Delay(20, timeout.Token);
        }

        Assert.False(deleting.IsCompleted);
        await saving.CommitAsync();

        Assert.Equal(HttpStatusCode.NoContent, await deleting);
        Assert.False(await db.UserAccounts.AnyAsync(item => item.Id == user.Id));
        Assert.False(await db.Portfolios.AnyAsync(item => item.OwnerAccountId == user.Id));
    }

    [Fact]
    public async Task AdministratorCannotManageOwnAccount()
    {
        TestAccount administrator = await CreateAccountAsync(AccountRole.SuperAdmin);
        using HttpClient client = await SignInAsync(administrator.Email);

        foreach ((HttpMethod method, string path, object? body) in ManagementRequests(administrator.Id))
        {
            await ExpectAsync(client, method, path, body, HttpStatusCode.Conflict, "OwnAccount");
        }

        JsonElement me = await MeAsync(client);
        Assert.Equal("SuperAdmin", me.GetProperty("role").GetString());
        // Their own page still works, and it cannot change the role.
        JsonElement updated = await ExpectAsync(client, HttpMethod.Put, "/api/account",
            new { displayName = "Renamed Admin", email = administrator.Email, role = "User" }, HttpStatusCode.OK);
        Assert.Equal("SuperAdmin", updated.GetProperty("role").GetString());
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("demote")]
    [InlineData("delete")]
    public async Task TwoAdministratorsCannotRemoveEachOther(string action)
    {
        for (int round = 0; round < 5; round++)
        {
            TestAccount[] admins =
                [await CreateAccountAsync(AccountRole.SuperAdmin), await CreateAccountAsync(AccountRole.SuperAdmin)];
            using HttpClient first = await SignInAsync(admins[0].Email);
            using HttpClient second = await SignInAsync(admins[1].Email);

            await Task.WhenAll(Remove(first, admins[1]), Remove(second, admins[0]));

            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Guid[] ids = [admins[0].Id, admins[1].Id];
            Assert.Equal(1, await db.UserAccounts.CountAsync(item =>
                ids.Contains(item.Id) && item.IsActive && item.Role == AccountRole.SuperAdmin));
        }

        Task<HttpStatusCode> Remove(HttpClient client, TestAccount target) => action switch
        {
            "disable" => StatusAsync(client, HttpMethod.Post, $"/api/admin/accounts/{target.Id}/disable", null),
            "delete" => StatusAsync(client, HttpMethod.Post, $"/api/admin/accounts/{target.Id}/delete",
                new { confirmName = "Test Investor" }),
            _ => StatusAsync(client, HttpMethod.Put, $"/api/admin/accounts/{target.Id}",
                new { displayName = "Demoted", email = target.Email, role = "User" }),
        };
    }

    [Fact]
    public async Task ManagementRequiresAdministratorSessionCsrfAndExistingAccount()
    {
        TestAccount user = await CreateAccountAsync();
        TestAccount target = await CreateAccountAsync();
        using HttpClient anonymous = CreateClient();
        using HttpClient regular = await SignInAsync(user.Email);
        using HttpClient admin = await SignInAsync(ApiFixture.AdminEmail, ApiFixture.AdminPassword);

        foreach ((HttpMethod method, string path, object? body) in ManagementRequests(target.Id))
        {
            await ExpectAsync(anonymous, method, path, body, HttpStatusCode.Unauthorized);
            await ExpectAsync(regular, method, path, body, HttpStatusCode.Forbidden);
            if (method != HttpMethod.Get)
            {
                await ExpectAsync(admin, method, path, body, HttpStatusCode.BadRequest, csrf: false);
            }
        }

        foreach ((HttpMethod method, string path, object? body) in ManagementRequests(Guid.CreateVersion7()))
        {
            await ExpectAsync(admin, method, path, body, HttpStatusCode.NotFound);
        }

        await ExpectAsync(regular, HttpMethod.Put, "/api/account",
            new { displayName = "Not Saved", email = user.Email }, HttpStatusCode.BadRequest, csrf: false);
        await ExpectAsync(regular, HttpMethod.Post, "/api/account/password",
            new { currentPassword = Password, newPassword = NewPassword }, HttpStatusCode.BadRequest, csrf: false);
        await ExpectAsync(anonymous, HttpMethod.Put, "/api/account",
            new { displayName = "Not Saved", email = user.Email }, HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.OK, await TrySignInAsync(target.Email, Password));
        Assert.Equal(HttpStatusCode.OK, await TrySignInAsync(user.Email, Password));
    }

    private static (HttpMethod Method, string Path, object? Body)[] ManagementRequests(Guid id)
    {
        string path = $"/api/admin/accounts/{id}";
        return
        [
            (HttpMethod.Get, path, null),
            (HttpMethod.Put, path, new { displayName = "Changed", email = NewEmail(), role = "User" }),
            (HttpMethod.Post, path + "/password", new { newPassword = NewPassword }),
            (HttpMethod.Post, path + "/disable", null),
            (HttpMethod.Post, path + "/enable", null),
            (HttpMethod.Post, path + "/delete", new { confirmName = "Test Investor" }),
        ];
    }

    private async Task SaveAsync(params object[] entities)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    /// <summary>One row or more in every table that holds a person's own records.</summary>
    private async Task SeedRecordsAsync(Guid ownerId, Guid instrumentId, ExchangeRate rate)
    {
        Guid portfolioId = Guid.CreateVersion7();
        DateTimeOffset time = new(2024, 1, 2, 12, 0, 0, TimeSpan.Zero);
        InvestmentTransaction buy = Trade(TradeSide.Buy, time), sale = Trade(TradeSide.Sell, time.AddHours(1));
        InvestmentTransaction wrong = Trade(TradeSide.Buy, time);
        wrong.Supersede();
        buy.ResolveExchangeRate(rate, rate.EffectiveDate, "test-policy", ownerId, time);
        var statement = new PortfolioCashStatement
        {
            PortfolioId = portfolioId,
            Revision = 1,
            OpeningAtUtc = time,
            OpeningUsd = 100m,
        };
        var movement = new PortfolioCashMovement
        {
            StatementId = statement.Id,
            Line = 1,
            Kind = CashMovementKind.Deposit,
            AmountUsd = 10m,
            EffectiveAtOriginal = "2024-01-02T12:00:00Z",
            EffectiveAtUtc = time,
        };
        var balance = new PortfolioBalance { PortfolioId = portfolioId, Date = new(2024, 1, 2), BalanceUsd = 110m, IndexLevel = 100m };
        var run = new TaxCalculationRun(Guid.CreateVersion7(), portfolioId, 2025, "test", time);
        var settings = new TaxSettingsRevision(Guid.CreateVersion7(), ownerId, 2025, 1m, 2m, 3m, time);
        string hash = new('A', 64);
        await SaveAsync(new Portfolio(portfolioId, ownerId, "Portfolio", "USD", time), wrong, buy, sale, statement, movement, balance, run, settings);
        await SaveAsync(
            new TradeCorrection(Guid.CreateVersion7(), wrong.Id, buy.Id, ownerId, "Wrong price", time),
            new TaxLotMatchSnapshot(Guid.CreateVersion7(), run.Id, buy.Id, sale.Id,
                new RealizedTaxLotMatch(buy.Id.ToString(), sale.Id.ToString(), 1m, 100m, 4000m, 110m, 4400m, 1m, 40m, 1m, 40m)),
            new ConfiguredTaxReport(Guid.CreateVersion7(), run.Id, settings.Id, 2025, time, "test", "{}", hash),
            new AnnualPreparationDraft(Guid.CreateVersion7(), ownerId, 2025, time, "test", hash, "{}"));

        InvestmentTransaction Trade(TradeSide side, DateTimeOffset at) =>
            new(Guid.CreateVersion7(), portfolioId, instrumentId, null, side, at, 1m, 100m, 1m);
    }

    private async Task<Dictionary<string, long>> RowCountsAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.OpenConnectionAsync();
        var counts = new Dictionary<string, long>();
        foreach (string table in db.Model.GetEntityTypes().Select(entity => entity.GetTableName()!).Distinct())
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT count(*) FROM \"{table}\"";
            counts[table] = (long)(await command.ExecuteScalarAsync())!;
        }

        return counts;
    }

    private static string NewEmail() => $"account-{Guid.CreateVersion7():N}@example.test";

    private async Task<TestAccount> CreateAccountAsync(AccountRole role = AccountRole.User, string? email = null)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        AccountProvisioningResult result = await scope.ServiceProvider
            .GetRequiredService<IAccountProvisioningService>()
            .ProvisionAsync(new ProvisionAccountCommand(
                email ?? NewEmail(), "Test Investor", Password, role, SupportedLanguage.English));
        Assert.True(result.Succeeded, string.Join(" ", result.Errors));
        return new TestAccount(result.Account!.Id, result.Account.Email);
    }

    private HttpClient CreateClient() => fixture.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = true,
    });

    private async Task<HttpClient> SignInAsync(string email, string password = Password)
    {
        HttpClient client = CreateClient();
        await ExpectAsync(client, HttpMethod.Post, "/api/auth/login", new { email, password }, HttpStatusCode.OK);
        return client;
    }

    private async Task<HttpStatusCode> TrySignInAsync(string email, string password)
    {
        using HttpClient client = CreateClient();
        return await StatusAsync(client, HttpMethod.Post, "/api/auth/login", new { email, password });
    }

    /// <summary>Ends with Ukrainian. A request without a language, as older clients send it, changes nothing.</summary>
    private static async Task CheckLanguageAsync(HttpClient client, string path, string email, AccountRole role)
    {
        object Body(object? preferredLanguage) =>
            new { displayName = "Test Investor", email, role = role.ToString(), preferredLanguage };
        foreach (string language in new[] { "Russian", "English", "Ukrainian" })
        {
            JsonElement saved = await ExpectAsync(client, HttpMethod.Put, path, Body(language), HttpStatusCode.OK);
            Assert.Equal(language, Language(saved));
        }

        foreach (object wrong in new object[] { "French", "", 0, 4 })
        {
            await ExpectAsync(client, HttpMethod.Put, path, Body(wrong), HttpStatusCode.BadRequest);
        }

        await ExpectAsync(client, HttpMethod.Put, path, Body(null), HttpStatusCode.OK);
        JsonElement unchanged = await ExpectAsync(client, HttpMethod.Put, path,
            new { displayName = "Test Investor", email, role = role.ToString() }, HttpStatusCode.OK);
        Assert.Equal("Ukrainian", Language(unchanged));
    }

    private static string? Language(JsonElement account) => account.GetProperty("preferredLanguage").GetString();

    private static (string? Mode, string? Theme, int? Hue) Settings(JsonElement account)
    {
        JsonElement settings = account.GetProperty("personalization");
        JsonElement hue = settings.GetProperty("hue");
        return (settings.GetProperty("mode").GetString(), settings.GetProperty("theme").GetString(),
            hue.ValueKind == JsonValueKind.Null ? null : hue.GetInt32());
    }

    private static Task<JsonElement> MeAsync(HttpClient client) =>
        ExpectAsync(client, HttpMethod.Get, "/api/auth/me", null, HttpStatusCode.OK);

    private static async Task AssertSignedOutAsync(HttpClient client)
    {
        await ExpectAsync(client, HttpMethod.Get, "/api/auth/me", null, HttpStatusCode.Unauthorized);
        await ExpectAsync(client, HttpMethod.Get, "/api/portfolios", null, HttpStatusCode.Unauthorized);
    }

    private static async Task<HttpStatusCode> StatusAsync(
        HttpClient client, HttpMethod method, string path, object? body)
    {
        using HttpResponseMessage response = await SendAsync(client, method, path, body, csrf: true);
        return response.StatusCode;
    }

    private static async Task<JsonElement> ExpectAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        HttpStatusCode expected,
        string? code = null,
        bool csrf = true)
    {
        using HttpResponseMessage response = await SendAsync(client, method, path, body, csrf);
        string content = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{method} {path}: {response.StatusCode} {content}");
        Assert.DoesNotContain("Password123", content, StringComparison.Ordinal);
        Assert.DoesNotContain(NewPassword, content, StringComparison.Ordinal);
        JsonElement json = content.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(content);
        if (code is not null)
        {
            Assert.Equal(code, json.GetProperty("code").GetString());
        }

        return json;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, object? body, bool csrf)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (csrf && method != HttpMethod.Get)
        {
            JsonElement token = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
            request.Headers.Add("X-CSRF-TOKEN", token.GetProperty("token").GetString());
        }

        return await client.SendAsync(request);
    }

    private sealed record TestAccount(Guid Id, string Email);
}