using Microsoft.EntityFrameworkCore;

using ZiApp.Application.Portfolios;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence;

public sealed class PortfolioCashRepository(ApplicationDbContext db) : IPortfolioCashRepository
{
    public async Task<CashResult> GetAsync(Guid owner, Guid portfolioId, int? revision, CancellationToken cancellationToken)
    {
        if (!await db.Portfolios.AnyAsync(x => x.Id == portfolioId && x.OwnerAccountId == owner, cancellationToken))
        {
            return new(null, CashError.NotFound);
        }

        var query = Statements(portfolioId);
        if (revision.HasValue) { query = query.Where(x => x.Revision == revision.Value); }
        var statement = await query.OrderByDescending(x => x.Revision).FirstOrDefaultAsync(cancellationToken);
        return revision.HasValue && statement is null ? new(null, CashError.NotFound) : await NamedAsync(CashStatementDetails.From(statement), cancellationToken);
    }

    public async Task<CashResult> SaveAsync(Guid owner, Guid portfolioId, CashStatementInput input, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var portfolios = await db.Portfolios.FromSql(
            $"SELECT * FROM portfolios WHERE id = {portfolioId} AND owner_account_id = {owner} FOR UPDATE")
            .AsNoTracking().ToListAsync(cancellationToken);
        if (portfolios.Count == 0) { return new(null, CashError.NotFound); }
        if (portfolios[0].IsArchived) { return new(null, CashError.Archived); }

        var next = CashStatementBuilder.Build(portfolioId, input);
        if (next is null) { return new(null, CashError.InvalidInput); }

        var latest = await Statements(portfolioId).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(cancellationToken);
        var details = CashStatementDetails.From(next);
        if (latest?.Revision == next.Revision)
        {
            var previous = CashStatementDetails.From(latest);
            // An identical replay of the last successful PUT returns that saved revision.
            if (previous with { Movements = details.Movements } == details && previous.Movements.SequenceEqual(details.Movements))
            {
                return await NamedAsync(previous, cancellationToken);
            }
        }

        if ((latest?.Revision ?? 0) != input.ExpectedRevision) { return new(null, CashError.StaleRevision); }

        Guid[] ids = next.Movements.Where(x => x.InstrumentId.HasValue).Select(x => x.InstrumentId!.Value).Distinct().ToArray();
        if (ids.Length > 0 && await db.Instruments.CountAsync(x => ids.Contains(x.Id) && x.CurrencyCode == "USD", cancellationToken) != ids.Length)
        {
            return new(null, CashError.InvalidInput);
        }

        db.Add(next);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await NamedAsync(details, cancellationToken);
    }

    public async Task<DividendOverview?> GetDividendsAsync(Guid owner, Guid portfolioId, CancellationToken cancellationToken)
    {
        if (!await db.Portfolios.AnyAsync(x => x.Id == portfolioId && x.OwnerAccountId == owner, cancellationToken)) { return null; }
        var statement = await Statements(portfolioId).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(cancellationToken);
        Guid[] ids = (statement?.Movements ?? []).Select(x => x.InstrumentId).OfType<Guid>().Distinct().ToArray();
        var names = await db.Instruments.Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => new DividendAssetName(x.Symbol, x.Name), cancellationToken);
        return DividendOverview.From(statement, names);
    }

    private async Task<CashResult> NamedAsync(CashStatementDetails details, CancellationToken cancellationToken)
    {
        Guid[] ids = details.Movements.Select(x => x.InstrumentId).OfType<Guid>().Distinct().ToArray();
        if (ids.Length == 0) { return new(details); }
        var symbols = await db.Instruments.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Symbol, cancellationToken);
        return new(details with
        {
            Movements = details.Movements.Select(x => x.InstrumentId is { } id ? x with { Symbol = symbols[id] } : x).ToList(),
        });
    }

    private IQueryable<PortfolioCashStatement> Statements(Guid portfolioId) =>
        db.Set<PortfolioCashStatement>().AsNoTracking().Where(x => x.PortfolioId == portfolioId).Include(x => x.Movements);
}
