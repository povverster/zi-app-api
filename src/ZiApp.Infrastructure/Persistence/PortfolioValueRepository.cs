using System.Data;

using Microsoft.EntityFrameworkCore;

using ZiApp.Application.Portfolios;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence;

public sealed class PortfolioValueRepository(ApplicationDbContext db) : IPortfolioValueRepository
{
    public async Task<IReadOnlyList<PortfolioLedger>?> LoadAsync(Guid owner, Guid? portfolioId, CancellationToken cancellationToken)
    {
        // Trades, splits and deposits must come from the same moment.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var portfolios = await db.Portfolios.AsNoTracking()
            .Where(x => x.OwnerAccountId == owner && (portfolioId == null ? !x.IsArchived : x.Id == portfolioId)).ToListAsync(cancellationToken);
        if (portfolioId is not null && portfolios.Count == 0) { return null; }
        var ids = portfolios.Select(x => x.Id).ToArray();
        var trades = await db.InvestmentTransactions.AsNoTrackingWithIdentityResolution().Include(x => x.Instrument)
            .Where(x => ids.Contains(x.PortfolioId) && !x.IsSuperseded).ToListAsync(cancellationToken);
        var instruments = trades.Select(x => x.InstrumentId).Distinct().ToArray();
        var splits = await db.StockSplits.AsNoTracking().Where(x => instruments.Contains(x.InstrumentId) && !x.IsSuperseded).ToListAsync(cancellationToken);
        var statements = db.Set<PortfolioCashStatement>();
        var cash = await statements.AsNoTracking().Include(x => x.Movements).AsSplitQuery()
            .Where(x => ids.Contains(x.PortfolioId) && !statements.Any(y => y.PortfolioId == x.PortfolioId && y.Revision > x.Revision))
            .ToDictionaryAsync(x => x.PortfolioId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var byPortfolio = trades.ToLookup(x => x.PortfolioId);
        return portfolios.Select(x =>
        {
            var own = byPortfolio[x.Id].ToList();
            var held = own.Select(trade => trade.InstrumentId).ToHashSet();
            return new PortfolioLedger(x, own, splits.Where(split => held.Contains(split.InstrumentId)).ToList(), cash.GetValueOrDefault(x.Id));
        }).ToList();
    }
}
