using System.Net;
using System.Net.Http.Json;

using Microsoft.Extensions.DependencyInjection;

using ZiApp.Application.Portfolios;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

public sealed partial class PortfolioTests
{
    [Fact]
    public async Task DividendsComeFromTheLatestCashStatement()
    {
        using var owner = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Dividends");
        string path = $"/api/portfolios/{portfolio.Id}/dividends", cash = $"/api/portfolios/{portfolio.Id}/performance/cash";
        var empty = (await owner.Client.GetFromJsonAsync<DividendOverview>(path))!;
        Assert.Equal(("0", null), (empty.Total.ReceivedUsd, empty.KnownThrough));
        Assert.Empty(empty.Payments);

        var fund = new Instrument(Guid.CreateVersion7(), "D" + Guid.CreateVersion7().ToString("N")[..20], "Invented fund", InstrumentType.Etf, "USD");
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Instruments.Add(fund);
            await db.SaveChangesAsync();
        }

        var input = new CashStatementInput(0, "2024-01-01T00:00:00Z", "0", null, "2025-07-01T00:00:00Z",
        [
            new(CashMovementKind.Deposit, "500", "2024-02-01T10:00:00Z"),
            new(CashMovementKind.NetDividend, "4.25", "2024-12-20T10:00:00Z", fund.Id, "0.75"),
            new(CashMovementKind.NetDividend, "8.50", "2025-06-02T10:00:00Z", fund.Id, "1.5"),
        ]);
        using var saved = await owner.SendAsync(HttpMethod.Put, cash, input);
        saved.EnsureSuccessStatusCode();

        using var response = await owner.Client.GetAsync(path);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var result = (await response.Content.ReadFromJsonAsync<DividendOverview>())!;
        Assert.Equal((null, new DateOnly(2025, 7, 1), new DividendTotal("12.75", "2.25", "15", null)), (result.KnownFrom, result.KnownThrough, result.Total));
        Assert.Equal([new(2025, "8.5", "1.5", "10", null), new(2024, "4.25", "0.75", "5", null)], result.Years);
        Assert.Equal([new(fund.Symbol, "Invented fund", "12.75", "2.25", "15", null)], result.Assets);
        Assert.Equal([new(2025, 6, 2), new(2024, 12, 20)], result.Payments.Select(item => item.Date));

        var december = (await owner.Client.GetFromJsonAsync<DividendOverview>(path + "?from=2024-12-01&to=2024-12-31"))!;
        Assert.Equal(("4.25", 1, 1, 6), (december.Total.ReceivedUsd, december.Years.Count, december.Payments.Count, december.Periods.Count));
        Assert.Equal(result.Periods, december.Periods);
        foreach (string query in new[] { "from=2024-12-01", "to=2024-12-01", "from=2024-12-02&to=2024-12-01" })
        {
            using var wrong = await owner.Client.GetAsync(path + "?" + query);
            await AssertBalanceProblemAsync(wrong, HttpStatusCode.BadRequest, "InvalidPeriod");
        }

        // A removed dividend is gone from the totals.
        using var changed = await owner.SendAsync(HttpMethod.Put, cash, input with { ExpectedRevision = 1, Movements = [.. input.Movements.Take(2)] });
        changed.EnsureSuccessStatusCode();
        Assert.Equal("4.25", (await owner.Client.GetFromJsonAsync<DividendOverview>(path))!.Total.ReceivedUsd);
    }

    [Fact]
    public async Task DividendsBelongToTheirOwnerAndStayReadableInAnArchivedPortfolio()
    {
        using var owner = await CreateActorAsync();
        using var other = await CreateActorAsync();
        var portfolio = await CreatePortfolioAsync(owner, "Private dividends");
        string path = $"/api/portfolios/{portfolio.Id}/dividends";
        using var anonymous = await fixture.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var foreign = await other.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var archived = await owner.SendAsync(HttpMethod.Post, $"/api/portfolios/{portfolio.Id}/archive");
        archived.EnsureSuccessStatusCode();
        using var readable = await owner.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, readable.StatusCode);
    }
}
