using Microsoft.EntityFrameworkCore;

using ZiApp.Application.Ledger;
using ZiApp.Application.Reports;

namespace ZiApp.Infrastructure.Persistence;

internal static class ReportLedgerQuery
{
    public static async Task<HoldingsLedger?> LoadReportLedgerAsync(this ApplicationDbContext db, Guid ownerId, Guid portfolioId,
        DateTimeOffset through, CancellationToken cancellationToken)
    {
        var portfolio = await db.Portfolios.AsNoTracking().SingleOrDefaultAsync(p => p.Id == portfolioId && p.OwnerAccountId == ownerId, cancellationToken);
        if (portfolio is null) { return null; }
        var trades = await db.InvestmentTransactions.AsNoTracking().Include(t => t.Instrument).Include(t => t.ExchangeRate)
            .Where(t => t.PortfolioId == portfolioId && !t.IsSuperseded && t.ExecutedAtUtc <= through)
            .OrderBy(t => t.Id).Take(PeriodTaxTrades.MaxTrades + 1).ToListAsync(cancellationToken);
        if (trades.Count > PeriodTaxTrades.MaxTrades) { throw new ReportValidationException(ReportError.TooLarge); }
        var ids = trades.Select(t => t.InstrumentId).Distinct().ToArray();
        var splits = await db.StockSplits.AsNoTracking().Where(s => ids.Contains(s.InstrumentId) && !s.IsSuperseded && s.EffectiveAtUtc <= through)
            .OrderBy(s => s.Id).Take(PeriodTaxTrades.MaxSplits + 1).ToListAsync(cancellationToken);
        if (splits.Count > PeriodTaxTrades.MaxSplits) { throw new ReportValidationException(ReportError.TooLarge); }
        return new(portfolio, trades, splits);
    }
}
