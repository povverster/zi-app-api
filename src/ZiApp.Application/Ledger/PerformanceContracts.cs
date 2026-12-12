using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Application.Ledger;

public sealed record PerformanceInputs(HoldingsLedger Ledger, PortfolioCashStatement? Cash, IReadOnlyList<DailyClose> Quotes);

public interface IPerformanceRepository
{
    Task<PerformanceInputs?> LoadAsync(Guid ownerId, Guid portfolioId, DateOnly from, DateTimeOffset through,
        CancellationToken cancellationToken);
}

public sealed record PerformanceSeries(Guid PortfolioId, DateOnly From, DateOnly To, int? CashRevision,
    string Method, string Source, CloseSeries Benchmark, IReadOnlyList<PerformancePoint> Sessions);

public sealed record PerformanceMark(Guid Id, int Revision, string Level, string Venue, string SourceSymbol)
{
    public static PerformanceMark? From(DailyClose? close) => close is null ? null :
        new(close.Id, close.Revision, LedgerDecimal.Format(close.Level), close.Venue, close.SourceSymbol);
}

public sealed record ValuedPosition(Guid InstrumentId, string Quantity, PerformanceMark? Close, string? ValueUsd);

public sealed record PerformanceComparison(DateOnly Since, string PortfolioPercent, string BenchmarkPercent,
    string SpreadPercentagePoints);

public sealed record PerformancePoint(DateOnly Date, DateTimeOffset ClosedAtUtc, string? CashUsd, string? SecuritiesUsd,
    string? ValueUsd, string? DepositsUsd, string? WithdrawalsUsd, string? NetDividendsUsd,
    IReadOnlyList<ValuedPosition> Positions, PerformanceMark? BenchmarkClose,
    string? DailyPercent, DateOnly? PortfolioSince, string? PortfolioPercent,
    PerformanceComparison? Comparison, IReadOnlyList<string> Gaps);
