using ZiApp.Application.Trading;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.BrokerImports;

/// <param name="Deleted">Current trades to delete together with their correction history.</param>
public sealed record TradeImportChanges(IReadOnlyList<InvestmentTransaction> Added,
    IReadOnlyList<TradeMutation> Updated, IReadOnlyList<InvestmentTransaction> Deleted);

public enum TradeImportSave { Done, NotFound, Conflict }

/// <param name="Names">New names by asset ID.</param>
public sealed record AssetImportChanges(IReadOnlyList<Instrument> Added, IReadOnlyDictionary<Guid, string> Names, IReadOnlyList<Guid> Deleted);

public interface IBrokerImportRepository
{
    // The portfolio stays locked from loading until everything is saved. No changes means only reading.
    // A deleted trade that a saved tax report uses stays in the database as superseded, for that report only.
    Task<TradeImportSave> ImportTradesAsync(Guid ownerId, Guid portfolioId, IReadOnlyCollection<string> symbols,
        Func<TradeImportLedger, TradeImportChanges?> decide, CancellationToken cancellationToken);

    // Locks the portfolio in the same way. The result is saved as the next cash statement. Returns false for an unknown portfolio.
    Task<bool> ImportCashAsync(Guid ownerId, Guid portfolioId, IReadOnlyCollection<string> symbols,
        Func<CashImportLedger, PortfolioCashStatement?> decide, CancellationToken cancellationToken);

    /// <summary>Returns every asset except those symbols, and what a deletion would affect.</summary>
    Task<IReadOnlyList<AssetUsage>> ListAssetUsageAsync(IReadOnlyCollection<string> exceptSymbols, CancellationToken cancellationToken);

    // Saves everything or nothing. An asset that any trade or dividend uses is never deleted.
    Task<AssetImportOutcome<AssetImportResult>> ImportAssetsAsync(AssetImportChanges changes, CancellationToken cancellationToken);
}
