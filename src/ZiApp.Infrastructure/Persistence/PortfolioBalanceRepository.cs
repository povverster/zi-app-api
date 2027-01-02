using System.Data;

using Microsoft.EntityFrameworkCore;

using ZiApp.Application.Portfolios;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence;

public sealed class PortfolioBalanceRepository(ApplicationDbContext db) : IPortfolioBalanceRepository
{
    private DbSet<PortfolioBalance> Balances => db.Set<PortfolioBalance>();

    public async Task<BalanceResult> GetAsync(Guid owner, Guid portfolioId, DayPeriod? period, CancellationToken cancellationToken)
    {
        // Records and deposits must come from the same moment.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        return await db.Portfolios.AnyAsync(x => x.Id == portfolioId && x.OwnerAccountId == owner, cancellationToken)
            ? await CompareAsync(portfolioId, period, cancellationToken)
            : new(null, BalanceError.NotFound);
    }

    public Task<BalanceResult> AddAsync(Guid owner, PortfolioBalance balance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(balance);
        return ChangeAsync(owner, balance.PortfolioId, balance.Date, saved =>
        {
            if (saved is not null) { return BalanceError.DateTaken; }
            Balances.Add(balance);
            return null;
        }, cancellationToken);
    }

    public Task<BalanceResult> UpdateAsync(Guid owner, PortfolioBalance balance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(balance);
        return ChangeAsync(owner, balance.PortfolioId, balance.Date, saved =>
        {
            if (saved is null) { return BalanceError.NotFound; }
            saved.BalanceUsd = balance.BalanceUsd;
            saved.IndexLevel = balance.IndexLevel;
            return null;
        }, cancellationToken);
    }

    public Task<BalanceResult> DeleteAsync(Guid owner, Guid portfolioId, DateOnly day, CancellationToken cancellationToken) =>
        ChangeAsync(owner, portfolioId, day, saved =>
        {
            if (saved is null) { return BalanceError.NotFound; }
            Balances.Remove(saved);
            return null;
        }, cancellationToken);

    private async Task<BalanceResult> ChangeAsync(Guid owner, Guid portfolioId, DateOnly day,
        Func<PortfolioBalance?, BalanceError?> change, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var portfolios = await db.Portfolios.FromSql(
            $"SELECT * FROM portfolios WHERE id = {portfolioId} AND owner_account_id = {owner} FOR UPDATE")
            .AsNoTracking().ToListAsync(cancellationToken);
        if (portfolios.Count == 0) { return new(null, BalanceError.NotFound); }
        if (portfolios[0].IsArchived) { return new(null, BalanceError.Archived); }
        var saved = await Balances.SingleOrDefaultAsync(x => x.PortfolioId == portfolioId && x.Date == day, cancellationToken);
        if (change(saved) is { } error) { return new(null, error); }
        await db.SaveChangesAsync(cancellationToken);
        var result = await CompareAsync(portfolioId, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<BalanceResult> CompareAsync(Guid portfolioId, DayPeriod? period, CancellationToken cancellationToken)
    {
        var records = await Balances.AsNoTracking().Where(x => x.PortfolioId == portfolioId).OrderBy(x => x.Date).ToListAsync(cancellationToken);
        var cash = await db.Set<PortfolioCashStatement>().AsNoTracking().Include(x => x.Movements)
            .Where(x => x.PortfolioId == portfolioId).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(cancellationToken);
        return new(BalanceComparison.From(records, cash, period));
    }
}