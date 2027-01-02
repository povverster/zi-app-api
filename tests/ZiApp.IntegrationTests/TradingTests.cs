using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.Accounts;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Trading;
using ZiApp.Domain.Accounts;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.ExchangeRates;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed class TradingTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Theory]
    [InlineData("GET", "/api/instruments")]
    [InlineData("POST", "/api/instruments")]
    [InlineData("GET", "/api/instruments/00000000-0000-0000-0000-000000000001")]
    [InlineData("GET", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades")]
    [InlineData("POST", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades")]
    [InlineData("GET", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades/corrections")]
    [InlineData("GET", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades/00000000-0000-0000-0000-000000000002")]
    [InlineData("POST", "/api/portfolios/00000000-0000-0000-0000-000000000001/trades/00000000-0000-0000-0000-000000000002/corrections")]
    public async Task AllEndpointsRequireAuthentication(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) };
        using var response = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CatalogIsSharedSearchableAndOnlyAdminsCanAdd()
    {
        using Actor admin = await ActorAsync(AccountRole.SuperAdmin);
        using Actor user = await ActorAsync();
        string symbol = "C" + Guid.CreateVersion7().ToString("N")[..20].ToUpperInvariant();
        var input = new InstrumentInput(" " + symbol.ToLowerInvariant() + " ", "Catalog Test", InstrumentType.Etf);
        using var forbidden = await user.SendAsync("/api/instruments", input);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var created = await admin.SendAsync("/api/instruments", input);
        var instrument = await ReadAsync<InstrumentDetails>(created, HttpStatusCode.Created);
        Assert.Equal(symbol, instrument.Symbol);
        Assert.Equal("USD", instrument.CurrencyCode);
        Assert.Equal(7, instrument.Id.Version);
        using var get = await user.Client.GetAsync(created.Headers.Location);
        Assert.Equal(instrument, await ReadAsync<InstrumentDetails>(get));
        using var list = await user.Client.GetAsync($"/api/instruments?search={symbol.ToLowerInvariant()}&pageSize=1");
        Assert.Equal(instrument, Assert.Single((await ReadAsync<TradingPage<InstrumentDetails>>(list)).Items));
        using var duplicate = await admin.SendAsync("/api/instruments", input);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var wildcard = await user.Client.GetAsync("/api/instruments?search=%25");
        Assert.Empty((await ReadAsync<TradingPage<InstrumentDetails>>(wildcard)).Items);
        using var missing = await user.Client.GetAsync($"/api/instruments/{Guid.CreateVersion7()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task TradesRoundTripExactAmountsAndServerOwnedFields()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        using var created = await owner.SendAsync(Path(portfolioId), new
        {
            instrumentId,
            side = "Buy",
            executedAt = "2025-01-01T14:00:00.123456+02:00",
            quantity = "123.123456789012",
            unitPriceUsd = "12.123456789012",
            feeUsd = "0.000000000001",
            brokerTransactionId = " broker-1 ",
            ownerAccountId = Guid.CreateVersion7(),
            id = Guid.CreateVersion7(),
            exchangeRateId = Guid.CreateVersion7(),
            isSuperseded = true,
            fifoOrderId = Guid.CreateVersion7(),
        });
        var trade = await ReadAsync<TradeDetails>(created, HttpStatusCode.Created);
        Assert.Equal(7, trade.Id.Version);
        Assert.Equal(trade.Id, trade.FifoOrderId);
        Assert.Equal("123.123456789012", trade.Quantity);
        Assert.Equal("12.123456789012", trade.UnitPriceUsd);
        Assert.Equal("0.000000000001", trade.FeeUsd);
        Assert.Equal("broker-1", trade.BrokerTransactionId);
        Assert.Equal(DateTimeOffset.Parse("2025-01-01T12:00:00.123456Z", System.Globalization.CultureInfo.InvariantCulture), trade.ExecutedAtUtc);
        Assert.Equal("2025-01-01T14:00:00.123456+02:00", trade.ExecutedAtOriginal);
        Assert.Null(trade.ExchangeRateId);
        Assert.Equal("Pending", trade.RateStatus);
        Assert.False(trade.IsTaxReady);
        Assert.False(trade.IsSuperseded);
        using var get = await owner.Client.GetAsync(created.Headers.Location);
        Assert.Equal(trade, await ReadAsync<TradeDetails>(get));
        Assert.True(get.Headers.CacheControl?.NoStore);
        using var sale = await owner.SendAsync(Path(portfolioId), Input(instrumentId, TradeSide.Sell, "0.5", day: 2));
        await ReadAsync<TradeDetails>(sale, HttpStatusCode.Created);
        using var list = await owner.Client.GetAsync(Path(portfolioId) + "?page=2&pageSize=1");
        var page = await ReadAsync<TradingPage<TradeDetails>>(list);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(TradeSide.Sell, Assert.Single(page.Items).Side);
        using var empty = await owner.Client.GetAsync(Path(portfolioId) + "?page=3&pageSize=1");
        Assert.Empty((await ReadAsync<TradingPage<TradeDetails>>(empty)).Items);
        using var delete = await owner.Client.DeleteAsync(Path(portfolioId) + $"/{trade.Id}");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, delete.StatusCode);
    }

    [Theory]
    [InlineData(AccountRole.User)]
    [InlineData(AccountRole.SuperAdmin)]
    public async Task OtherAccountsCannotReadCreateOrCorrectTrades(AccountRole role)
    {
        using Actor owner = await ActorAsync();
        using Actor stranger = await ActorAsync(role);
        HttpStatusCode denied = role == AccountRole.SuperAdmin ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound;
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        TradeDetails trade = await BuyAsync(owner, portfolioId, instrumentId);
        foreach (string path in new[] { Path(portfolioId), Path(portfolioId) + $"/{trade.Id}", Path(portfolioId) + "/corrections" })
        {
            using var response = await stranger.Client.GetAsync(path);
            Assert.Equal(denied, response.StatusCode);
        }

        using var create = await stranger.SendAsync(Path(portfolioId), Input(instrumentId));
        Assert.Equal(denied, create.StatusCode);
        using var correct = await stranger.SendAsync(Path(portfolioId) + $"/{trade.Id}/corrections",
            new CorrectTradeInput(Input(instrumentId), "Not mine"));
        Assert.Equal(denied, correct.StatusCode);
        if (role == AccountRole.SuperAdmin) { return; }
        Guid strangerPortfolio = await PortfolioAsync(stranger);
        using var crossPortfolio = await stranger.SendAsync(Path(strangerPortfolio) + $"/{trade.Id}/corrections",
            new CorrectTradeInput(Input(instrumentId), "Wrong portfolio"));
        Assert.Equal(HttpStatusCode.NotFound, crossPortfolio.StatusCode);
    }

    [Fact]
    public async Task BrokerDuplicatesAreTrimmedCaseSensitiveAndScopedToPortfolio()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        await BuyAsync(owner, portfolioId, instrumentId, brokerId: "B1");
        using var duplicate = await owner.SendAsync(Path(portfolioId), Input(instrumentId) with { BrokerTransactionId = " B1 " });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        await BuyAsync(owner, portfolioId, instrumentId, brokerId: "b1");
        await BuyAsync(owner, await PortfolioAsync(owner), instrumentId, brokerId: "B1");
        await BuyAsync(owner, portfolioId, instrumentId);
        await BuyAsync(owner, portfolioId, instrumentId);
    }

    [Fact]
    public async Task OversellingBackdatingAndConcurrentSalesAreRejected()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        await BuyAsync(owner, portfolioId, instrumentId);
        using var backdated = await owner.SendAsync(Path(portfolioId), Input(instrumentId, TradeSide.Sell) with { ExecutedAt = "2024-12-31T12:00:00Z" });
        Assert.Equal(HttpStatusCode.Conflict, backdated.StatusCode);
        using var tooMany = await owner.SendAsync(Path(portfolioId), Input(instrumentId, TradeSide.Sell, "2", 2));
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);
        var responses = await Task.WhenAll(
            owner.SendAsync(Path(portfolioId), Input(instrumentId, TradeSide.Sell, day: 2)),
            owner.SendAsync(Path(portfolioId), Input(instrumentId, TradeSide.Sell, day: 2)));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in responses) { response.Dispose(); }
        }

        using var list = await owner.Client.GetAsync(Path(portfolioId));
        Assert.Equal(2, (await ReadAsync<TradingPage<TradeDetails>>(list)).TotalCount);
    }

    [Fact]
    public async Task CorrectionsPreserveInputsAuditAndOrderingAndValidateLaterSales()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        TradeDetails buy = await BuyAsync(owner, portfolioId, instrumentId, brokerId: "FIX");
        using var sale = await owner.SendAsync(Path(portfolioId), Input(instrumentId, TradeSide.Sell, "1", 2));
        await ReadAsync<TradeDetails>(sale, HttpStatusCode.Created);
        string correctionPath = Path(portfolioId) + $"/{buy.Id}/corrections";
        using var invalid = await owner.SendAsync(correctionPath,
            new CorrectTradeInput(Input(instrumentId, quantity: "0.5"), "Would oversell later"));
        Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
        using var changedInstrument = await owner.SendAsync(correctionPath,
            new CorrectTradeInput(Input(await InstrumentAsync()), "Would remove earlier lot"));
        Assert.Equal(HttpStatusCode.Conflict, changedInstrument.StatusCode);
        using var corrected = await owner.SendAsync(correctionPath,
            new CorrectTradeInput(Input(instrumentId) with { UnitPriceUsd = "90", BrokerTransactionId = "FIX" }, " Correct broker price "));
        var replacement = await ReadAsync<TradeDetails>(corrected, HttpStatusCode.Created);
        Assert.NotEqual(buy.Id, replacement.Id);
        Assert.Equal(buy.FifoOrderId, replacement.FifoOrderId);
        Assert.Equal("90", replacement.UnitPriceUsd);
        using var old = await owner.Client.GetAsync(Path(portfolioId) + $"/{buy.Id}");
        Assert.Equal(buy with { IsSuperseded = true }, await ReadAsync<TradeDetails>(old));
        using var history = await owner.Client.GetAsync(Path(portfolioId) + "/corrections");
        var audit = Assert.Single((await ReadAsync<TradingPage<CorrectionDetails>>(history)).Items);
        Assert.Equal(buy.Id, audit.OriginalTradeId);
        Assert.Equal(replacement.Id, audit.ReplacementTradeId);
        Assert.Equal(owner.Id, audit.ActorAccountId);
        Assert.Equal("Correct broker price", audit.Reason);
        Assert.Equal(7, audit.Id.Version);
        using var repeat = await owner.SendAsync(correctionPath, new CorrectTradeInput(Input(instrumentId), "Retry old ID"));
        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
        using var current = await owner.Client.GetAsync(Path(portfolioId));
        Assert.Equal(2, (await ReadAsync<TradingPage<TradeDetails>>(current)).TotalCount);
        using var all = await owner.Client.GetAsync(Path(portfolioId) + "?includeSuperseded=true");
        Assert.Equal(3, (await ReadAsync<TradingPage<TradeDetails>>(all)).TotalCount);
        using var chain = await owner.SendAsync(Path(portfolioId) + $"/{replacement.Id}/corrections",
            new CorrectTradeInput(Input(instrumentId) with { BrokerTransactionId = "FIX" }, "Second correction"));
        Assert.Equal(buy.FifoOrderId, (await ReadAsync<TradeDetails>(chain, HttpStatusCode.Created)).FifoOrderId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllMutationsRequireValidCsrf(bool invalidToken)
    {
        using Actor admin = await ActorAsync(AccountRole.SuperAdmin);
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        TradeDetails buy = await BuyAsync(owner, portfolioId, instrumentId);
        foreach (var (actor, path, body) in new (Actor, string, object)[]
        {
            (admin, "/api/instruments", new InstrumentInput("CSRF", "CSRF Test", InstrumentType.Stock)),
            (owner, Path(portfolioId), Input(instrumentId)),
            (owner, Path(portfolioId) + $"/{buy.Id}/corrections", new CorrectTradeInput(Input(instrumentId), "CSRF")),
        })
        {
            using var response = await actor.SendAsync(path, body, invalidToken ? "invalid" : "");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var update = await admin.SendAsync($"/api/instruments/{instrumentId}",
            new InstrumentInput("CSRF", "CSRF Test", InstrumentType.Stock), invalidToken ? "invalid" : "", HttpMethod.Put);
        Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);

        using var list = await owner.Client.GetAsync(Path(portfolioId) + "?includeSuperseded=true");
        Assert.Single((await ReadAsync<TradingPage<TradeDetails>>(list)).Items);
    }

    [Fact]
    public async Task ArchivedAndInactiveAccountsCannotMutate()
    {
        using Actor owner = await ActorAsync();
        using Actor admin = await ActorAsync(AccountRole.SuperAdmin);
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        TradeDetails buy = await BuyAsync(owner, portfolioId, instrumentId);
        using var archive = await owner.SendAsync($"/api/portfolios/{portfolioId}/archive", new { });
        archive.EnsureSuccessStatusCode();
        using var create = await owner.SendAsync(Path(portfolioId), Input(instrumentId));
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        using var correction = await owner.SendAsync(Path(portfolioId) + $"/{buy.Id}/corrections", new CorrectTradeInput(Input(instrumentId), "Archived"));
        Assert.Equal(HttpStatusCode.Conflict, correction.StatusCode);
        using var read = await owner.Client.GetAsync(Path(portfolioId));
        Assert.Single((await ReadAsync<TradingPage<TradeDetails>>(read)).Items);
        using var restore = await owner.SendAsync($"/api/portfolios/{portfolioId}/restore", new { });
        restore.EnsureSuccessStatusCode();
        await BuyAsync(owner, portfolioId, instrumentId);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.UserAccounts.SingleAsync(item => item.Id == owner.Id)).Deactivate();
            (await db.UserAccounts.SingleAsync(item => item.Id == admin.Id)).Deactivate();
            await db.SaveChangesAsync();
        }

        foreach (string path in new[] { "/api/instruments", $"/api/instruments/{instrumentId}", Path(portfolioId), Path(portfolioId) + $"/{buy.Id}", Path(portfolioId) + "/corrections" })
        {
            using var response = await owner.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var disabled = await owner.SendAsync(Path(portfolioId), Input(instrumentId));
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
        using var disabledCorrection = await owner.SendAsync(Path(portfolioId) + $"/{buy.Id}/corrections", new CorrectTradeInput(Input(instrumentId), "Disabled"));
        Assert.Equal(HttpStatusCode.Unauthorized, disabledCorrection.StatusCode);
        using var disabledCatalog = await admin.SendAsync("/api/instruments", new InstrumentInput("OFF", "Disabled", InstrumentType.Stock));
        Assert.Equal(HttpStatusCode.Unauthorized, disabledCatalog.StatusCode);
    }

    [Fact]
    public async Task InvalidTradeAndPaginationInputsDoNotWriteData()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        TradeInput valid = Input(instrumentId);
        foreach (TradeInput invalid in new[]
        {
            valid with { Quantity = "0" }, valid with { Quantity = "1.0000000000001" },
            valid with { Quantity = "10000000000000000" }, valid with { FeeUsd = "-1" },
            valid with { UnitPriceUsd = "0" }, valid with { Side = (TradeSide)99 },
            valid with { ExecutedAt = "2025-01-01T12:00:00" }, valid with { ExecutedAt = "2025-01-01T12:00:00.1234567Z" },
            valid with { BrokerTransactionId = new string('x', 201) }, valid with { InstrumentId = Guid.Empty },
        })
        {
            using var response = await owner.SendAsync(Path(portfolioId), invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var numeric = await owner.SendAsync(Path(portfolioId), new { instrumentId, side = "Buy", executedAt = valid.ExecutedAt, quantity = 1.0, unitPriceUsd = "1", feeUsd = "0" });
        Assert.Equal(HttpStatusCode.BadRequest, numeric.StatusCode);
        using var missingInstrument = await owner.SendAsync(Path(portfolioId), valid with { InstrumentId = Guid.CreateVersion7() });
        Assert.Equal(HttpStatusCode.NotFound, missingInstrument.StatusCode);
        foreach (string query in new[] { "page=0", "pageSize=101", "pageSize=0", "page=2147483647&pageSize=100" })
        {
            foreach (string path in new[] { "/api/instruments", Path(portfolioId), Path(portfolioId) + "/corrections" })
            {
                using var response = await owner.Client.GetAsync(path + "?" + query);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
        }

        using var list = await owner.Client.GetAsync(Path(portfolioId));
        Assert.Empty((await ReadAsync<TradingPage<TradeDetails>>(list)).Items);
    }

    [Fact]
    public async Task HistorySortsAndFiltersAllPages()
    {
        using Actor owner = await ActorAsync();
        Guid portfolio = await PortfolioAsync(owner);
        // Invented trades. The late one is already in 2026 in UTC, but the broker recorded it in 2025.
        Instrument fund = Instrument("A"), stock = Instrument("B");
        var rate = new ExchangeRate(Guid.CreateVersion7(), "USD", new(2025, 3, 1), 41.5m, Guid.CreateVersion7().ToString(), DateTimeOffset.UtcNow);
        InvestmentTransaction first = Trade(fund, TradeSide.Buy, "2024-05-01T10:00:00Z", 10m, 20m, 1m),
            second = Trade(stock, TradeSide.Buy, "2025-03-01T10:00:00Z", 3m, 100.005m, 0.5m, rate.Id),
            third = Trade(fund, TradeSide.Sell, "2025-07-01T10:00:00Z", 4m, 30m, 2m),
            late = Trade(fund, TradeSide.Buy, "2025-12-31T23:00:00-05:00", 1m, 25m, 0m),
            replaced = Trade(stock, TradeSide.Buy, "2023-01-05T10:00:00Z", 1m, 1m, 0m);
        replaced.Supersede();
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(fund, stock, rate, first, second, third, late, replaced);
            await db.SaveChangesAsync();
        }

        var byDate = await ListAsync("sort=date&descending=true");
        Assert.Equal([late.Id, third.Id, second.Id, first.Id], Ids(byDate));
        Assert.Equal(
        [
            Days("2025-01-01", "2025-12-31"), Days("2025-10-01", "2025-12-31"), Days("2025-12-01", "2025-12-31"), Days("2025-07-01", "2025-09-30"),
            Days("2025-07-01", "2025-07-31"), Days("2025-01-01", "2025-03-31"), Days("2025-03-01", "2025-03-31"),
            Days("2024-01-01", "2024-12-31"), Days("2024-04-01", "2024-06-30"), Days("2024-05-01", "2024-05-31"),
        ], byDate.Periods);
        Assert.Equal([new(fund.Id, fund.Symbol), new(stock.Id, stock.Symbol)], byDate.Assets);
        // 3 × 100.005 is rounded to whole cents, as the broker settles it.
        Assert.Equal(new Row(second.Id, stock.Symbol, "300.02", "41.5", "LinkedUnverified"), byDate.Items[2]);
        Assert.Equal(new Row(third.Id, fund.Symbol, "120", null, "Pending"), byDate.Items[1]);

        // The default order has not changed, so an older web app keeps working.
        Assert.Equal([first.Id, second.Id, third.Id, late.Id], Ids(await ListAsync("")));
        foreach (var (query, expected) in new (string, InvestmentTransaction[])[]
        {
            ("sort=symbol", [late, third, first, second]), ("sort=symbol&descending=true", [second, late, third, first]),
            ("sort=side&descending=true", [third, late, second, first]), ("sort=quantity&descending=true", [first, third, second, late]),
            ("sort=price", [first, late, third, second]), ("sort=amount&descending=true", [second, first, third, late]),
            ("sort=fee&descending=true", [third, first, second, late]), ("sort=rate", [second, late, third, first]),
            ("side=Sell", [third]), ($"instrumentId={fund.Id}", [first, third, late]),
            ("from=2025-01-01&to=2025-12-31", [second, third, late]), ("from=2026-01-01&to=2026-12-31", []), ("from=2025-12-31", [late]),
            ("to=2024-05-01", [first]), ("from=2025-03-01&to=2025-07-01", [second, third]), ("from=2025-03-02&to=2025-06-30", []),
            ($"from=2025-01-01&to=2025-12-31&side=Buy&instrumentId={fund.Id}", [late]), ("sort=amount&pageSize=1&page=2", [third]),
        })
        {
            Assert.Equal((query, string.Join(' ', expected.Select(item => item.Id))), (query, string.Join(' ', Ids(await ListAsync(query)))));
        }

        // Filters keep the choices, and the count covers all pages of the result.
        var page = await ListAsync("side=Buy&pageSize=1");
        Assert.Equal((1, 3, 10, 2), (page.Items.Count, page.TotalCount, page.Periods.Count, page.Assets.Count));
        var all = await ListAsync("includeSuperseded=true");
        Assert.Equal(5, all.TotalCount);
        Assert.Equal(Days("2023-01-01", "2023-01-31"), all.Periods[^1]);

        foreach (string query in new[] { "sort=99", "sort=color", "side=9", "side=Hold", "from=2025", "from=2025-02-01&to=2025-01-31", "instrumentId=1" })
        {
            using var response = await owner.Client.GetAsync(Path(portfolio) + "?" + query);
            Assert.Equal((query, HttpStatusCode.BadRequest), (query, response.StatusCode));
        }

        using Actor stranger = await ActorAsync();
        using var foreign = await stranger.Client.GetAsync(Path(portfolio) + "?sort=amount");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        static DayPeriod Days(string from, string to) =>
            new(DateOnly.Parse(from, CultureInfo.InvariantCulture), DateOnly.Parse(to, CultureInfo.InvariantCulture));
        static Instrument Instrument(string name) =>
            new(Guid.CreateVersion7(), name + Guid.CreateVersion7().ToString("N")[..20], "Test " + name, InstrumentType.Stock, "USD");
        InvestmentTransaction Trade(Instrument asset, TradeSide side, string time, decimal quantity, decimal price, decimal fee, Guid? rateId = null) =>
            new(Guid.CreateVersion7(), portfolio, asset.Id, rateId, side,
                DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture).ToUniversalTime(), quantity, price, fee, executedAtOriginal: time);
        static IEnumerable<Guid> Ids(History history) => history.Items.Select(item => item.Id);
        async Task<History> ListAsync(string query)
        {
            using var response = await owner.Client.GetAsync(Path(portfolio) + "?" + query);
            return await ReadAsync<History>(response);
        }
    }

    private sealed record Row(Guid Id, string Symbol, string AmountUsd, string? RateToUah, string RateStatus);
    private sealed record History(List<Row> Items, int TotalCount, List<DayPeriod> Periods, List<TradeAsset> Assets);

    [Fact]
    public async Task SwaggerDescribesTradingRoutes()
    {
        using var response = await fixture.Client.GetAsync("/swagger/v1/swagger.json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/instruments", out _));
        Assert.True(paths.TryGetProperty("/api/portfolios/{portfolioId}/trades/{id}/corrections", out _));
        Assert.Equal("string", document.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("TradeInput").GetProperty("properties").GetProperty("quantity").GetProperty("type").GetString());
    }

    [Fact]
    public async Task ConcurrentDuplicateCreatesAndCorrectionsOnlyCommitOnce()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        TradeInput input = Input(instrumentId) with { BrokerTransactionId = "RACE" };
        var creates = await Task.WhenAll(owner.SendAsync(Path(portfolioId), input), owner.SendAsync(Path(portfolioId), input));
        TradeDetails original;
        try
        {
            original = await ReadAsync<TradeDetails>(Assert.Single(creates, response => response.StatusCode == HttpStatusCode.Created), HttpStatusCode.Created);
            Assert.Single(creates, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in creates) { response.Dispose(); } }

        string path = Path(portfolioId) + $"/{original.Id}/corrections";
        var corrections = await Task.WhenAll(
            owner.SendAsync(path, new CorrectTradeInput(input with { UnitPriceUsd = "80" }, "First edit")),
            owner.SendAsync(path, new CorrectTradeInput(input with { UnitPriceUsd = "90" }, "Second edit")));
        try
        {
            Assert.Single(corrections, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Single(corrections, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in corrections) { response.Dispose(); } }

        using var audit = await owner.Client.GetAsync(Path(portfolioId) + "/corrections");
        Assert.Single((await ReadAsync<TradingPage<CorrectionDetails>>(audit)).Items);
    }

    [Fact]
    public async Task CorrectionsCannotStealAnotherBrokerIdAndNeedAReasonAndReplacement()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        TradeDetails first = await BuyAsync(owner, portfolioId, instrumentId, "FIRST");
        await BuyAsync(owner, portfolioId, instrumentId, "SECOND");
        string path = Path(portfolioId) + $"/{first.Id}/corrections";
        using var conflict = await owner.SendAsync(path, new CorrectTradeInput(Input(instrumentId) with { BrokerTransactionId = "SECOND" }, "Duplicate"));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        foreach (object input in new object[]
        {
            new { replacement = Input(instrumentId), reason = " " },
            new { replacement = Input(instrumentId), reason = new string('x', 1001) },
            new { reason = "Missing replacement" },
            new { replacement = (TradeInput?)null, reason = "Null replacement" },
        })
        {
            using var response = await owner.SendAsync(path, input);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var get = await owner.Client.GetAsync(Path(portfolioId) + $"/{first.Id}");
        Assert.Equal(first, await ReadAsync<TradeDetails>(get));
        using var audit = await owner.Client.GetAsync(Path(portfolioId) + "/corrections");
        Assert.Empty((await ReadAsync<TradingPage<CorrectionDetails>>(audit)).Items);
    }

    [Fact]
    public async Task StoredSplitsAllowSalesWithoutInventingRates()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        await BuyAsync(owner, portfolioId, instrumentId);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.StockSplits.Add(new StockSplit(Guid.CreateVersion7(), instrumentId,
                new DateTimeOffset(2025, 1, 2, 12, 0, 0, TimeSpan.Zero), 5m, 1m));
            await db.SaveChangesAsync();
        }

        using var sale = await owner.SendAsync(Path(portfolioId), Input(instrumentId, TradeSide.Sell, "5", 3));
        Assert.Null((await ReadAsync<TradeDetails>(sale, HttpStatusCode.Created)).ExchangeRateId);
        using var oversell = await owner.SendAsync(Path(portfolioId), Input(instrumentId, TradeSide.Sell, "0.1", 4));
        Assert.Equal(HttpStatusCode.Conflict, oversell.StatusCode);
    }

    [Fact]
    public async Task CorrectingATradePreservesTheOriginalAndItsRate()
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        Guid instrumentId = await InstrumentAsync();
        Guid buyId = Guid.CreateVersion7();
        Guid rateId = Guid.CreateVersion7();
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            DateTimeOffset time = new(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
            var buy = new InvestmentTransaction(buyId, portfolioId, instrumentId, rateId, TradeSide.Buy, time, 1m, 100m, 1m);
            var sell = new InvestmentTransaction(Guid.CreateVersion7(), portfolioId, instrumentId, rateId, TradeSide.Sell, time.AddDays(1), 1m, 110m, 1m);
            db.AddRange(new ExchangeRate(rateId, "USD", new DateOnly(2025, 1, 1), 40m, $"Test-{rateId}", time), buy, sell);
            await db.SaveChangesAsync();
        }

        using var corrected = await owner.SendAsync(Path(portfolioId) + $"/{buyId}/corrections",
            new CorrectTradeInput(Input(instrumentId) with { UnitPriceUsd = "99" }, "Correct purchase"));
        var replacement = await ReadAsync<TradeDetails>(corrected, HttpStatusCode.Created);
        Assert.Null(replacement.ExchangeRateId);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var original = await db.InvestmentTransactions.SingleAsync(item => item.Id == buyId);
            Assert.True(original.IsSuperseded);
            Assert.Equal(rateId, original.ExchangeRateId);
            Assert.Equal(100m, original.UnitPriceUsd);
            Assert.Equal(1m, original.FeeUsd);
        }
    }

    [Fact]
    public async Task CatalogValidationAndDuplicateIsinAreEnforced()
    {
        using Actor admin = await ActorAsync(AccountRole.SuperAdmin);
        var valid = new InstrumentInput("VALID", "Valid", InstrumentType.Stock);
        using var created = await admin.SendAsync("/api/instruments", valid with { Symbol = "KEEP" });
        var saved = await ReadAsync<InstrumentDetails>(created, HttpStatusCode.Created);
        foreach (var invalid in new[]
        {
            valid with { Symbol = " " }, valid with { Symbol = new string('x', 33) },
            valid with { Name = " " }, valid with { Name = new string('x', 301) },
            valid with { Type = (InstrumentType)99 }, valid with { Isin = "SHORT" }, valid with { Isin = "INVALID#ISIN" },
            valid with { Isin = "US0378331006" }, valid with { Symbol = "VAL ID" },
            valid with { Name = "V\u0430lid" }, valid with { Symbol = null! }, valid with { Name = null! },
        })
        {
            using var response = await admin.SendAsync("/api/instruments", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var update = await admin.SendAsync($"/api/instruments/{saved.Id}", invalid, method: HttpMethod.Put);
            Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
        }

        using var unchanged = await admin.Client.GetAsync($"/api/instruments/{saved.Id}");
        Assert.Equal(saved, await ReadAsync<InstrumentDetails>(unchanged));

        string isin = TestIsin.Create();
        using var first = await admin.SendAsync("/api/instruments", valid with { Symbol = "ISIN1", Isin = isin });
        await ReadAsync<InstrumentDetails>(first, HttpStatusCode.Created);
        using var duplicate = await admin.SendAsync("/api/instruments", valid with { Symbol = "ISIN2", Isin = isin.ToLowerInvariant() });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task AdministratorsCorrectAssetsWithoutTouchingTradesOrCreatingDuplicates()
    {
        using Actor admin = await ActorAsync(AccountRole.SuperAdmin);
        using Actor owner = await ActorAsync();
        Guid portfolioId = await PortfolioAsync(owner);
        string symbol = CatalogSymbol(), otherSymbol = CatalogSymbol(), isin = TestIsin.Create();
        using var created = await admin.SendAsync("/api/instruments", new InstrumentInput(symbol, "Wrong name", InstrumentType.Stock));
        var asset = await ReadAsync<InstrumentDetails>(created, HttpStatusCode.Created);
        using var otherCreated = await admin.SendAsync("/api/instruments",
            new InstrumentInput(otherSymbol, "Other", InstrumentType.Etf, isin));
        await ReadAsync<InstrumentDetails>(otherCreated, HttpStatusCode.Created);
        TradeDetails trade = await BuyAsync(owner, portfolioId, asset.Id);
        string path = $"/api/instruments/{asset.Id}";
        var corrected = new InstrumentInput(symbol.ToLowerInvariant() + ".b", "  Right   name ", InstrumentType.Etf, TestIsin.Create());

        using var forbidden = await owner.SendAsync(path, corrected, method: HttpMethod.Put);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var missing = await admin.SendAsync($"/api/instruments/{Guid.CreateVersion7()}", corrected, method: HttpMethod.Put);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        foreach (var duplicate in new[] { corrected with { Symbol = otherSymbol }, corrected with { Isin = isin } })
        {
            using var conflict = await admin.SendAsync(path, duplicate, method: HttpMethod.Put);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }

        using var before = await owner.Client.GetAsync(path);
        Assert.Equal(asset, await ReadAsync<InstrumentDetails>(before));

        // Saving twice also proves that an asset does not count as a duplicate of itself.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var updated = await admin.SendAsync(path, corrected, method: HttpMethod.Put);
            Assert.Equal(new InstrumentDetails(asset.Id, symbol + ".B", "Right name", InstrumentType.Etf, "USD", corrected.Isin),
                await ReadAsync<InstrumentDetails>(updated));
        }

        using var tradeAfter = await owner.Client.GetAsync(Path(portfolioId) + $"/{trade.Id}");
        Assert.Equal(trade, await ReadAsync<TradeDetails>(tradeAfter));
    }

    [Fact]
    public async Task SimultaneousChangesCannotGiveTwoAssetsOneSymbol()
    {
        using Actor admin = await ActorAsync(AccountRole.SuperAdmin);
        string symbol = CatalogSymbol();
        using var created = await admin.SendAsync("/api/instruments", new InstrumentInput(CatalogSymbol(), "Renamed", InstrumentType.Stock));
        var existing = await ReadAsync<InstrumentDetails>(created, HttpStatusCode.Created);

        var requests = Enumerable.Range(0, 6)
            .Select(_ => admin.SendAsync("/api/instruments", new InstrumentInput(symbol, "Added", InstrumentType.Stock)))
            .Append(admin.SendAsync($"/api/instruments/{existing.Id}",
                new InstrumentInput(symbol, "Renamed", InstrumentType.Stock), method: HttpMethod.Put));
        var responses = await Task.WhenAll(requests);

        Assert.Single(responses, response => response.IsSuccessStatusCode);
        Assert.Equal(6, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        foreach (var response in responses) { response.Dispose(); }
        using var list = await admin.Client.GetAsync($"/api/instruments?search={symbol}");
        Assert.Single((await ReadAsync<TradingPage<InstrumentDetails>>(list)).Items);
    }

    [Fact]
    public async Task OlderAssetsThatBreakTheRulesStillLoadAndCanBeCorrected()
    {
        using Actor admin = await ActorAsync(AccountRole.SuperAdmin);
        const string oldName = "V\u0430lid";
        const string wrongIsin = "US000000000X";
        string symbol = CatalogSymbol();
        Guid id = Guid.CreateVersion7();
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            // Saved before the rules existed: a Cyrillic letter and a wrong ISIN.
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.ExecuteSqlAsync($"""
                INSERT INTO instruments (id, symbol, name, type, currency_code, isin)
                VALUES ({id}, {symbol}, {oldName}, 'Stock', 'USD', {wrongIsin})
                """);
        }

        string path = $"/api/instruments/{id}";
        using var get = await admin.Client.GetAsync(path);
        Assert.Equal(oldName, (await ReadAsync<InstrumentDetails>(get)).Name);

        var corrected = new InstrumentInput(symbol, "Valid", InstrumentType.Stock);
        using var name = await admin.SendAsync(path, corrected, method: HttpMethod.Put);
        Assert.Equal("Valid", (await ReadAsync<InstrumentDetails>(name)).Name);
    }

    private static string CatalogSymbol() => "E" + Guid.CreateVersion7().ToString("N")[^20..].ToUpperInvariant();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NonUsdInstrumentsOrPortfoliosAreRejected(bool nonUsdInstrument)
    {
        using Actor owner = await ActorAsync();
        Guid portfolioId = Guid.CreateVersion7();
        Guid instrumentId = Guid.CreateVersion7();
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(
                new ZiApp.Domain.Portfolios.Portfolio(portfolioId, owner.Id, "Currency test", nonUsdInstrument ? "USD" : "EUR", DateTimeOffset.UtcNow),
                new Instrument(instrumentId, "FX" + instrumentId.ToString("N")[..20], "Currency test", InstrumentType.Stock, nonUsdInstrument ? "EUR" : "USD"));
            await db.SaveChangesAsync();
        }

        using var response = await owner.SendAsync(Path(portfolioId), Input(instrumentId));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("UnsupportedCurrency", body.RootElement.GetProperty("code").GetString());
    }

    private async Task<Actor> ActorAsync(AccountRole role = AccountRole.User)
    {
        const string password = "Trading!Testing123";
        string email = $"trade-{Guid.CreateVersion7():N}@example.test";
        Guid id;
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IAccountProvisioningService>();
            var result = await service.ProvisionAsync(new ProvisionAccountCommand(email, "Trader", password, role, SupportedLanguage.English));
            Assert.True(result.Succeeded, string.Join(" ", result.Errors));
            id = Assert.IsType<ProvisionedAccount>(result.Account).Id;
        }

        HttpClient client = fixture.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        try
        {
            var actor = new Actor(client, id, await TokenAsync(client));
            using var login = await actor.SendAsync("/api/auth/login", new { email, password });
            login.EnsureSuccessStatusCode();
            actor.Token = await TokenAsync(client);
            return actor;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task<string> TokenAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return Assert.IsType<string>(document.RootElement.GetProperty("token").GetString());
    }

    private async Task<Guid> InstrumentAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var instrument = new Instrument(Guid.CreateVersion7(), "T" + Guid.CreateVersion7().ToString("N")[..20], "Test stock", InstrumentType.Stock, "USD");
        db.Instruments.Add(instrument);
        await db.SaveChangesAsync();
        return instrument.Id;
    }

    private static async Task<Guid> PortfolioAsync(Actor actor)
    {
        using var response = await actor.SendAsync("/api/portfolios", new { name = Guid.CreateVersion7().ToString() });
        return (await ReadAsync<PortfolioDetails>(response, HttpStatusCode.Created)).Id;
    }

    private static async Task<TradeDetails> BuyAsync(Actor actor, Guid portfolioId, Guid instrumentId, string? brokerId = null)
    {
        using var response = await actor.SendAsync(Path(portfolioId), Input(instrumentId) with { BrokerTransactionId = brokerId });
        return await ReadAsync<TradeDetails>(response, HttpStatusCode.Created);
    }

    private static TradeInput Input(Guid instrumentId, TradeSide side = TradeSide.Buy, string quantity = "1", int day = 1) =>
        new(instrumentId, side, $"2025-01-{day:D2}T12:00:00Z", quantity, "100.25", "0.5");

    private static string Path(Guid portfolioId) => $"/api/portfolios/{portfolioId}/trades";

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == expected, $"Expected {expected}; received {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(JsonOptions));
    }

    private sealed class Actor(HttpClient client, Guid id, string token) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public Guid Id { get; } = id;
        public string Token { get; set; } = token;
        public async Task<HttpResponseMessage> SendAsync(string path, object body, string? csrf = null, HttpMethod? method = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path) { Content = JsonContent.Create(body, options: JsonOptions) };
            string selected = csrf ?? Token;
            if (selected.Length > 0) { request.Headers.Add("X-CSRF-TOKEN", selected); }
            return await Client.SendAsync(request);
        }

        public void Dispose() => Client.Dispose();
    }
}