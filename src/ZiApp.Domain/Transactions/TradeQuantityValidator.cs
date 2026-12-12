using ZiApp.Domain.Instruments;

namespace ZiApp.Domain.Transactions;

/// <summary>Checks chronological holdings without inventing exchange rates or tax results.</summary>
public static class TradeQuantityValidator
{
    public static bool CanExecute(IEnumerable<InvestmentTransaction> trades, IEnumerable<StockSplit> splits)
    {
        try { GetHoldings(trades, splits); return true; }
        catch (InvalidOperationException) { return false; }
    }

    public static IReadOnlyDictionary<Guid, decimal> GetHoldings(IEnumerable<InvestmentTransaction> trades, IEnumerable<StockSplit> splits) =>
        new TradeQuantityReplay(trades, splits).Through(DateTimeOffset.MaxValue);
}