using System.Data;
using System.Globalization;

using Microsoft.EntityFrameworkCore;

using ZiApp.Application.Portfolios;
using ZiApp.Application.Reports;
using ZiApp.Domain.Portfolios;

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

    public async Task<int?> FirstYearAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        // The broker's calendar date is the start of the recorded text, such as 2025-12-31T23:00:00-05:00.
        var trades = db.InvestmentTransactions.Where(item => item.Portfolio.OwnerAccountId == ownerId && !item.IsSuperseded);
        var statements = db.Set<PortfolioCashStatement>();
        var dividends = statements.Where(item => db.Portfolios.Any(portfolio => portfolio.Id == item.PortfolioId && portfolio.OwnerAccountId == ownerId)
                && !statements.Any(later => later.PortfolioId == item.PortfolioId && later.Revision > item.Revision))
            .SelectMany(item => item.Movements).Where(item => item.Kind == CashMovementKind.NetDividend);
        string?[] texts =
        [
            await trades.MinAsync(item => item.ExecutedAtOriginal, cancellationToken),
            await dividends.MinAsync(item => item.EffectiveAtOriginal, cancellationToken),
        ];
        var years = texts.Select(text => text is null ? null : (int?)int.Parse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture))
            .Append((await trades.Where(item => item.ExecutedAtOriginal == null).MinAsync(item => (DateTimeOffset?)item.ExecutedAtUtc, cancellationToken))?.Year)
            .Append(await db.TaxSettingsRevisions.Where(item => item.OwnerAccountId == ownerId).MinAsync(item => (int?)item.TaxYear, cancellationToken));
        return years.Min();
    }
}
