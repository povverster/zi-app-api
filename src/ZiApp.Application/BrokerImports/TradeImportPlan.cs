using ZiApp.Application.ExchangeRates;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.BrokerImports;

/// <param name="Instruments">The assets of the file and of the portfolio.</param>
/// <param name="Trades">Every trade of the portfolio, including superseded ones.</param>
public sealed record TradeImportLedger(Portfolio Portfolio, IReadOnlyList<Instrument> Instruments,
    IReadOnlyList<InvestmentTransaction> Trades, IReadOnlyList<StockSplit> Splits);

/// <param name="Current">The trade in the portfolio.</param>
/// <param name="Replacement">The same trade as the file describes it. It keeps the place in the FIFO order.</param>
public sealed record TradeImportMatch(InvestmentTransaction Current, InvestmentTransaction Replacement);

/// <summary>Compares the trades of a broker file with a portfolio. Saves nothing.</summary>
public sealed class TradeImportPlan
{
    private readonly IReadOnlyList<InvestmentTransaction> active;
    private readonly IReadOnlyList<StockSplit> splits;
    private readonly List<InvestmentTransaction> unchanged = [];

    /// <summary>Every symbol of the file must belong to an asset of the ledger.</summary>
    public TradeImportPlan(IReadOnlyList<BrokerTrade> file, TradeImportLedger ledger, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(ledger);
        splits = ledger.Splits;
        active = ledger.Trades.Where(trade => !trade.IsSuperseded)
            .OrderBy(trade => trade.ExecutedAtUtc).ThenBy(trade => trade.FifoOrderId).ToList();
        var symbols = ledger.Instruments.ToDictionary(item => item.Id, item => item.Symbol);
        var used = ledger.Trades.Select(trade => trade.InstrumentId).ToHashSet();
        // Older data can hold one symbol on two exchanges. Then the one this portfolio already uses is meant.
        var instruments = ledger.Instruments.GroupBy(item => item.Symbol, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(item => used.Contains(item.Id)).First().Id, StringComparer.Ordinal);
        var earlier = ledger.Trades.Where(trade => trade.IsSuperseded).ToLookup(trade => trade.FifoOrderId);
        var open = active.ToHashSet();

        bool Same(InvestmentTransaction trade, BrokerTrade row) => symbols[trade.InstrumentId] == row.Symbol
            && trade.Side == row.Side && trade.ExecutedAtUtc == row.ExecutedAtUtc && trade.Quantity == row.Quantity
            && trade.UnitPriceUsd == row.UnitPriceUsd && trade.FeeUsd == row.FeeUsd;
        // The file still says what an earlier version of this trade said, so the owner corrected it on purpose.
        bool Corrected(InvestmentTransaction trade, BrokerTrade row) =>
            earlier[trade.FifoOrderId].Any(version => version.BrokerTransactionId == row.Number && Same(version, row));
        // A trade typed in by hand without a number, before its broker file was imported.
        bool Typed(InvestmentTransaction trade, BrokerTrade row) => trade.BrokerTransactionId is null
            && symbols[trade.InstrumentId] == row.Symbol && trade.Side == row.Side && trade.Quantity == row.Quantity
            && trade.UnitPriceUsd == row.UnitPriceUsd && TradeRatePolicy.SelectDate(trade) == DateOnly.FromDateTime(row.ExecutedAtUtc.DateTime);

        var matches = new Dictionary<BrokerTrade, InvestmentTransaction>();
        // Numbers first, for every row. Otherwise a similar trade could take the place of the right one.
        foreach (Func<InvestmentTransaction, BrokerTrade, bool> rule in new Func<InvestmentTransaction, BrokerTrade, bool>[]
            { (trade, row) => trade.BrokerTransactionId == row.Number, Corrected, Typed })
        {
            foreach (var row in file.Where(row => !matches.ContainsKey(row)))
            {
                if (open.Count > 0 && active.FirstOrDefault(trade => open.Contains(trade) && rule(trade, row)) is { } found)
                {
                    matches[row] = found;
                    open.Remove(found);
                }
            }
        }

        NotInFile = active.Where(open.Contains).ToList();
        for (int index = 0; index < file.Count; index++)
        {
            var row = file[index];
            var current = matches.GetValueOrDefault(row);
            if (current is not null && current.BrokerTransactionId == row.Number && Same(current, row))
            {
                unchanged.Add(current);
                continue;
            }

            // IDs grow with the row, because they order trades of the same second.
            var trade = new InvestmentTransaction(Guid.CreateVersion7(now.AddMilliseconds(index)), ledger.Portfolio.Id,
                instruments[row.Symbol], null, row.Side, row.ExecutedAtUtc, row.Quantity, row.UnitPriceUsd, row.FeeUsd, row.Number,
                current?.FifoOrderId, row.ExecutedAtUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
            if (current is null) { Added.Add(trade); }
            else { (Corrected(current, row) ? KeptCorrections : Updated).Add(new(current, trade)); }
        }
    }

    public List<InvestmentTransaction> Added { get; } = [];

    /// <summary>The broker data differs from the portfolio.</summary>
    public List<TradeImportMatch> Updated { get; } = [];

    /// <summary>The owner corrected these after an import and the file did not change. Only a replacement overwrites them.</summary>
    public List<TradeImportMatch> KeptCorrections { get; } = [];

    public IReadOnlyList<InvestmentTransaction> NotInFile { get; }

    public int Unchanged => unchanged.Count;

    /// <summary>Assets whose sales would exceed the earlier purchases after the import.</summary>
    public IReadOnlyList<Guid> Oversold(bool replace)
    {
        var updated = Updated.Select(match => match.Current).ToHashSet();
        var result = replace
            ? unchanged.Concat(KeptCorrections.Concat(Updated).Select(match => match.Replacement)).Concat(Added)
            : active.Where(trade => !updated.Contains(trade)).Concat(Updated.Select(match => match.Replacement)).Concat(Added);
        return result.GroupBy(trade => trade.InstrumentId)
            .Where(group => !CanExecute(group, splits.Where(split => split.InstrumentId == group.Key))).Select(group => group.Key).ToList();
    }

    private static bool CanExecute(IEnumerable<InvestmentTransaction> trades, IEnumerable<StockSplit> splits)
    {
        try { return TradeQuantityValidator.CanExecute(trades, splits); }
        catch (OverflowException) { return false; }
    }
}
