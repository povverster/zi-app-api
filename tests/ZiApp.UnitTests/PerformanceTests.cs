using ZiApp.Application.Ledger;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Security;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;

namespace ZiApp.UnitTests;

public sealed class PerformanceTests
{
    private static readonly DateOnly Start = new(2025, 2, 3);
    private const string Opening = "2025-02-03T21:00:00Z";
    private const string Through = "2025-02-07T21:00:00Z";

    [Fact]
    public void CalendarOmitsClosuresAndUsesActualSessionEnd()
    {
        var sessions = UsEquityCalendar.Completed(new(2025, 1, 1), new(2025, 12, 31), DateTimeOffset.MaxValue);
        Assert.Equal(250, sessions.Count);
        Assert.DoesNotContain(sessions, x => x.Date == new DateOnly(2025, 1, 9));
        Assert.DoesNotContain(sessions, x => x.Date == new DateOnly(2025, 7, 4));
        Assert.Equal(17, sessions.Single(x => x.Date == new DateOnly(2025, 7, 3)).CloseUtc.Hour);
        Assert.Equal(18, sessions.Single(x => x.Date == new DateOnly(2025, 11, 28)).CloseUtc.Hour);
        Assert.Empty(UsEquityCalendar.Completed(Start, Start, new DateTimeOffset(2025, 2, 3, 20, 59, 59, TimeSpan.Zero)));
    }

    [Fact]
    public async Task BothFlowDirectionsAreNeutralAndNetIncomeContributesOnce()
    {
        var points = await SeriesAsync(new(0, Opening, "100", Through, Through, [
            new(CashMovementKind.Deposit, "50", "2025-02-04T17:00:00Z"),
            new(CashMovementKind.Withdrawal, "20", "2025-02-04T21:00:00Z"),
            new(CashMovementKind.NetDividend, "13", "2025-02-04T21:00:00.000001Z")]));
        Assert.Equal("0", points[0].SecuritiesUsd);
        Assert.Equal("130", points[1].ValueUsd);
        Assert.Equal("50", points[1].DepositsUsd);
        Assert.Equal("20", points[1].WithdrawalsUsd);
        Assert.Equal("0", points[1].DailyPercent);
        Assert.Equal("143", points[2].CashUsd);
        Assert.Equal("10", points[2].DailyPercent);
        Assert.Equal("10", points[4].PortfolioPercent);
    }

    [Fact]
    public async Task ABrokerFeeLowersTheReturnAndIsNotAWithdrawal()
    {
        var points = await SeriesAsync(new(0, Opening, "100", Through, Through, [new(CashMovementKind.Fee, "1", "2025-02-04T17:00:00Z")]));
        Assert.Equal(("99", "0", "-1"), (points[1].CashUsd, points[1].WithdrawalsUsd, points[1].DailyPercent));
    }

    [Fact]
    public async Task AnUnfundedPeriodBreaksTheReturnChain()
    {
        var points = await SeriesAsync(new(0, Opening, "100", Through, Through, [
            new(CashMovementKind.Withdrawal, "100", "2025-02-04T18:00:00Z"),
            new(CashMovementKind.Deposit, "75", "2025-02-06T18:00:00Z")]));
        Assert.Equal("0", points[1].ValueUsd);
        Assert.Equal("0", points[1].DailyPercent);
        Assert.Null(points[2].DailyPercent);
        Assert.Contains("NoInvestedCapital", points[2].Gaps);
        Assert.Null(points[2].Comparison);
        Assert.Equal("75", points[3].ValueUsd);
        Assert.Equal(Start.AddDays(3), points[3].Comparison!.Since);
    }

    [Fact]
    public async Task NegativeAndUnconfirmedCashDoNotProduceReturns()
    {
        var points = await SeriesAsync(new(0, Opening, "0", Through, "2025-02-04T21:00:00Z",
            [new(CashMovementKind.Withdrawal, "25", "2025-02-04T18:00:00Z")]));
        Assert.Equal("-25", points[1].CashUsd);
        Assert.Null(points[1].ValueUsd);
        Assert.Contains("NegativeCash", points[1].Gaps);
        Assert.Null(points[2].CashUsd);
        Assert.Contains("MissingDividendCoverage", points[2].Gaps);
        Assert.DoesNotContain("MissingFlowCoverage", points[2].Gaps);
        Assert.Null(points[2].PortfolioPercent);
    }

    private static async Task<IReadOnlyList<PerformancePoint>> SeriesAsync(CashStatementInput input)
    {
        var portfolio = new Portfolio(Guid.CreateVersion7(), Guid.CreateVersion7(), "Test", "USD", DateTimeOffset.UtcNow);
        var statement = CashStatementBuilder.Build(portfolio.Id, input);
        var quotes = UsEquityCalendar.Completed(Start, Start.AddDays(4), DateTimeOffset.MaxValue)
            .Select(s => new DailyClose(CloseSeries.Sp500GrossTotalReturn, null, "USD", "fixture", "INDEX",
                s.Date, s.CloseUtc, 1, 100m)).ToList();
        var fixture = new TestLedger(new(new(portfolio, [], []), statement, quotes));
        var service = new PerformanceService(fixture, fixture, TimeProvider.System);
        var result = await service.GetAsync(portfolio.Id, Start, Start.AddDays(4), CancellationToken.None);
        Assert.Null(result.Error);
        return result.Value!.Sessions;
    }

    private sealed class TestLedger(PerformanceInputs data) : ICurrentAccount, IPerformanceRepository
    {
        public Task<Guid?> GetActiveAccountIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(data.Ledger.Portfolio.OwnerAccountId);

        public Task<PerformanceInputs?> LoadAsync(Guid ownerId, Guid portfolioId, DateOnly from, DateTimeOffset through,
            CancellationToken cancellationToken) => Task.FromResult<PerformanceInputs?>(data);
    }
}
