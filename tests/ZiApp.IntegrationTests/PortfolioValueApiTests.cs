using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.MarketData;
using ZiApp.Application.Portfolios;
using ZiApp.Domain.Accounts;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

/// <summary>All names, prices and amounts are invented.</summary>
public sealed partial class PortfolioTests
{
    private static readonly DateOnly ValueDay = new(2025, 2, 3);

    [Fact]
    public async Task ValueOfOnePortfolioAndOfAllUsesTheStoredCloses()
    {
        using var owner = await CreateActorAsync();
        using var other = await CreateActorAsync();
        var first = await CreatePortfolioAsync(owner, "First");
        var second = await CreatePortfolioAsync(owner, "Second");
        string path = $"/api/portfolios/{first.Id}/value";
        using var anonymous = await fixture.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var denied = await other.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var half = await owner.Client.GetAsync(path + "?from=2025-02-03");
        Assert.Equal("InvalidPeriod", (await half.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, half.StatusCode);

        string symbol = "V" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var morning = new DateTimeOffset(2025, 2, 3, 15, 0, 0, TimeSpan.Zero);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var asset = new Instrument(Guid.CreateVersion7(), symbol, "Demo Company", InstrumentType.Stock, "USD");
            InvestmentTransaction Trade(Guid portfolio, TradeSide side, decimal quantity, decimal price, int day) =>
                new(Guid.CreateVersion7(), portfolio, asset.Id, null, side, morning.AddDays(day), quantity, price, 0m);
            var replaced = Trade(first.Id, TradeSide.Buy, 500, 100, 0);
            replaced.Supersede();
            db.AddRange(asset, replaced, Trade(first.Id, TradeSide.Buy, 8, 100, 0), Trade(first.Id, TradeSide.Sell, 2, 55, 3),
                Trade(second.Id, TradeSide.Buy, 1, 55, 3), new StockSplit(Guid.CreateVersion7(), asset.Id, morning.AddDays(2), 2, 1));
            await db.SaveChangesAsync();
            var store = scope.ServiceProvider.GetRequiredService<IMarketCloseStore>();
            await store.SaveAsync(symbol + ".US", Closes(symbol + ".US", 50, 55, 55, 56), true, CancellationToken.None);
            await store.SaveAsync(MarketSymbol.Index, Closes(MarketSymbol.Index, 1000, 1100, 1100, 1100), true, CancellationToken.None);
        }

        await SaveCashAsync(owner, first.Id, 0, "1000");
        await SaveCashAsync(owner, second.Id, 0, "100");
        using var response = await owner.Client.GetAsync(path + "?from=2025-02-04&to=2025-02-28");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var one = (await response.Content.ReadFromJsonAsync<PortfolioValue>(CashJson))!;
        // Cash 200, 8 units at twice the price that the source shows after the split, and 14 units after the sale.
        Assert.Equal(["1000", "1080", "1080", "1094"], one.Points.Select(item => item.ValueUsd));
        Assert.Equal(["1000", "1100", "1100", "1100"], one.Points.Select(item => item.IndexUsd));
        Assert.Equal(("14", "56", "784"), (one.Now.Assets[0].Quantity, one.Now.Assets[0].PriceUsd, one.Now.Assets[0].ValueUsd));
        Assert.Equal(new DateOnly(2025, 2, 6), one.KnownThrough);
        // These closes are from long ago, and no background work runs in a test.
        Assert.Equal([new(symbol, ValueDay.AddDays(3)), new("S&P 500", ValueDay.AddDays(3))], one.OldPrices);
        Assert.False(one.Updating);

        var all = (await owner.Client.GetFromJsonAsync<PortfolioValue>("/api/portfolios/value", CashJson))!;
        Assert.Equal(["1100", "1180", "1180", "1195"], all.Points.Select(item => item.ValueUsd));
        Assert.Equal(["First", "Second"], all.Now.Portfolios.Select(item => item.Name));
        Assert.Equal("15", Assert.Single(all.Now.Assets).Quantity);
        using var archive = await owner.SendAsync(HttpMethod.Post, $"/api/portfolios/{second.Id}/archive");
        archive.EnsureSuccessStatusCode();
        all = (await owner.Client.GetFromJsonAsync<PortfolioValue>("/api/portfolios/value", CashJson))!;
        Assert.Equal("First", Assert.Single(all.Now.Portfolios).Name);

        // A correction of the deposits is used at once.
        await SaveCashAsync(owner, first.Id, 1, "1100");
        one = (await owner.Client.GetFromJsonAsync<PortfolioValue>(path, CashJson))!;
        Assert.Equal(("1194", "1100", "94"), (one.Summary!.ValueUsd, one.Summary.ContributedUsd, one.Summary.GainUsd));

        var nobody = (await other.Client.GetFromJsonAsync<PortfolioValue>("/api/portfolios/value", CashJson))!;
        Assert.Empty(nobody.Points);
        Assert.Empty(nobody.Now.Assets);
        Assert.Equal("0", nobody.Now.TotalUsd);
    }

