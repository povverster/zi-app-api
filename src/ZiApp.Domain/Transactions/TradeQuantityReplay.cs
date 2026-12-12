using ZiApp.Domain.Instruments;

namespace ZiApp.Domain.Transactions;

/// <summary>Replays the same FIFO events once for one or more chronological cutoffs.</summary>
public sealed class TradeQuantityReplay
{
    private readonly Queue<QuantityEvent> _events;
    private readonly Dictionary<Guid, List<decimal>> _lots = [];
    private readonly Dictionary<Guid, decimal> _holdings = [];
    private DateTimeOffset _through;

    public TradeQuantityReplay(IEnumerable<InvestmentTransaction> trades, IEnumerable<StockSplit> splits)
    {
        ArgumentNullException.ThrowIfNull(trades);
        ArgumentNullException.ThrowIfNull(splits);
        var events = trades.Where(t => !t.IsSuperseded)
            .Select(t => new QuantityEvent(t.InstrumentId, t.FifoOrderId.ToString("D"), t.ExecutedAtUtc, t, null))
            .Concat(splits.Where(s => !s.IsSuperseded)
                .Select(s => new QuantityEvent(s.InstrumentId, s.FifoOrderId.ToString("D"), s.EffectiveAtUtc, null, s)))
            .OrderBy(item => item.Time).ThenBy(item => item.Id, StringComparer.Ordinal);
        _events = new(events);
    }

    public IReadOnlyDictionary<Guid, decimal> Through(DateTimeOffset cutoff)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cutoff, _through);
        _through = cutoff;
        var changed = new HashSet<Guid>();
        while (_events.TryPeek(out var item) && item.Time <= cutoff)
        {
            _events.Dequeue();
            if (!_lots.TryGetValue(item.InstrumentId, out var lots))
            {
                if (item.Split is not null) { continue; }
                lots = [];
                _lots.Add(item.InstrumentId, lots);
            }
            Apply(lots, item);
            changed.Add(item.InstrumentId);
        }

        foreach (var id in changed) { _holdings[id] = _lots[id].Sum(); }
        return new Dictionary<Guid, decimal>(_holdings);
    }

    private static void Apply(List<decimal> lots, QuantityEvent item)
    {
        if (item.Split is not null)
        {
            // Keep individual lots so split rounding matches the FIFO calculator.
            for (int i = 0; i < lots.Count; i++)
            {
                lots[i] = SplitQuantity.Apply(lots[i], item.Split.Numerator, item.Split.Denominator);
            }
            return;
        }

        var trade = item.Trade!;
        if (trade.Side == TradeSide.Buy)
        {
            lots.Add(trade.Quantity);
            return;
        }

        decimal remaining = trade.Quantity;
        for (int i = 0; i < lots.Count && remaining > 0m; i++)
        {
            decimal matched = Math.Min(lots[i], remaining);
            lots[i] -= matched;
            remaining -= matched;
        }
        if (remaining > 0m) { throw new InvalidOperationException("A sale exceeds available holdings."); }
    }

    private sealed record QuantityEvent(Guid InstrumentId, string Id, DateTimeOffset Time, InvestmentTransaction? Trade, StockSplit? Split);
}
