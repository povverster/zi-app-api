using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.BrokerImports;
using ZiApp.Application.Portfolios;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;
using ZiApp.UnitTests.BrokerImports;

namespace ZiApp.IntegrationTests;

public sealed partial class PortfolioTests
{
    private static readonly DateTime CashDay = new(2025, 7, 1, 10, 0, 0);

    private static readonly JsonSerializerOptions CashJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public async Task ANewerExportConfirmsTheDaysWithoutOperations()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Quiet months");
        byte[] trades = TestWorkbook.TradeRows();
        byte[] cash = TestWorkbook.CashRows(TestWorkbook.Cash("1", CashDay, "Card payment", 100m));

        // A time in the future is wrong, so only the last operation counts.
        var wrong = await PreviewCashAsync(owner, portfolio.Id, TestWorkbook.ExportedAt(cash, "2099-01-01T10:00:00Z"), trades);
        Assert.Equal((CashUtc(CashDay), CashUtc(CashDay)), (wrong.LastOperationAtUtc, wrong.KnownThroughUtc));
        await CashImportAsync(owner, portfolio.Id, cash, trades, (await PreviewCashAsync(owner, portfolio.Id, cash, trades)).Version);

        byte[] newer = TestWorkbook.ExportedAt(cash, "2026-01-01T10:00:00Z");
        var preview = await PreviewCashAsync(owner, portfolio.Id, newer, trades);
        DateTimeOffset through = new(2025, 12, 31, 23, 59, 59, TimeSpan.Zero);
        Assert.Equal((0, 1, true, through), (preview.Added.Count, preview.Unchanged, preview.CanImport, preview.KnownThroughUtc));
        await CashImportAsync(owner, portfolio.Id, newer, trades, preview.Version);

