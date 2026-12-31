using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.Accounts;
using ZiApp.Application.BrokerImports;
using ZiApp.Application.Trading;
using ZiApp.Domain.Accounts;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;
using ZiApp.UnitTests.BrokerImports;

namespace ZiApp.IntegrationTests;

public sealed class InstrumentImportTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private const string AddPath = "/api/instruments/import";
    private const string PreviewPath = AddPath + "/preview";
    private const string DeletePath = "/api/instruments/delete";
    private const string UsagePath = "/api/instruments/usage";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public async Task PreviewSeparatesMissingExistingAndUnsupportedAssetsWithoutSavingAnything()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        string known = Symbol(), missing = Symbol(), named = Symbol();
        using var added = await admin.AddAsync(new InstrumentInput(known, "Known asset", InstrumentType.Stock));
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        int before = await CountAsync();

        using var response = await admin.PreviewAsync(
            ("Trades.xlsx", TestWorkbook.Trades(known + ".US", missing + ".US", named + ".US", "EUR/USD", "FAKE.EU")),
            ("cash_flow.xlsx", TestWorkbook.CashFlow($"Dividends on security (Invented Fund ETF ({named}.US)), record date 2025-01-02.")));
        var preview = await ReadAsync<AssetImportPreview>(response);

        Assert.Equal(new BrokerAsset[] { new(missing, null), new(named, "Invented Fund ETF") }.OrderBy(item => item.Symbol, StringComparer.Ordinal),
            preview.Missing);
        Assert.Equal(known, Assert.Single(preview.Existing).Symbol);
        Assert.Equal(["FAKE.EU"], preview.UnsupportedTickers);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(before, await CountAsync());
    }

    [Fact]
    public async Task CompletedAssetsAreAddedAndNoLongerMissing()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        string first = Symbol(), second = Symbol();
        using var response = await admin.AddAsync(
            new InstrumentInput(first, " First Fund ", InstrumentType.Etf),
            new InstrumentInput(second, "Second Company", InstrumentType.Stock, TestIsin.Create()));
        var result = await ReadAsync<AssetImportResult>(response);

        Assert.Equal([first, second], result.Added.Select(item => item.Symbol));
        Assert.Equal(("First Fund", "USD"), (result.Added[0].Name, result.Added[0].CurrencyCode));
        using var get = await admin.Http.GetAsync($"/api/instruments/{result.Added[0].Id}");
        Assert.Equal(result.Added[0], await ReadAsync<InstrumentDetails>(get));

        using var again = await admin.PreviewAsync(("Trades.xlsx", TestWorkbook.Trades(first + ".US", second + ".US")));
        var preview = await ReadAsync<AssetImportPreview>(again);
        Assert.Empty(preview.Missing);
        Assert.Equal(2, preview.Existing.Count);
    }

    [Fact]
    public async Task OneRejectedAssetLeavesTheCatalogUnchanged()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        string isin = TestIsin.Create();
        var valid = new InstrumentInput(Symbol(), "Valid", InstrumentType.Stock, isin);
        using var saved = await admin.AddAsync(valid);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        int before = await CountAsync();
        var other = valid with { Symbol = Symbol(), Isin = null };

        await AssertProblemAsync(await admin.AddAsync(other, valid with { Isin = null }), HttpStatusCode.Conflict, "Duplicate", valid.Symbol);
        string sameIsin = Symbol();
        await AssertProblemAsync(await admin.AddAsync(other, valid with { Symbol = sameIsin }), HttpStatusCode.Conflict, "Duplicate", sameIsin);
        await AssertProblemAsync(await admin.AddAsync(other, other with { Symbol = other.Symbol.ToLowerInvariant() }),
            HttpStatusCode.Conflict, "Duplicate", other.Symbol);
        await AssertProblemAsync(await admin.AddAsync(other, valid with { Symbol = "BAD", Name = " " }),
            HttpStatusCode.BadRequest, "InvalidInput", "BAD");
        await AssertProblemAsync(await admin.AddAsync(), HttpStatusCode.BadRequest, "InvalidInput", null);
        Assert.Equal(before, await CountAsync());
    }

    [Fact]
    public async Task ChangedNamesAreOfferedAndSavedWithoutTouchingOtherDetails()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        var asset = await CreateAsync(admin, "Old name", TestIsin.Create());
        var same = await CreateAsync(admin, "Same name");
        var preview = await ReadAsync<AssetImportPreview>(await admin.PreviewAsync(("cash_flow.xlsx", TestWorkbook.CashFlow(
            $"Dividends on security (New  name ({asset.Symbol}.US)), record date 2025-01-02.",
            $"Dividends on security (Same name ({same.Symbol}.US)), record date 2025-01-02."))));

        Assert.Equal(new AssetRename(asset.Id, asset.Symbol, "Old name", "New name"), Assert.Single(preview.Renamed));
        await AssertProblemAsync(await admin.SaveAsync(new([], [new(asset.Id, "\u041d\u0430\u0437\u0432\u0430")])),
            HttpStatusCode.BadRequest, "InvalidInput", null);
        await AssertProblemAsync(await admin.SaveAsync(new([], [new(asset.Id, "New name"), new(Guid.CreateVersion7(), "Gone")])),
            HttpStatusCode.Conflict, "Changed", null);
        Assert.Equal(asset, await GetAsync(admin, asset.Id));

        Assert.Equal((0, 1, 0), Counts(await ReadAsync<AssetImportResult>(await admin.SaveAsync(new([], [new(asset.Id, "New name")])))));
        Assert.Equal(asset with { Name = "New name" }, await GetAsync(admin, asset.Id));
    }

    [Fact]
    public async Task ReplacementDeletesUnusedAssetsWithTheirSplitsAndPrices()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        InstrumentDetails kept = await CreateAsync(admin, "Kept"), removed = await CreateAsync(admin, "Removed");
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var time = new DateTimeOffset(2025, 1, 2, 21, 0, 0, TimeSpan.Zero);
            var original = new StockSplit(Guid.CreateVersion7(), removed.Id, time, 2m, 1m);
            original.Supersede();
            db.AddRange(original, new StockSplit(Guid.CreateVersion7(), removed.Id, time, 3m, 1m, original.FifoOrderId, "2025-01-02T21:00:00Z",
                null, time, "https://example.test/split", original.Id, "Wrong ratio"));
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO daily_closes (id, series, instrument_id, currency, source, source_symbol, session_date, closed_at_utc, revision, level)
                VALUES ({Guid.CreateVersion7()}, 'RawSecurity', {removed.Id}, 'USD', 'test', {removed.Symbol}, {new DateOnly(2025, 1, 2)}, {time}, 1, 10)
                """);
        }

        string added = Symbol();
        var preview = await ReadAsync<AssetImportPreview>(await admin.PreviewAsync(
            ("Trades.xlsx", TestWorkbook.Trades(kept.Symbol + ".US", added + ".US"))));
        Assert.Contains(new AssetUsage(removed.Id, removed.Symbol, "Removed", false, 1), preview.NotInFiles);
        Assert.DoesNotContain(preview.NotInFiles, item => item.Id == kept.Id);

        // One rejected part leaves everything as it was.
        var input = new InstrumentInput(added, "Added", InstrumentType.Stock);
        await AssertProblemAsync(await admin.SaveAsync(new([input with { Symbol = kept.Symbol }], null, [removed.Id])),
            HttpStatusCode.Conflict, "Duplicate", kept.Symbol);
        await AssertProblemAsync(await admin.SaveAsync(new([input], null, [removed.Id, Guid.CreateVersion7()])),
            HttpStatusCode.Conflict, "Changed", null);
        Assert.Equal(removed, await GetAsync(admin, removed.Id));

        Assert.Equal((1, 0, 1), Counts(await ReadAsync<AssetImportResult>(await admin.SaveAsync(new([input], null, [removed.Id])))));
        using var gone = await admin.Http.GetAsync($"/api/instruments/{removed.Id}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(kept, await GetAsync(admin, kept.Id));
        // The symbol is free again.
        await CreateAsync(admin, "Back", symbol: removed.Symbol);
    }

    [Fact]
    public async Task AdministratorsDeleteSeveralUnusedAssetsAtOnce()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        InstrumentDetails first = await CreateAsync(admin, "First"), second = await CreateAsync(admin, "Second"), kept = await CreateAsync(admin, "Kept");
        await AssertProblemAsync(await admin.DeleteAsync(), HttpStatusCode.BadRequest, "InvalidInput", null);
        await AssertProblemAsync(await admin.DeleteAsync(first.Id, first.Id), HttpStatusCode.BadRequest, "InvalidInput", null);
        await AssertProblemAsync(await admin.DeleteAsync(first.Id, Guid.CreateVersion7()), HttpStatusCode.Conflict, "Changed", null);
        Assert.Equal(first, await GetAsync(admin, first.Id));

        Assert.Equal((0, 0, 2), Counts(await ReadAsync<AssetImportResult>(await admin.DeleteAsync(first.Id, second.Id))));
        var left = (await ReadAsync<List<AssetUsage>>(await admin.Http.GetAsync(UsagePath))).Select(item => item.Id).ToList();
        Assert.Contains(kept.Id, left);
        Assert.DoesNotContain(first.Id, left);
        Assert.DoesNotContain(second.Id, left);
    }

    [Theory]
    [InlineData("trade")]
    [InlineData("superseded trade")]
    [InlineData("dividend")]
    public async Task AnAssetInUseStopsTheWholeReplacement(string usage)
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        InstrumentDetails used = await CreateAsync(admin, "Used"), unused = await CreateAsync(admin, "Unused");
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var time = new DateTimeOffset(2025, 1, 2, 15, 0, 0, TimeSpan.Zero);
            Guid owner = await db.UserAccounts.Select(item => item.Id).FirstAsync();
            var portfolio = new Portfolio(Guid.CreateVersion7(), owner, "Invented " + usage, "USD", time);
            db.Add(portfolio);
            await db.SaveChangesAsync();
            if (usage == "dividend")
            {
                var statement = new PortfolioCashStatement { PortfolioId = portfolio.Id, Revision = 1, OpeningAtUtc = time, OpeningUsd = 0m };
                statement.Movements.Add(new() { StatementId = statement.Id, Line = 1, Kind = CashMovementKind.NetDividend, AmountUsd = 1m,
                    EffectiveAtOriginal = "2025-01-02T15:00:00Z", EffectiveAtUtc = time, InstrumentId = used.Id });
                db.Add(statement);
                await db.SaveChangesAsync();
            }
            else
            {
                var trade = new InvestmentTransaction(Guid.CreateVersion7(), portfolio.Id, used.Id, null, TradeSide.Buy, time, 1m, 1m, 0m);
                if (usage != "trade") { trade.Supersede(); }
                db.Add(trade);
                await db.SaveChangesAsync();
            }
        }

        var preview = await ReadAsync<AssetImportPreview>(await admin.PreviewAsync(("Trades.xlsx", TestWorkbook.Trades(Symbol() + ".US"))));
        Assert.True(preview.NotInFiles.Single(item => item.Id == used.Id).IsUsed);
        Assert.False(preview.NotInFiles.Single(item => item.Id == unused.Id).IsUsed);

        string added = Symbol();
        await AssertProblemAsync(await admin.SaveAsync(new([new(added, "Added", InstrumentType.Stock)],
            [new(unused.Id, "Renamed")], [used.Id])), HttpStatusCode.Conflict, "InUse", used.Symbol);
        await AssertProblemAsync(await admin.SaveAsync(new([], null, [unused.Id, used.Id])), HttpStatusCode.Conflict, "InUse", used.Symbol);
        await AssertProblemAsync(await admin.DeleteAsync(unused.Id, used.Id), HttpStatusCode.Conflict, "InUse", used.Symbol);
        await AssertProblemAsync(await admin.DeleteAsync(used.Id), HttpStatusCode.Conflict, "InUse", used.Symbol);
        Assert.Equal((used, unused), (await GetAsync(admin, used.Id), await GetAsync(admin, unused.Id)));
        var catalog = await ReadAsync<List<AssetUsage>>(await admin.Http.GetAsync(UsagePath));
        Assert.Contains(new AssetUsage(used.Id, used.Symbol, "Used", true, 0), catalog);
        Assert.Contains(new AssetUsage(unused.Id, unused.Symbol, "Unused", false, 0), catalog);
        var after = await ReadAsync<AssetImportPreview>(await admin.PreviewAsync(("Trades.xlsx", TestWorkbook.Trades(added + ".US"))));
        Assert.Equal(added, Assert.Single(after.Missing).Symbol);
    }

    [Fact]
    public async Task UnsupportedFilesAreNamedAndEmptyUploadsAreRefused()
    {
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        byte[] trades = TestWorkbook.Trades("DEMO.US");
        await AssertProblemAsync(await admin.PreviewAsync(("Trades.xlsx", trades), ("balance.xlsx", TestWorkbook.Create(["Date", "Balance"]))),
            HttpStatusCode.BadRequest, "UnsupportedFile", "balance.xlsx");
        await AssertProblemAsync(await admin.PreviewAsync(("noise.xlsx", new byte[1024 * 1024])),
            HttpStatusCode.BadRequest, "UnsupportedFile", "noise.xlsx");
        await AssertProblemAsync(await admin.PreviewAsync(("notes.xlsx", [1, 2, 3])), HttpStatusCode.BadRequest, "UnsupportedFile", "notes.xlsx");
        await AssertProblemAsync(await admin.PreviewAsync([.. Enumerable.Range(0, 11).Select(index => ($"{index}.xlsx", trades))]),
            HttpStatusCode.BadRequest, "InvalidInput", null);

        using var none = await admin.PreviewAsync();
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        using var large = await admin.PreviewAsync(("large.xlsx", new byte[(2 * 1024 * 1024) + 1]));
        Assert.Contains(large.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge });
    }

    [Fact]
    public async Task OnlySignedInAdministratorsWithACsrfTokenCanImport()
    {
        var file = ("Trades.xlsx", new byte[1024 * 1024]);
        var input = new InstrumentInput(Symbol(), "Not saved", InstrumentType.Stock);
        using Client user = await SignInAsync(AccountRole.User);
        using Client admin = await SignInAsync(AccountRole.SuperAdmin);
        InstrumentDetails kept = await CreateAsync(admin, "Kept");
        int before = await CountAsync();
        using var anonymous = new Client(fixture.CreateClient());
        foreach (var (client, token, expected) in new[]
        {
            (anonymous, "", HttpStatusCode.Unauthorized),
            (user, user.Token, HttpStatusCode.Forbidden),
            (admin, "", HttpStatusCode.BadRequest),
            (admin, "invalid", HttpStatusCode.BadRequest),
        })
        {
            client.Token = token;
            using var preview = await client.PreviewAsync(file);
            using var add = await client.AddAsync(input);
            using var delete = await client.DeleteAsync(kept.Id);
            Assert.Equal((expected, expected, expected), (preview.StatusCode, add.StatusCode, delete.StatusCode));
            using var usage = await client.Http.GetAsync(UsagePath);
            Assert.Equal(client == admin ? HttpStatusCode.OK : expected, usage.StatusCode);
        }

        Assert.Equal(before, await CountAsync());
    }

    private static string Symbol() => "I" + Guid.CreateVersion7().ToString("N")[^20..].ToUpperInvariant();

    private static (int, int, int) Counts(AssetImportResult result) => (result.Added.Count, result.Renamed, result.Deleted);

    private static async Task<InstrumentDetails> CreateAsync(Client admin, string name, string? isin = null, string? symbol = null) =>
        (await ReadAsync<AssetImportResult>(await admin.AddAsync(
            new InstrumentInput(symbol ?? Symbol(), name, InstrumentType.Etf, isin)))).Added[0];

    private static async Task<InstrumentDetails> GetAsync(Client admin, Guid id) =>
        await ReadAsync<InstrumentDetails>(await admin.Http.GetAsync($"/api/instruments/{id}"));

    private async Task<int> CountAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Instruments.CountAsync();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(JsonOptions));
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, string? subject)
    {
        using (response)
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal((status, code, subject), (response.StatusCode, problem.RootElement.GetProperty("code").GetString(),
                problem.RootElement.GetProperty("subject").GetString()));
        }
    }

    private async Task<Client> SignInAsync(AccountRole role)
    {
        const string password = "Importing!Testing123";
        string email = $"import-{Guid.CreateVersion7():N}@example.test";
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IAccountProvisioningService>()
                .ProvisionAsync(new ProvisionAccountCommand(email, "Importer", password, role, SupportedLanguage.English));
            Assert.True(result.Succeeded, string.Join(" ", result.Errors));
        }

        var client = new Client(fixture.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true }));
        await client.RefreshTokenAsync();
        using var login = await client.PostAsync("/api/auth/login", JsonContent.Create(new { email, password }));
        login.EnsureSuccessStatusCode();
        await client.RefreshTokenAsync();
        return client;
    }

    private sealed class Client(HttpClient http) : IDisposable
    {
        public HttpClient Http { get; } = http;
        public string Token { get; set; } = "";

        public Task<HttpResponseMessage> AddAsync(params InstrumentInput[] instruments) =>
            SaveAsync(new(instruments));

        public Task<HttpResponseMessage> SaveAsync(AssetImportInput input) =>
            PostAsync(AddPath, JsonContent.Create(input, options: JsonOptions));

        public Task<HttpResponseMessage> DeleteAsync(params Guid[] ids) =>
            PostAsync(DeletePath, JsonContent.Create(new DeleteAssetsInput(ids), options: JsonOptions));

        public Task<HttpResponseMessage> PreviewAsync(params (string Name, byte[] Content)[] files)
        {
            var form = new MultipartFormDataContent();
            foreach (var (name, content) in files) { form.Add(new ByteArrayContent(content), "files", name); }
            return PostAsync(PreviewPath, form);
        }

        public async Task<HttpResponseMessage> PostAsync(string path, HttpContent content)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            if (Token.Length > 0) { request.Headers.Add("X-CSRF-TOKEN", Token); }
            return await Http.SendAsync(request);
        }

        public async Task RefreshTokenAsync()
        {
            using var document = JsonDocument.Parse(await Http.GetStringAsync("/api/auth/csrf"));
            Token = Assert.IsType<string>(document.RootElement.GetProperty("token").GetString());
        }

        public void Dispose() => Http.Dispose();
    }
}
