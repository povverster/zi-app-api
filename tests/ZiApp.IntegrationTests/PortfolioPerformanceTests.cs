using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.MarketData;
using ZiApp.Application.Portfolios;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed partial class PortfolioTests
{
    [Fact]
    public async Task PerformanceReproducesWorkedExampleAndUsesLatestCorrections()
    {
        using var owner = await CreateActorAsync();
        using var other = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Worked example");
        string path = $"/api/portfolios/{portfolio.Id}/performance";
        string url = path + "?from=2025-02-03&to=2025-02-06";
        using var anonymous = await fixture.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var denied = await other.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var invalid = await owner.Client.GetAsync(path + "?from=2025-03-01&to=2025-02-01");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IDailyCloseStore>();
        var instrument = new Instrument(Guid.CreateVersion7(), "PERF", "XNYS", "Synthetic", InstrumentType.Stock, "USD");
        var open = new DateTimeOffset(2025, 2, 3, 21, 0, 0, TimeSpan.Zero);
        InvestmentTransaction Trade(TradeSide side, decimal quantity, decimal price, decimal fee, DateTimeOffset time) =>
            new(Guid.CreateVersion7(), portfolio.Id, instrument.Id, null, side, time, quantity, price, fee);
        var replaced = Trade(TradeSide.Buy, 1, 10, 0, open.AddHours(1));
        replaced.Supersede();
        db.AddRange(instrument, replaced, Trade(TradeSide.Buy, 8, 100, 0, open),
            Trade(TradeSide.Buy, 2, 99, 2, open.AddTicks(10)),
            new StockSplit(Guid.CreateVersion7(), instrument.Id, open.AddDays(2), 2, 1),
            Trade(TradeSide.Sell, 2, 55.50m, 0, open.AddDays(3)));
        await db.SaveChangesAsync();
        var input = new CashStatementInput(0, Opening, "200", Through, Through,
            [new(CashMovementKind.Deposit, "100", "2025-02-04T09:30:00-05:00"),
             new(CashMovementKind.NetDividend, "12.10", Through, instrument.Id),
             new(CashMovementKind.Withdrawal, "100", Through)]);
        using var save = await owner.SendAsync(HttpMethod.Put, path + "/cash", input);
        save.EnsureSuccessStatusCode();

        decimal[] prices = [100, 111, 55.50m, 55.50m];
        decimal[] levels = [1000, 1050, 1050, 1071];
        for (int i = 0; i < prices.Length; i++)
        {
            var cutoff = open.AddDays(i);
            var date = DateOnly.FromDateTime(cutoff.UtcDateTime);
            await store.RecordAsync(new(CloseSeries.RawSecurity, instrument.Id, "XNYS", "USD", "fixture", "PERF", date, cutoff, 1, prices[i]));
            await store.RecordAsync(new(CloseSeries.Sp500GrossTotalReturn, null, "US", "USD", "fixture", "INDEX", date, cutoff, 1, levels[i]));
        }

        using var response = await owner.Client.GetAsync(url);
        var series = await ReadAsync<JsonElement>(response);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(1, series.GetProperty("cashRevision").GetInt32());
        Assert.Equal("Sp500GrossTotalReturn", series.GetProperty("benchmark").GetString());
        var points = series.GetProperty("sessions");
        Assert.Equal(4, points.GetArrayLength());
        Assert.Equal("1000", points[0].GetProperty("valueUsd").GetString());
        Assert.Equal("1210", points[1].GetProperty("valueUsd").GetString());
        Assert.Equal("10", points[1].GetProperty("dailyPercent").GetString());
        Assert.Equal("20", points[2].GetProperty("positions")[0].GetProperty("quantity").GetString());
        Assert.Equal("0", points[2].GetProperty("dailyPercent").GetString());
        Assert.Equal("123.1", points[3].GetProperty("cashUsd").GetString());
        Assert.Equal("1122.1", points[3].GetProperty("valueUsd").GetString());
        Assert.Equal("1", points[3].GetProperty("dailyPercent").GetString());
        var comparison = points[3].GetProperty("comparison");
        Assert.Equal("11.1", comparison.GetProperty("portfolioPercent").GetString());
        Assert.Equal("7.1", comparison.GetProperty("benchmarkPercent").GetString());
        Assert.Equal("4", comparison.GetProperty("spreadPercentagePoints").GetString());

        var last = open.AddDays(3);
        await store.RecordAsync(new(CloseSeries.RawSecurity, instrument.Id, "XNYS", "USD", "fixture", "PERF",
            new DateOnly(2025, 2, 6), last, 2, 56m));
        using var update = await owner.SendAsync(HttpMethod.Put, path + "/cash", input with { ExpectedRevision = 1, OpeningUsd = "201" });
        update.EnsureSuccessStatusCode();
        using var archive = await owner.SendAsync(HttpMethod.Post, $"/api/portfolios/{portfolio.Id}/archive");
        archive.EnsureSuccessStatusCode();
        var shorter = await owner.Client.GetFromJsonAsync<JsonElement>(path + "?from=2025-02-05&to=2025-02-06");
        Assert.Equal(2, shorter.GetProperty("cashRevision").GetInt32());
        var final = shorter.GetProperty("sessions")[1];
        Assert.Equal("1132.1", final.GetProperty("valueUsd").GetString());
        Assert.Equal("2025-02-05", final.GetProperty("comparison").GetProperty("since").GetString());
        Assert.Equal(2, final.GetProperty("positions")[0].GetProperty("close").GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task PerformancePreservesATotalLossAndRestartsAfterRecapitalization()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Total loss");
        string path = $"/api/portfolios/{portfolio.Id}/performance";
        var start = new DateTimeOffset(2025, 7, 2, 20, 0, 0, TimeSpan.Zero);
        var earlyClose = new DateTimeOffset(2025, 7, 3, 17, 0, 0, TimeSpan.Zero);
        var monday = start.AddDays(5);
        var statement = new CashStatementInput(0, "2025-07-02T20:00:00Z", "0", "2025-07-07T20:00:00Z",
            "2025-07-07T20:00:00Z", [new(CashMovementKind.Deposit, "100", "2025-07-03T17:00:01Z")]);
        using var saved = await owner.SendAsync(HttpMethod.Put, path + "/cash", statement);
        saved.EnsureSuccessStatusCode();

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IDailyCloseStore>();
        var stock = new Instrument(Guid.CreateVersion7(), "ZERO", "XNYS", "Synthetic", InstrumentType.Stock, "USD");
        db.AddRange(stock, new InvestmentTransaction(Guid.CreateVersion7(), portfolio.Id, stock.Id, null,
            TradeSide.Buy, start, 1, 100, 0));
        await db.SaveChangesAsync();
        foreach (var cutoff in new[] { start, earlyClose, monday })
        {
            var date = DateOnly.FromDateTime(cutoff.UtcDateTime);
            await store.RecordAsync(new(CloseSeries.RawSecurity, stock.Id, "XNYS", "USD", "fixture", "ZERO",
                date, cutoff, 1, cutoff == start ? 100 : 0));
            await store.RecordAsync(new(CloseSeries.Sp500GrossTotalReturn, null, "US", "USD", "fixture", "INDEX",
                date, cutoff, 1, 1000));
        }
        var series = await owner.Client.GetFromJsonAsync<JsonElement>(path + "?from=2025-07-02&to=2025-07-07");
        var points = series.GetProperty("sessions");
        Assert.Equal(3, points.GetArrayLength());
        Assert.Equal("-100", points[1].GetProperty("portfolioPercent").GetString());
        Assert.Equal("-100", points[1].GetProperty("comparison").GetProperty("spreadPercentagePoints").GetString());
        Assert.Equal("100", points[2].GetProperty("depositsUsd").GetString());
        Assert.Equal("2025-07-07", points[2].GetProperty("portfolioSince").GetString());
        Assert.Equal("0", points[2].GetProperty("portfolioPercent").GetString());
    }

    [Fact]
    public async Task PerformanceReportsIndependentDataGapsAndResumesAtACommonClose()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Data gaps");
        string path = $"/api/portfolios/{portfolio.Id}/performance";
        string url = path + "?from=2025-03-06&to=2025-03-13";
        var empty = await owner.Client.GetFromJsonAsync<JsonElement>(url);
        Assert.Contains("MissingOpeningCash", empty.GetProperty("sessions")[0].GetProperty("gaps").ToString());
        var weekend = await owner.Client.GetFromJsonAsync<JsonElement>(path + "?from=2025-03-08&to=2025-03-09");
        Assert.Equal(0, weekend.GetProperty("sessions").GetArrayLength());

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IDailyCloseStore>();
        var instrument = new Instrument(Guid.CreateVersion7(), "GAP", "XNAS", "Synthetic", InstrumentType.Etf, "USD");
        var first = new DateTimeOffset(2025, 3, 6, 21, 0, 0, TimeSpan.Zero);
        db.AddRange(instrument, new InvestmentTransaction(Guid.CreateVersion7(), portfolio.Id, instrument.Id, null,
            TradeSide.Buy, first, 1, 100, 0));
        await db.SaveChangesAsync();
        var statement = new CashStatementInput(0, "2025-03-06T21:00:00Z", "0", "2025-03-12T20:00:00Z", "2025-03-13T20:00:00Z", []);
        using var save = await owner.SendAsync(HttpMethod.Put, path + "/cash", statement);
        save.EnsureSuccessStatusCode();
        foreach (int day in new[] { 6, 7, 10, 11, 12, 13 })
        {
            var cutoff = new DateTimeOffset(2025, 3, day, day < 10 ? 21 : 20, 0, 0, TimeSpan.Zero);
            var date = DateOnly.FromDateTime(cutoff.UtcDateTime);
            await store.RecordAsync(new(CloseSeries.RawSecurity, instrument.Id, "XNAS", "USD", "fixture", "GAP", date, cutoff, 1, 100));
            if (day == 7)
            {
                await store.RecordAsync(new(CloseSeries.RawSecurity, instrument.Id, "XNAS", "USD", "fixture", "GAP",
                    date, cutoff.AddMinutes(-1), 2, 110));
            }
            var kind = day == 11 ? CloseSeries.Sp500Price : CloseSeries.Sp500GrossTotalReturn;
            await store.RecordAsync(new(kind, null, "US", "USD", "fixture", "INDEX", date, cutoff, 1, 1000));
        }
        var series = await owner.Client.GetFromJsonAsync<JsonElement>(url);
        var points = series.GetProperty("sessions");
        Assert.Equal(6, points.GetArrayLength());
        Assert.Contains("MissingSecurityClose", points[1].GetProperty("gaps").ToString());
        Assert.Null(points[1].GetProperty("valueUsd").GetString());
        Assert.Equal("2025-03-10", points[2].GetProperty("comparison").GetProperty("since").GetString());
        Assert.Contains("MissingBenchmarkClose", points[3].GetProperty("gaps").ToString());
        Assert.Equal("100", points[3].GetProperty("valueUsd").GetString());
        Assert.Equal(JsonValueKind.Null, points[3].GetProperty("comparison").ValueKind);
        Assert.Equal("2025-03-12", points[4].GetProperty("comparison").GetProperty("since").GetString());
        Assert.Equal("2025-03-10", points[4].GetProperty("portfolioSince").GetString());
        Assert.Contains("MissingFlowCoverage", points[5].GetProperty("gaps").ToString());
        Assert.Null(points[5].GetProperty("cashUsd").GetString());
    }
}
