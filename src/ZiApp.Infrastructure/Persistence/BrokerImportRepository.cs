using Microsoft.EntityFrameworkCore;

using Npgsql;

using ZiApp.Application.BrokerImports;
using ZiApp.Application.Trading;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence;

public sealed class BrokerImportRepository(ApplicationDbContext db) : IBrokerImportRepository
{
    public async Task<TradeImportSave> ImportTradesAsync(Guid ownerId, Guid portfolioId, IReadOnlyCollection<string> symbols,
        Func<TradeImportLedger, TradeImportChanges?> decide, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decide);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The same locks as a single trade, in the same order.
        await LedgerWriteLock.SharedAsync(db, cancellationToken);
        var portfolios = await db.Portfolios.FromSql(
            $"SELECT * FROM portfolios WHERE id = {portfolioId} AND owner_account_id = {ownerId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (portfolios.Count == 0) { return TradeImportSave.NotFound; }

        var trades = await db.InvestmentTransactions.Where(item => item.PortfolioId == portfolioId).ToListAsync(cancellationToken);
        var used = trades.Select(item => item.InstrumentId).Distinct().ToArray();
        var instruments = await db.Instruments.AsNoTracking().Where(item => symbols.Contains(item.Symbol) || used.Contains(item.Id))
            .OrderBy(item => item.Symbol).ToListAsync(cancellationToken);
        var ids = instruments.Select(item => item.Id).ToArray();
        var splits = await db.StockSplits.AsNoTracking().Where(item => ids.Contains(item.InstrumentId) && !item.IsSuperseded)
            .ToListAsync(cancellationToken);
        if (decide(new(portfolios[0], instruments, trades, splits)) is not { } changes) { return TradeImportSave.Done; }

        try
        {
            // Current trades go first. They hold the broker numbers that their replacements need.
            foreach (var update in changes.Updated) { update.Original!.Supersede(); }
            var chains = changes.Deleted.Select(item => item.FifoOrderId).ToHashSet();
            var versions = trades.Where(item => chains.Contains(item.FifoOrderId)).ToList();
            var versionIds = versions.Select(item => item.Id).ToArray();
            var reported = (await db.TaxLotMatchSnapshots.Where(item =>
                    versionIds.Contains(item.PurchaseTransactionId) || versionIds.Contains(item.SaleTransactionId))
                .Select(item => new { item.PurchaseTransactionId, item.SaleTransactionId }).ToListAsync(cancellationToken))
                .SelectMany(item => new[] { item.PurchaseTransactionId, item.SaleTransactionId }).ToHashSet();
            // A saved tax report keeps its source trades. They only leave every current result.
            var kept = versions.Where(item => reported.Contains(item.Id)).Select(item => item.FifoOrderId).ToHashSet();
            foreach (var trade in changes.Deleted.Where(item => kept.Contains(item.FifoOrderId))) { trade.Supersede(); }
            await db.SaveChangesAsync(cancellationToken);

            var deleted = versions.Where(item => !kept.Contains(item.FifoOrderId)).Select(item => item.Id).ToArray();
            await db.TradeCorrections.Where(item => deleted.Contains(item.OriginalTradeId)).ExecuteDeleteAsync(cancellationToken);
            await db.InvestmentTransactions.Where(item => deleted.Contains(item.Id)).ExecuteDeleteAsync(cancellationToken);

            db.InvestmentTransactions.AddRange(changes.Added);
            db.InvestmentTransactions.AddRange(changes.Updated.Select(item => item.Replacement));
            db.TradeCorrections.AddRange(changes.Updated.Select(item => item.Correction!));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return TradeImportSave.Done;
        }
        catch (Exception exception) when (IsStillLinked(exception))
        {
            // A tax report was saved from these trades at the same moment.
            return TradeImportSave.Conflict;
        }
    }

    public async Task<bool> ImportCashAsync(Guid ownerId, Guid portfolioId, IReadOnlyCollection<string> symbols,
        Func<CashImportLedger, PortfolioCashStatement?> decide, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decide);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // No administrator can delete an asset of these dividends before they are saved.
        await LedgerWriteLock.SharedAsync(db, cancellationToken);
        var portfolios = await db.Portfolios.FromSql(
            $"SELECT * FROM portfolios WHERE id = {portfolioId} AND owner_account_id = {ownerId} FOR UPDATE")
            .AsNoTracking().ToListAsync(cancellationToken);
        if (portfolios.Count == 0) { return false; }