        string path = $"/api/portfolios/{portfolio.Id}";
        var saved = await owner.Client.GetFromJsonAsync<CashStatementDetails>(path + "/performance/cash", CashJson);
        Assert.Equal((2, through, through), (saved!.Revision, saved.FlowsConfirmedThroughUtc, saved.DividendsConfirmedThroughUtc));
        var dividends = await owner.Client.GetFromJsonAsync<JsonElement>(path + "/dividends");
        Assert.Equal("2025-12-31", dividends.GetProperty("knownThrough").GetString());
        Assert.False((await PreviewCashAsync(owner, portfolio.Id, newer, trades)).CanImport);
    }

    [Fact]
    public async Task CashImportSavesOneStatementThatTheSameFilesDoNotChange()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Cash import");
        var (symbol, instrumentId) = await CashAssetAsync();
        await CashTradeAsync(portfolio.Id, instrumentId, CashDay.AddHours(4));
        byte[] trades = TestWorkbook.TradeRows(TestWorkbook.Trade("50", CashDay.AddHours(3), "EUR/USD", "Sell", 50m, 1.1m, 0m));
        byte[] cash = TestWorkbook.CashRows(
            TestWorkbook.Cash("1", CashDay, "Card payment", 100m, "Deposit with a bank card"),
            TestWorkbook.Cash("2", CashDay.AddSeconds(1), "Other fees", -2m, "amount for calculating the commission 100  Commission is 2 (2%)"),
            TestWorkbook.Cash("3", CashDay.AddHours(2), "Bank transfer", 50m, "FICTIONAL PERSON", "EUR"),
            TestWorkbook.Cash("4", CashDay.AddHours(4), "Trading fee", -1m, $"Fee (Trade 51 buy {symbol}.US )"),
            TestWorkbook.Cash("5", CashDay.AddDays(1), "Dividends", 20m, CashDividend(symbol)),
            TestWorkbook.Cash("6", CashDay.AddDays(1), "Taxes", -3m, $"Corporate action tax on security ( {symbol}.US ), record date 2025-06-30 ."),
            TestWorkbook.Cash("7", CashDay.AddDays(2), "Negative cash balance fee", -0.5m),
            TestWorkbook.Cash("8", CashDay.AddDays(200), "Dividends", -20m, "Reverted: " + CashDividend(symbol)),
            TestWorkbook.Cash("9", CashDay.AddDays(201), "Dividends", 20m, CashDividend(symbol)));

        using var previewResponse = await CashPreviewAsync(owner, portfolio.Id, cash, trades);
        Assert.DoesNotContain("FICTIONAL", await previewResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var preview = await ReadCashAsync<CashImportPreview>(previewResponse);
        Assert.Equal(new CashImportTotals("153", "2", "17", "3", "0.5"), preview.Totals);
        Assert.Equal((6, 0, 0, true, false), (preview.Added.Count, preview.Updated.Count, preview.Unchanged, preview.CanImport, preview.CanReplace));
        Assert.Equal(new CashImportRow(CashMovementKind.NetDividend, symbol, CashUtc(CashDay.AddDays(1)), "17", "3", "5 6"), preview.Added[2]);
        // 153 + 17 - 0.5 from the file, less 2 x 10 + 1 for the trade.
        Assert.Equal(new CashImportBalance(CashUtc(CashDay).AddSeconds(-1), "0", "148.5", null), preview.Balance);
        string path = $"/api/portfolios/{portfolio.Id}/performance/cash";
        Assert.Equal(0, (await owner.Client.GetFromJsonAsync<JsonElement>(path)).GetProperty("revision").GetInt32());

        Assert.Equal(new CashImportResult(6, 0, 0, "148.5"), await CashImportAsync(owner, portfolio.Id, cash, trades, preview.Version));
        var saved = await owner.Client.GetFromJsonAsync<CashStatementDetails>(path, CashJson);
        Assert.Equal((1, "0", CashUtc(CashDay.AddDays(201)).AddHours(-1)), (saved!.Revision, saved.OpeningUsd, saved.DividendsConfirmedThroughUtc));
        Assert.Equal([("98", "2", "1 2"), ("55", "0", "50 3"), ("17", "3", "5 6"), ("0.5", "0", "7"), ("-20", "0", "8"), ("20", "0", "9")],
            saved.Movements.Select(item => (item.AmountUsd, item.DeductedUsd, item.BrokerOperationIds!)));

        Assert.Equal([null, null, symbol, null, symbol, symbol], saved.Movements.Select(item => item.Symbol));

        var again = await PreviewCashAsync(owner, portfolio.Id, cash, trades);
        Assert.Equal((0, 6, false, false), (again.Added.Count, again.Unchanged, again.CanImport, again.CanReplace));
        Assert.Equal(new CashImportResult(0, 0, 0, "148.5"), await CashImportAsync(owner, portfolio.Id, cash, trades, again.Version, replace: true));
        Assert.Equal(1, (await owner.Client.GetFromJsonAsync<CashStatementDetails>(path, CashJson))!.Revision);

        // The editor sends the imported movements back together with a new one.
        var edited = new CashStatementInput(1, "2025-07-01T09:59:59Z", "0", "2026-01-31T00:00:00Z", "2026-01-31T00:00:00Z",
            [.. saved.Movements.Select(item => new CashMovementInput(item.Kind, item.AmountUsd, item.EffectiveAtOriginal, item.InstrumentId,
                item.DeductedUsd, item.BrokerOperationIds)), new(CashMovementKind.Withdrawal, "40", "2025-07-05T10:00:00Z")]);
        using var put = await owner.SendAsync(HttpMethod.Put, path, JsonContent.Create(edited, options: CashJson));
        put.EnsureSuccessStatusCode();
        var manual = await PreviewCashAsync(owner, portfolio.Id, cash, trades);
        Assert.Equal((6, false, "108.5", "Withdrawal"), (manual.Unchanged, manual.CanImport, manual.Balance!.CashUsd, Assert.Single(manual.NotInFile).Kind.ToString()));
        Assert.Equal(new CashImportResult(0, 0, 1, "148.5"), await CashImportAsync(owner, portfolio.Id, cash, trades, manual.Version, replace: true));
        Assert.Equal((3, 6), ((await owner.Client.GetFromJsonAsync<CashStatementDetails>(path, CashJson)) is { } last ? (last.Revision, last.Movements.Count) : default));
    }

    [Fact]
    public async Task CashImportStopsForMissingAssetsAndUnknownOperations()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Stopped cash import");
        byte[] trades = TestWorkbook.TradeRows();
        byte[] missing = TestWorkbook.CashRows(TestWorkbook.Cash("1", CashDay, "Dividends", 20m, CashDividend("NOSUCH")));
        byte[] unknown = TestWorkbook.CashRows(TestWorkbook.Cash("1", CashDay, "Bank transfer", -20m, "FICTIONAL PERSON"));
        foreach (var (cash, assets, operations) in new (byte[], string[], string[])[]
            { (missing, ["NOSUCH"], []), (unknown, [], ["Bank transfer (−USD)"]) })
        {
            var preview = await PreviewCashAsync(owner, portfolio.Id, cash, trades);
            Assert.Equal(assets, preview.MissingAssets);
            Assert.Equal(operations, preview.UnsupportedOperations);
            Assert.Null(preview.Balance);
            foreach (bool replace in new[] { false, true })
            {
                await AssertCashProblemAsync(await SendCashAsync(owner, portfolio.Id, cash, trades, preview.Version, replace), HttpStatusCode.Conflict, "NotReady");
            }
        }
    }

    [Fact]
    public async Task CashImportExplainsFilesItCannotUse()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Wrong cash files");
        byte[] trades = TestWorkbook.TradeRows(), cash = TestWorkbook.CashRows(TestWorkbook.Cash("1", CashDay, "Card payment", 5m));
        string[] broken = TestWorkbook.Cash("1", CashDay, "Card payment", 5m);
        broken[4] = "five";
        foreach (var (file, tradesFile, code, subject) in new (byte[], byte[], string, string?)[]
        {
            (trades, cash, "UnsupportedTradesFile", null),
            (trades, trades, "UnsupportedFile", null),
            (TestWorkbook.CashRows(broken), trades, "InvalidRow", "2"),
            (cash, TestWorkbook.TradeRows(TestWorkbook.Trade("5", CashDay, "EUR/USD", "Buy", 1m, 1m, 0m)), "InvalidTradesRow", "2"),
            (cash, TestWorkbook.TradeRows(TestWorkbook.Trade("5", CashDay, "EUR/USD", "Sell", 1m, 1m, 0m)), "UnfundedConversion", "5"),
            (TestWorkbook.CashRows(TestWorkbook.Cash("1", CashDay, "Trading fee", -5m)), trades, "NoOperations", null),
        })
        {
            await AssertCashProblemAsync(await CashPreviewAsync(owner, portfolio.Id, file, tradesFile), HttpStatusCode.BadRequest, code, subject);
        }

        using var one = await owner.SendAsync(HttpMethod.Post, CashImportPath(portfolio.Id) + "/preview",
            new MultipartFormDataContent { { new ByteArrayContent(cash), "file", "cash.xlsx" } });
        Assert.Equal(HttpStatusCode.BadRequest, one.StatusCode);
    }

    [Fact]
    public async Task CashImportProtectsTheOwnerTheArchiveAndOtherChanges()
    {
        using var owner = await CreateActorAsync();
        using var other = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Protected cash import");
        byte[] trades = TestWorkbook.TradeRows(), cash = TestWorkbook.CashRows(TestWorkbook.Cash("1", CashDay, "Card payment", 5m));
        string path = CashImportPath(portfolio.Id);
        using var anonymous = await fixture.Client.PostAsync(path + "/preview", CashForm(cash, trades));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        foreach (string suffix in new[] { "/preview", "" })
        {
            using var noToken = await owner.Client.PostAsync(path + suffix, CashForm(cash, trades, "any"));
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
            using var foreign = await other.SendAsync(HttpMethod.Post, path + suffix, CashForm(cash, trades, "any"));
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        }

        // Another tab saved a statement after the preview.
        var preview = await PreviewCashAsync(owner, portfolio.Id, cash, trades);
        using var put = await owner.SendAsync(HttpMethod.Put, $"/api/portfolios/{portfolio.Id}/performance/cash",
            new CashStatementInput(0, "2025-07-01T09:59:59Z", "0", null, null, []));
        put.EnsureSuccessStatusCode();
        await AssertCashProblemAsync(await SendCashAsync(owner, portfolio.Id, cash, trades, preview.Version), HttpStatusCode.Conflict, "Changed");

        // The same button pressed twice saves the file once.
        var latest = await PreviewCashAsync(owner, portfolio.Id, cash, trades);
        var saves = await Task.WhenAll(SendCashAsync(owner, portfolio.Id, cash, trades, latest.Version),
            SendCashAsync(owner, portfolio.Id, cash, trades, latest.Version));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], saves.Select(response => response.StatusCode).Order());
        foreach (var response in saves) { response.Dispose(); }

        using var archived = await owner.SendAsync(HttpMethod.Post, $"/api/portfolios/{portfolio.Id}/archive");
        archived.EnsureSuccessStatusCode();
        await AssertCashProblemAsync(await CashPreviewAsync(owner, portfolio.Id, cash, trades), HttpStatusCode.Conflict, "Archived");
    }

    private static string CashImportPath(Guid portfolio) => $"/api/portfolios/{portfolio}/performance/cash/import";

    private static string CashDividend(string symbol) => $"Dividends on security (Example Fund ({symbol}.US)), record date 2025-06-30. Per security 1 USD. ";

    private static DateTimeOffset CashUtc(DateTime time) => new(time, TimeSpan.Zero);

    private static MultipartFormDataContent CashForm(byte[] cash, byte[] trades, string? version = null, bool replace = false)
    {
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(cash), "file", "cash_flow.xlsx" }, { new ByteArrayContent(trades), "trades", "Trades.xlsx" },
        };
        if (version is not null)
        {
            form.Add(new StringContent(version), "version");
            form.Add(new StringContent(replace ? "true" : "false"), "replace");
        }

        return form;
    }

    private static Task<HttpResponseMessage> CashPreviewAsync(Actor owner, Guid portfolio, byte[] cash, byte[] trades) =>
        owner.SendAsync(HttpMethod.Post, CashImportPath(portfolio) + "/preview", CashForm(cash, trades));

    private static async Task<CashImportPreview> PreviewCashAsync(Actor owner, Guid portfolio, byte[] cash, byte[] trades) =>
        await ReadCashAsync<CashImportPreview>(await CashPreviewAsync(owner, portfolio, cash, trades));

    private static Task<HttpResponseMessage> SendCashAsync(Actor owner, Guid portfolio, byte[] cash, byte[] trades, string version, bool replace = false) =>
        owner.SendAsync(HttpMethod.Post, CashImportPath(portfolio), CashForm(cash, trades, version, replace));

    private static async Task<CashImportResult> CashImportAsync(Actor owner, Guid portfolio, byte[] cash, byte[] trades, string version, bool replace = false) =>
        await ReadCashAsync<CashImportResult>(await SendCashAsync(owner, portfolio, cash, trades, version, replace));

    private static async Task<T> ReadCashAsync<T>(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            Assert.True(response.Headers.CacheControl?.NoStore);
            return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(CashJson));
        }
    }

    private static async Task AssertCashProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, string? subject = null)
    {
        using (response)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal((status, code, subject), (response.StatusCode, problem.GetProperty("code").GetString(), problem.GetProperty("subject").GetString()));
        }
    }

    private async Task<(string Symbol, Guid Id)> CashAssetAsync()
    {
        string symbol = "C" + Guid.CreateVersion7().ToString("N")[^9..].ToUpperInvariant();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var instrument = new Instrument(Guid.CreateVersion7(), symbol, "Invented asset", InstrumentType.Etf, "USD");
        db.Add(instrument);
        await db.SaveChangesAsync();
        return (symbol, instrument.Id);
    }

    private async Task CashTradeAsync(Guid portfolio, Guid instrument, DateTime time)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Add(new InvestmentTransaction(Guid.CreateVersion7(), portfolio, instrument, null, TradeSide.Buy, CashUtc(time), 2m, 10m, 1m));
        await db.SaveChangesAsync();
    }
}