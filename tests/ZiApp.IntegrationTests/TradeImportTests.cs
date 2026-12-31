using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.Accounts;
using ZiApp.Application.BrokerImports;
using ZiApp.Application.ExchangeRates;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Reports;
using ZiApp.Application.Trading;
using ZiApp.Domain.Accounts;
using ZiApp.Domain.ExchangeRates;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.TaxReports;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;
using ZiApp.UnitTests.BrokerImports;

namespace ZiApp.IntegrationTests;

public sealed class TradeImportTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static readonly DateTime Start = new(2025, 7, 1, 13, 30, 5);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public async Task TheFirstImportSavesEveryTradeAndTheSecondChangesNothing()
    {
        using Client owner = await SignInAsync();
        Guid portfolio = await PortfolioAsync(owner);
        string symbol = await AssetAsync();
        byte[] file = TestWorkbook.TradeRows(
            Row("103", symbol, day: 2, side: "Sell", quantity: 1.5m, price: 12.3456m, fee: 0m),
            Row("102", "EUR/USD", day: 1, side: "Sell"),
            Row("101", symbol));

        var preview = await owner.PreviewAsync(portfolio, file);
        Assert.Equal(["101", "103"], preview.Added.Select(item => item.BrokerTransactionId));
        Assert.Equal(new TradeImportRow(null, symbol, TradeSide.Sell, new(2025, 7, 3, 13, 30, 5, TimeSpan.Zero), "1.5", "12.3456", "0", "103"),
            preview.Added[1]);
        Assert.Equal((1, 0, 0, 0), (preview.CurrencyExchanges, preview.Unchanged, preview.Updated.Count, preview.NotInFile.Count));
        Assert.Empty(await owner.TradesAsync(portfolio));

        Assert.Equal(new TradeImportResult(2, 0, 0), await owner.ImportAsync(portfolio, file, preview.Version));
        var trades = await owner.TradesAsync(portfolio);
        Assert.Equal([("101", "2025-07-01T13:30:05Z", "2", "10", "1"), ("103", "2025-07-03T13:30:05Z", "1.5", "12.3456", "0")],
            trades.Select(item => (item.BrokerTransactionId!, item.ExecutedAtOriginal!, item.Quantity, item.UnitPriceUsd, item.FeeUsd)));

        var again = await owner.PreviewAsync(portfolio, file);
        Assert.Equal((0, 2, 0), (again.Added.Count, again.Unchanged, again.NotInFile.Count));
        Assert.Equal(new TradeImportResult(0, 0, 0), await owner.ImportAsync(portfolio, file, again.Version, replace: true));
        Assert.Equal(trades, await owner.TradesAsync(portfolio));
    }

    [Fact]
    public async Task MissingAssetsAreNamedAndStopTheWholeImport()
    {
        using Client owner = await SignInAsync();
        Guid portfolio = await PortfolioAsync(owner);
        string known = await AssetAsync(), missing = Symbol();
        byte[] file = TestWorkbook.TradeRows(Row("1", known), Row("2", missing), Row("3", "FAKE.EU"));

        var preview = await owner.PreviewAsync(portfolio, file);
        Assert.Equal([missing], preview.MissingAssets);
        Assert.Equal(["FAKE.EU"], preview.UnsupportedTickers);
        Assert.Empty(preview.Added);

        foreach (bool replace in new[] { false, true })
        {
            await AssertProblemAsync(await owner.SendAsync(portfolio, file, preview.Version, replace), HttpStatusCode.Conflict, "NotReady");
        }

        Assert.Empty(await owner.TradesAsync(portfolio));
    }

    [Fact]
    public async Task ChangedBrokerDataUpdatesATradeAndOwnCorrectionsWaitForAReplacement()
    {
        using Client owner = await SignInAsync();
        Guid portfolio = await PortfolioAsync(owner);
        string symbol = await AssetAsync();
        await owner.PreviewAndImportAsync(portfolio, TestWorkbook.TradeRows(Row("1", symbol), Row("2", symbol, day: 1)));
        var first = (await owner.TradesAsync(portfolio))[0];

        byte[] file = TestWorkbook.TradeRows(Row("1", symbol, fee: 3m), Row("2", symbol, day: 1));
        Assert.Equal(new TradeImportResult(0, 1, 0), await owner.PreviewAndImportAsync(portfolio, file));
        var updated = (await owner.TradesAsync(portfolio))[0];
        Assert.Equal(("3", first.FifoOrderId, "1"), (updated.FeeUsd, updated.FifoOrderId, updated.BrokerTransactionId));
        Assert.NotEqual(first.Id, updated.Id);
        var correction = Assert.Single(await owner.CorrectionsAsync(portfolio));
        Assert.Equal((first.Id, updated.Id, "Freedom24 import"), (correction.OriginalTradeId, correction.ReplacementTradeId, correction.Reason));

        // Now the owner corrects the same trade. The unchanged file must not undo that.
        using var manual = await owner.PostAsync($"/api/portfolios/{portfolio}/trades/{updated.Id}/corrections", JsonContent.Create(
            new CorrectTradeInput(new(updated.InstrumentId, TradeSide.Buy, updated.ExecutedAtOriginal!, "2", "11", "3", "1"), "Own price"),
            options: JsonOptions));
        Assert.Equal(HttpStatusCode.Created, manual.StatusCode);
        var preview = await owner.PreviewAsync(portfolio, file);
        Assert.Equal((0, 1), (preview.Updated.Count, preview.Unchanged));
        Assert.Equal(("11", "10"), (Assert.Single(preview.KeptCorrections).Current.UnitPriceUsd, preview.KeptCorrections[0].File.UnitPriceUsd));
        Assert.Equal(new TradeImportResult(0, 0, 0), await owner.ImportAsync(portfolio, file, preview.Version));
        Assert.Equal("11", (await owner.TradesAsync(portfolio))[0].UnitPriceUsd);

        Assert.Equal(new TradeImportResult(0, 1, 0), await owner.ImportAsync(portfolio, file, preview.Version, replace: true));
        Assert.Equal("10", (await owner.TradesAsync(portfolio))[0].UnitPriceUsd);
    }

    [Fact]
    public async Task ReplacementDeletesTradesThatAreNotInTheFileWithTheirHistory()
    {
        using Client owner = await SignInAsync();
        using Client other = await SignInAsync();
        Guid portfolio = await PortfolioAsync(owner), second = await PortfolioAsync(owner), foreign = await PortfolioAsync(other);
        string symbol = await AssetAsync();
        byte[] all = TestWorkbook.TradeRows(Row("1", symbol), Row("2", symbol, day: 1), Row("3", symbol, day: 2));
        foreach (var (client, id) in new[] { (owner, portfolio), (owner, second), (other, foreign) })
        {
            await client.PreviewAndImportAsync(id, all);
        }

        // Trade 1 also gets a correction, which has to disappear with it.
        await owner.PreviewAndImportAsync(portfolio, TestWorkbook.TradeRows(Row("1", symbol, fee: 5m)));
        byte[] file = TestWorkbook.TradeRows(Row("3", symbol, day: 2), Row("4", symbol, day: 3));

        // The normal import never deletes.
        var preview = await owner.PreviewAsync(portfolio, file);
        Assert.Equal(["1", "2"], preview.NotInFile.Select(item => item.BrokerTransactionId));
        Assert.Equal(new TradeImportResult(1, 0, 0), await owner.ImportAsync(portfolio, file, preview.Version));
        Assert.Equal(4, (await owner.TradesAsync(portfolio)).Count);

        Assert.Equal(new TradeImportResult(0, 0, 2), await owner.PreviewAndImportAsync(portfolio, file, replace: true));
        Assert.Equal(["3", "4"], (await owner.TradesAsync(portfolio, all: true)).Select(item => item.BrokerTransactionId));
        Assert.Empty(await owner.CorrectionsAsync(portfolio));
        Assert.Equal(3, (await owner.TradesAsync(second, all: true)).Count);
        Assert.Equal(3, (await other.TradesAsync(foreign, all: true)).Count);

        Assert.Equal(new TradeImportResult(2, 0, 0), await owner.PreviewAndImportAsync(portfolio, all));
    }

    [Fact]
    public async Task ASavedTaxReportSurvivesTheDeletionOfItsTrades()
    {
        using Client owner = await SignInAsync();
        Guid portfolio = await PortfolioAsync(owner);
        string symbol = await AssetAsync(), kept = await AssetAsync();
        await owner.PreviewAndImportAsync(portfolio, TestWorkbook.TradeRows(
            Row("1", symbol), Row("2", symbol, day: 1, side: "Sell"), Row("3", symbol, day: 2)));
        await ResolveRatesAsync(owner.Id, portfolio);
        using var created = await owner.PostAsync($"/api/portfolios/{portfolio}/tax-reports", JsonContent.Create(new CreateReportInput(2025)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string path = created.Headers.Location!.ToString(), saved = await owner.Http.GetStringAsync(path);

        // Trade 1 now has two versions, and the report uses the first one.
        Assert.Equal(new TradeImportResult(0, 1, 0), await owner.PreviewAndImportAsync(portfolio, TestWorkbook.TradeRows(Row("1", symbol, fee: 2m))));
        Assert.Equal(new TradeImportResult(1, 0, 3),
            await owner.PreviewAndImportAsync(portfolio, TestWorkbook.TradeRows(Row("9", kept)), replace: true));

        Assert.Equal(["9"], (await owner.TradesAsync(portfolio)).Select(item => item.BrokerTransactionId));
        // The report used trades 1 and 2. Trade 3 was never matched with a sale, so nothing needs it.
        Assert.Equal([("1", true), ("1", true), ("2", true), ("9", false)], (await owner.TradesAsync(portfolio, all: true))
            .Select(item => (item.BrokerTransactionId!, item.IsSuperseded)).Order());
        Assert.Equal(saved, await owner.Http.GetStringAsync(path));
        using var holdings = JsonDocument.Parse(await owner.Http.GetStringAsync($"/api/portfolios/{portfolio}/holdings"));
        Assert.Contains(kept, holdings.RootElement.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(symbol, holdings.RootElement.ToString(), StringComparison.Ordinal);

        // A later file can bring them back as new trades.
        Assert.Equal(new TradeImportResult(2, 0, 0), await owner.PreviewAndImportAsync(portfolio,
            TestWorkbook.TradeRows(Row("1", symbol), Row("2", symbol, day: 1, side: "Sell"))));
    }

    [Fact]
    public async Task SalesWithoutEnoughPurchasesStopTheImportUntilASplitIsRecorded()
    {
        using Client owner = await SignInAsync();
        Guid portfolio = await PortfolioAsync(owner);
        string symbol = await AssetAsync();
        byte[] file = TestWorkbook.TradeRows(Row("1", symbol), Row("2", symbol, day: 4, side: "Sell", quantity: 6m));

        var preview = await owner.PreviewAsync(portfolio, file);
        Assert.Equal([symbol], preview.Oversold);
        Assert.Equal([symbol], preview.OversoldAfterReplacement);
        await AssertProblemAsync(await owner.SendAsync(portfolio, file, preview.Version), HttpStatusCode.Conflict, "NotReady");
        Assert.Empty(await owner.TradesAsync(portfolio));

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Guid asset = (await db.Instruments.SingleAsync(item => item.Symbol == symbol)).Id;
            db.StockSplits.Add(new(Guid.CreateVersion7(), asset, new DateTimeOffset(Start.AddDays(2), TimeSpan.Zero), 3m, 1m));
            await db.SaveChangesAsync();
        }

        // The old preview no longer describes what would happen.
        await AssertProblemAsync(await owner.SendAsync(portfolio, file, preview.Version), HttpStatusCode.Conflict, "Changed");
        Assert.Equal(new TradeImportResult(2, 0, 0), await owner.PreviewAndImportAsync(portfolio, file));
    }

    [Fact]
    public async Task OnlyThePreviewedChangesAreSavedAndOnlyOnce()
    {
        using Client owner = await SignInAsync();
        Guid portfolio = await PortfolioAsync(owner);
        string symbol = await AssetAsync();
        byte[] file = TestWorkbook.TradeRows(Row("1", symbol), Row("2", symbol, day: 1));
        var preview = await owner.PreviewAsync(portfolio, file);

        foreach (string version in new[] { "", "0", preview.Version.ToLowerInvariant() })
        {
            using var refused = await owner.SendAsync(portfolio, file, version);
            Assert.Contains(refused.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Conflict });
        }

        byte[] another = TestWorkbook.TradeRows(Row("1", symbol), Row("2", symbol, day: 1, quantity: 5m));
        await AssertProblemAsync(await owner.SendAsync(portfolio, another, preview.Version), HttpStatusCode.Conflict, "Changed");
        Assert.Empty(await owner.TradesAsync(portfolio));

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(index =>
            owner.SendAsync(portfolio, file, preview.Version, replace: index % 2 == 0)));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal(3, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        foreach (var response in responses) { response.Dispose(); }
        Assert.Equal(2, (await owner.TradesAsync(portfolio, all: true)).Count);
    }

    [Fact]
    public async Task UnusableFilesAndArchivedPortfoliosAreRefused()
    {
        using Client owner = await SignInAsync();
        Guid portfolio = await PortfolioAsync(owner);
        string symbol = await AssetAsync();
        byte[] valid = TestWorkbook.TradeRows(Row("1", symbol));
        await owner.PreviewAndImportAsync(portfolio, valid);
        foreach (var (file, code, subject) in new (byte[], string, string?)[]
        {
            (TestWorkbook.CashFlow("Deposit"), "UnsupportedFile", null),
            (new byte[1024 * 1024], "UnsupportedFile", null),
            (TestWorkbook.TradeRows(Row("1", symbol), Row("1", symbol)), "InvalidRow", "3"),
            // In a replacement, a file without trades would delete everything.
            (TestWorkbook.TradeRows(), "NoTrades", null),
            (TestWorkbook.TradeRows(Row("5", "EUR/USD", side: "Sell")), "NoTrades", null),
        })
        {
            await AssertProblemAsync(await owner.SendPreviewAsync(portfolio, file), HttpStatusCode.BadRequest, code, subject);
            await AssertProblemAsync(await owner.SendAsync(portfolio, file, "any", replace: true), HttpStatusCode.BadRequest, code, subject);
        }

        using var archive = await owner.PostAsync($"/api/portfolios/{portfolio}/archive", null);
        archive.EnsureSuccessStatusCode();
        await AssertProblemAsync(await owner.SendPreviewAsync(portfolio, valid), HttpStatusCode.Conflict, "Archived");
        await AssertProblemAsync(await owner.SendAsync(portfolio, valid, "any", replace: true), HttpStatusCode.Conflict, "Archived");
        Assert.Single(await owner.TradesAsync(portfolio));
    }

    [Fact]
    public async Task OnlyTheOwnerWithACsrfTokenCanImport()
    {
        using Client owner = await SignInAsync(), stranger = await SignInAsync(), admin = await SignInAsync(AccountRole.SuperAdmin);
        using var anonymous = new Client(fixture.CreateClient(), Guid.Empty);
        Guid portfolio = await PortfolioAsync(owner);
        byte[] file = TestWorkbook.TradeRows(Row("1", await AssetAsync()));
        string version = (await owner.PreviewAsync(portfolio, file)).Version;
        foreach (var (client, token, expected) in new[]
        {
            (anonymous, "", HttpStatusCode.Unauthorized),
            (admin, admin.Token, HttpStatusCode.Forbidden),
            (stranger, stranger.Token, HttpStatusCode.NotFound),
            (owner, "", HttpStatusCode.BadRequest),
            (owner, "invalid", HttpStatusCode.BadRequest),
        })
        {
            client.Token = token;
            using var preview = await client.SendPreviewAsync(portfolio, file);
            using var import = await client.SendAsync(portfolio, file, version, replace: true);
            Assert.Equal((expected, expected), (preview.StatusCode, import.StatusCode));
        }

        Assert.Empty(await owner.TradesAsync(portfolio));
    }

    private static string[] Row(string number, string symbol, int day = 0, string side = "Buy", decimal quantity = 2m, decimal price = 10m, decimal fee = 1m) =>
        TestWorkbook.Trade(number, Start.AddDays(day), symbol.Contains('/', StringComparison.Ordinal) || symbol.Contains('.', StringComparison.Ordinal)
            ? symbol : symbol + ".US", side, quantity, price, fee, Start.Date.AddDays(day + 1));

    private static string Symbol() => "T" + Guid.CreateVersion7().ToString("N")[^20..].ToUpperInvariant();

    private async Task<string> AssetAsync()
    {
        string symbol = Symbol();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Instruments.Add(new(Guid.CreateVersion7(), symbol, "TEST", "Invented asset", InstrumentType.Etf, "USD"));
        await db.SaveChangesAsync();
        return symbol;
    }

    private static async Task<Guid> PortfolioAsync(Client owner)
    {
        using var response = await owner.PostAsync("/api/portfolios", JsonContent.Create(new { name = Symbol(), baseCurrencyCode = "USD" }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<PortfolioDetails>(await response.Content.ReadFromJsonAsync<PortfolioDetails>(JsonOptions)).Id;
    }

    private async Task ResolveRatesAsync(Guid actor, Guid portfolio)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        foreach (var trade in await db.InvestmentTransactions.Where(item => item.PortfolioId == portfolio).ToListAsync())
        {
            var date = DateOnly.FromDateTime(trade.ExecutedAtUtc.DateTime);
            var rate = await db.ExchangeRates.SingleOrDefaultAsync(item => item.EffectiveDate == date)
                ?? new ExchangeRate(Guid.CreateVersion7(), "USD", date, 41m, NbuRateSource.Key, DateTimeOffset.UtcNow,
                    date, "https://bank.gov.ua/test-fixture", ReportSnapshot.Hash("[]"), "[]");
            if (db.Entry(rate).State == EntityState.Detached) { db.ExchangeRates.Add(rate); }
            trade.ResolveExchangeRate(rate, date, TradeRatePolicy.Version, actor, DateTimeOffset.UtcNow);
        }

        await db.SaveChangesAsync();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            Assert.True(response.Headers.CacheControl?.NoStore);
            return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(JsonOptions));
        }
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, string? subject = null)
    {
        using (response)
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal((status, code, subject), (response.StatusCode, problem.RootElement.GetProperty("code").GetString(),
                problem.RootElement.GetProperty("subject").GetString()));
        }
    }

    private async Task<Client> SignInAsync(AccountRole role = AccountRole.User)
    {
        const string password = "Importing!Testing123";
        string email = $"trades-{Guid.CreateVersion7():N}@example.test";
        Guid id;
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IAccountProvisioningService>()
                .ProvisionAsync(new ProvisionAccountCommand(email, "Trade importer", password, role, SupportedLanguage.English));
            Assert.True(result.Succeeded, string.Join(" ", result.Errors));
            id = Assert.IsType<ProvisionedAccount>(result.Account).Id;
        }

        var client = new Client(fixture.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true }), id);
        await client.RefreshTokenAsync();
        using var login = await client.PostAsync("/api/auth/login", JsonContent.Create(new { email, password }));
        login.EnsureSuccessStatusCode();
        await client.RefreshTokenAsync();
        return client;
    }

    private sealed class Client(HttpClient http, Guid id) : IDisposable
    {
        public HttpClient Http { get; } = http;
        public Guid Id { get; } = id;
        public string Token { get; set; } = "";

        public Task<HttpResponseMessage> SendPreviewAsync(Guid portfolio, byte[] file) =>
            PostAsync($"/api/portfolios/{portfolio}/trades/import/preview", Form(file));

        public async Task<TradeImportPreview> PreviewAsync(Guid portfolio, byte[] file) =>
            await ReadAsync<TradeImportPreview>(await SendPreviewAsync(portfolio, file));

        public Task<HttpResponseMessage> SendAsync(Guid portfolio, byte[] file, string version, bool replace = false)
        {
            var form = Form(file);
            form.Add(new StringContent(version), "version");
            form.Add(new StringContent(replace ? "true" : "false"), "replace");
            return PostAsync($"/api/portfolios/{portfolio}/trades/import", form);
        }

        public async Task<TradeImportResult> ImportAsync(Guid portfolio, byte[] file, string version, bool replace = false) =>
            await ReadAsync<TradeImportResult>(await SendAsync(portfolio, file, version, replace));

        public async Task<TradeImportResult> PreviewAndImportAsync(Guid portfolio, byte[] file, bool replace = false) =>
            await ImportAsync(portfolio, file, (await PreviewAsync(portfolio, file)).Version, replace);

        public async Task<IReadOnlyList<TradeDetails>> TradesAsync(Guid portfolio, bool all = false) =>
            (await ReadAsync<TradingPage<TradeDetails>>(await Http.GetAsync(
                $"/api/portfolios/{portfolio}/trades?pageSize=100&includeSuperseded={all}"))).Items;

        public async Task<IReadOnlyList<CorrectionDetails>> CorrectionsAsync(Guid portfolio) =>
            (await ReadAsync<TradingPage<CorrectionDetails>>(await Http.GetAsync($"/api/portfolios/{portfolio}/trades/corrections"))).Items;

        private static MultipartFormDataContent Form(byte[] file) => new() { { new ByteArrayContent(file), "file", "Trades.xlsx" } };

        public async Task<HttpResponseMessage> PostAsync(string path, HttpContent? content)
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