        var statement = await db.Set<PortfolioCashStatement>().AsNoTracking().Include(item => item.Movements)
            .Where(item => item.PortfolioId == portfolioId).OrderByDescending(item => item.Revision).FirstOrDefaultAsync(cancellationToken);
        var used = statement?.Movements.Select(item => item.InstrumentId).OfType<Guid>().Distinct().ToArray() ?? [];
        var instruments = await db.Instruments.AsNoTracking().Where(item => symbols.Contains(item.Symbol) || used.Contains(item.Id))
            .OrderBy(item => item.Symbol).ToListAsync(cancellationToken);
        var trades = await db.InvestmentTransactions.AsNoTracking()
            .Where(item => item.PortfolioId == portfolioId && !item.IsSuperseded).ToListAsync(cancellationToken);
        if (decide(new(portfolios[0], instruments, trades, statement)) is not { } next) { return true; }

        db.Add(next);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<AssetUsage>> ListAssetUsageAsync(
        IReadOnlyCollection<string> exceptSymbols, CancellationToken cancellationToken) =>
        await db.Instruments.AsNoTracking().Where(item => !exceptSymbols.Contains(item.Symbol))
            .OrderBy(item => item.Symbol)
            .Select(item => new AssetUsage(item.Id, item.Symbol, item.Name,
                db.InvestmentTransactions.Any(trade => trade.InstrumentId == item.Id)
                    || db.Set<PortfolioCashMovement>().Any(movement => movement.InstrumentId == item.Id),
                db.StockSplits.Count(split => split.InstrumentId == item.Id && !split.IsSuperseded)))
            .ToListAsync(cancellationToken);

    public async Task<AssetImportOutcome<AssetImportResult>> ImportAssetsAsync(
        AssetImportChanges changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        await using var transaction = await TradingRepository.BeginCatalogChangeAsync(db, cancellationToken);
        if (changes.Deleted.Count > 0)
        {
            // No trade can start to use an asset between this check and its deletion.
            await LedgerWriteLock.ExclusiveAsync(db, cancellationToken);
            var existing = db.Instruments.Where(item => changes.Deleted.Contains(item.Id));
            var used = await existing.Where(item => db.InvestmentTransactions.Any(trade => trade.InstrumentId == item.Id)
                    || db.Set<PortfolioCashMovement>().Any(movement => movement.InstrumentId == item.Id))
                .OrderBy(item => item.Symbol).Select(item => item.Symbol).ToListAsync(cancellationToken);
            if (used.Count > 0) { return new(null, AssetImportError.InUse, string.Join(", ", used)); }

            try
            {
                await db.Set<DailyClose>().Where(item => changes.Deleted.Contains(item.InstrumentId!.Value)).ExecuteDeleteAsync(cancellationToken);
                await db.StockSplits.Where(item => changes.Deleted.Contains(item.InstrumentId)).ExecuteDeleteAsync(cancellationToken);
                if (await existing.ExecuteDeleteAsync(cancellationToken) != changes.Deleted.Count)
                {
                    return new(null, AssetImportError.Changed);
                }
            }
            catch (PostgresException exception) when (IsStillLinked(exception))
            {
                // A dividend for one of them was saved at the same moment.
                return new(null, AssetImportError.Changed);
            }
        }

        var renamed = await db.Instruments.Where(item => changes.Names.Keys.Contains(item.Id)).ToListAsync(cancellationToken);
        if (renamed.Count != changes.Names.Count) { return new(null, AssetImportError.Changed); }
        foreach (var item in renamed) { item.Update(item.Symbol, changes.Names[item.Id], item.Type, item.Isin); }

        if (await TradingRepository.FindTakenAsync(db, changes.Added, cancellationToken) is { } conflict)
        {
            return new(null, AssetImportError.Duplicate, conflict.Symbol);
        }

        db.Instruments.AddRange(changes.Added);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(new AssetImportResult(changes.Added.Select(InstrumentDetails.From).ToList(), renamed.Count, changes.Deleted.Count));
    }

    private static bool IsStillLinked(Exception exception) =>
        (exception as PostgresException ?? exception.InnerException as PostgresException)?.SqlState
            is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation;
}
