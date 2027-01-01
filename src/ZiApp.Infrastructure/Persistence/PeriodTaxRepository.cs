using System.Data;

using Microsoft.EntityFrameworkCore;

using ZiApp.Application.Portfolios;
using ZiApp.Application.Reports;

namespace ZiApp.Infrastructure.Persistence;

public sealed class PeriodTaxRepository(ApplicationDbContext db, IPortfolioCashRepository cash) : IPeriodTaxRepository
{
    public async Task<PeriodSources?> LoadAsync(Guid ownerId, Guid? portfolioId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // All portfolios, dividends and rates must come from the same moment.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var ids = await db.Portfolios.Where(item => item.OwnerAccountId == ownerId && (portfolioId == null || item.Id == portfolioId))
            .OrderBy(item => item.Name).ThenBy(item => item.Id).Select(item => item.Id).ToListAsync(cancellationToken);
        if (portfolioId is not null && ids.Count == 0) { return null; }

        var portfolios = new List<PeriodSource>();
        foreach (Guid id in ids)
        {
            var ledger = (await db.LoadReportLedgerAsync(ownerId, id, now, cancellationToken))!;
            var dividends = (await cash.GetDividendsAsync(ownerId, id, null, cancellationToken))!;
            // An empty portfolio says nothing in a report about all of them.
            if (portfolioId is null && ledger.Trades.Count == 0 && dividends is { KnownThrough: null, Payments.Count: 0 }) { continue; }
            portfolios.Add(new(ledger, dividends));
        }

        var rates = await db.TaxSettingsRevisions.AsNoTracking().Where(item => item.OwnerAccountId == ownerId).ToListAsync(cancellationToken);
        return new(portfolios, rates.GroupBy(item => item.TaxYear)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.CreatedAtUtc).ThenByDescending(item => item.Id).First()));
    }
}
