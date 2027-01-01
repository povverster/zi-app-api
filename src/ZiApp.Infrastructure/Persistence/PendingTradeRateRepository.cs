using Microsoft.EntityFrameworkCore;

using ZiApp.Application.ExchangeRates;
using ZiApp.Domain.Transactions;

namespace ZiApp.Infrastructure.Persistence;

public sealed class PendingTradeRateRepository(ApplicationDbContext db) : IPendingTradeRateRepository
{
    public async Task<int?> CountAsync(Guid ownerId, Guid portfolioId, CancellationToken cancellationToken) =>
        await db.Portfolios.AnyAsync(item => item.Id == portfolioId && item.OwnerAccountId == ownerId, cancellationToken)
            ? await Pending(portfolioId).CountAsync(cancellationToken) : null;

    public async Task<PendingRateTrades?> FindAsync(Guid ownerId, Guid portfolioId, CancellationToken cancellationToken)
    {
        var portfolio = await db.Portfolios.AsNoTracking().SingleOrDefaultAsync(item => item.Id == portfolioId
            && item.OwnerAccountId == ownerId, cancellationToken);
        return portfolio is null ? null
            : new(portfolio.IsArchived, await Pending(portfolioId).AsNoTracking().ToListAsync(cancellationToken));
    }

    public async Task<RateResult<AttachedRates>> AttachAsync(Guid ownerId, Guid portfolioId,
        IReadOnlyCollection<Guid> rateIds, DateTimeOffset resolvedAtUtc, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var portfolios = await db.Portfolios.FromSql(
            $"SELECT * FROM portfolios WHERE id = {portfolioId} AND owner_account_id = {ownerId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (portfolios.Count == 0) { return new(null, RateError.NotFound); }
        if (portfolios[0].IsArchived) { return new(null, RateError.Archived); }
        var rates = await db.ExchangeRates.Where(rate => rateIds.Contains(rate.Id) && rate.CurrencyCode == "USD"
            && rate.Source == NbuRateSource.Key && rate.ResponseSha256 != null)
            .ToDictionaryAsync(rate => rate.EffectiveDate, cancellationToken);
        // Read under the lock: trades may have been corrected or resolved during the NBU calls.
        var trades = await Pending(portfolioId).ToListAsync(cancellationToken);
        int resolved = 0;
        foreach (var trade in trades)
        {
            if (TradeRatePolicy.SelectDate(trade) is not { } date || !rates.TryGetValue(date, out var rate)) { continue; }
            trade.ResolveExchangeRate(rate, date, TradeRatePolicy.VersionFor(trade), ownerId, resolvedAtUtc);
            resolved++;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(new AttachedRates(resolved, trades.Count - resolved));
    }

    private IQueryable<InvestmentTransaction> Pending(Guid portfolioId) =>
        db.InvestmentTransactions.Where(trade => trade.PortfolioId == portfolioId
            && !trade.IsSuperseded && trade.ExchangeRateId == null);
}