    [Fact]
    public async Task PricesAreNeededForEveryTradedAssetAndTheIndex()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Needs");
        string symbol = "N" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var time = new DateTimeOffset(2020, 3, 4, 15, 0, 0, TimeSpan.Zero);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var asset = new Instrument(Guid.CreateVersion7(), symbol, "Demo Company", InstrumentType.Stock, "USD");
        var unused = new Instrument(Guid.CreateVersion7(), symbol + "X", "Unused", InstrumentType.Stock, "USD");
        db.AddRange(asset, unused, new InvestmentTransaction(Guid.CreateVersion7(), portfolio.Id, asset.Id, null, TradeSide.Buy, time, 1, 10, 0));
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IMarketCloseStore>();
        var needs = await store.FindNeedsAsync(CancellationToken.None);
        Assert.Equal(new MarketPriceNeed(symbol + ".US", new(2020, 3, 4), null, null), needs.Single(item => item.Symbol == symbol + ".US"));
        Assert.Equal(MarketSymbol.Index, needs[0].Symbol);
        Assert.True(needs[0].FirstDay <= new DateOnly(2020, 3, 4));
        Assert.DoesNotContain(needs, item => item.Symbol == symbol + "X.US");

        await store.SaveAsync(symbol + ".US", Closes(symbol + ".US", 10, 11, 12.123456789012m), false, CancellationToken.None);
        await store.SaveAsync(symbol + ".US", [new() { Symbol = symbol + ".US", Day = ValueDay.AddDays(1), CloseUsd = 11.5m }], false, CancellationToken.None);
        Assert.Equal([10m, 11.5m, 12.123456789012m], await StoredAsync());
        needs = await store.FindNeedsAsync(CancellationToken.None);
        Assert.Equal((ValueDay, ValueDay.AddDays(2)), needs.Where(item => item.Symbol == symbol + ".US").Select(item => (item.StoredFrom, item.StoredTo)).Single());
        await store.SaveAsync(symbol + ".US", Closes(symbol + ".US", 5), true, CancellationToken.None);
        Assert.Equal([5m], await StoredAsync());

        // Administrators see prices that could not be loaded, without any portfolio.
        using var refused = await owner.Client.GetAsync("/api/market-prices/problems");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var problems = await scope.ServiceProvider.GetRequiredService<MarketPriceService>().FindProblemsAsync(CancellationToken.None);
        Assert.DoesNotContain(problems, item => item.Symbol == symbol + ".US");
        scope.ServiceProvider.GetRequiredService<MarketPriceRequests>().Failed(symbol + ".US", MarketPriceError.Unavailable, TimeSpan.FromHours(1));
        using var admin = await CreateActorAsync(AccountRole.SuperAdmin);
        var shown = await admin.Client.GetFromJsonAsync<List<MarketPriceProblem>>("/api/market-prices/problems", CashJson);
        Assert.Contains(new MarketPriceProblem(symbol + ".US", MarketPriceError.Unavailable, ValueDay), shown!);

        async Task<List<decimal>> StoredAsync() =>
            (await store.GetAsync([symbol + ".US"], ValueDay, CancellationToken.None)).Select(item => item.CloseUsd).ToList();
    }

    private static List<MarketClose> Closes(string symbol, params decimal[] prices) =>
        prices.Select((price, i) => new MarketClose { Symbol = symbol, Day = ValueDay.AddDays(i), CloseUsd = price }).ToList();

    private static async Task SaveCashAsync(Actor owner, Guid portfolio, int revision, string deposit)
    {
        const string through = "2025-02-06T21:00:00Z";
        using var saved = await owner.SendAsync(HttpMethod.Put, $"/api/portfolios/{portfolio}/performance/cash",
            new CashStatementInput(revision, "2025-02-03T14:00:00Z", "0", through, through,
                [new(CashMovementKind.Deposit, deposit, "2025-02-03T14:30:00Z")]));
        saved.EnsureSuccessStatusCode();
    }
}
