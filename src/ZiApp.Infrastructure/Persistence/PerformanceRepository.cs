using System.Data;

using Microsoft.EntityFrameworkCore;

using ZiApp.Application.Ledger;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence;

public sealed class PerformanceRepository(ApplicationDbContext db) : IPerformanceRepository
{
    public async Task<PerformanceInputs?> LoadAsync(Guid ownerId, Guid portfolioId, DateOnly from,
        DateTimeOffset through, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var portfolio = await db.Portfolios.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == portfolioId && x.OwnerAccountId == ownerId, cancellationToken);
        if (portfolio is null) { return null; }

        var cash = await db.Set<PortfolioCashStatement>().AsNoTracking().Include(x => x.Movements)
            .Where(x => x.PortfolioId == portfolioId).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(cancellationToken);
        var trades = await db.InvestmentTransactions.AsNoTracking().Include(t => t.Instrument)
            .Where(t => t.PortfolioId == portfolioId && !t.IsSuperseded && t.ExecutedAtUtc <= through)
            .OrderBy(t => t.ExecutedAtUtc).ThenBy(t => t.FifoOrderId).ToListAsync(cancellationToken);
        var ids = trades.Select(t => t.InstrumentId).Distinct().ToArray();
        var splits = await db.StockSplits.AsNoTracking()
            .Where(s => ids.Contains(s.InstrumentId) && !s.IsSuperseded && s.EffectiveAtUtc <= through)
            .OrderBy(s => s.EffectiveAtUtc).ToListAsync(cancellationToken);

        // Pick the latest revision before checking its timestamp. A bad correction must leave a gap.
        DateOnly to = DateOnly.FromDateTime(through.UtcDateTime);
        var quotes = await db.Set<DailyClose>().AsNoTracking()
            .Where(q => q.Source == PerformanceService.Source && q.SessionDate >= from && q.SessionDate <= to &&
                ((q.Series == CloseSeries.RawSecurity && ids.Contains(q.InstrumentId!.Value)) ||
                 (q.Series == CloseSeries.Sp500GrossTotalReturn && q.Venue == "US")))
            .GroupBy(q => new { q.SessionDate, q.InstrumentId, q.Venue })
            .Select(group => group.OrderByDescending(q => q.Revision).First())
            .ToListAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(new(portfolio, trades, splits), cash, quotes);
    }
}
