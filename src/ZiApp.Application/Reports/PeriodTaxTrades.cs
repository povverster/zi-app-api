using ZiApp.Application.ExchangeRates;
using ZiApp.Application.Ledger;
using ZiApp.Domain.Tax;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.Reports;

/// <param name="Trades">The sold assets' trades up to their last sale of the period, in FIFO order.</param>
/// <param name="BrokerDates">The broker calendar date of each of them.</param>
public sealed record PreparedTrades(IReadOnlyList<InvestmentTransaction> Trades, IReadOnlyDictionary<Guid, DateOnly> BrokerDates);

public static class PeriodTaxTrades
{
    public const int MaxTrades = 10000;
    public const int MaxSplits = 10000;

    /// <param name="from">The first broker calendar date of the sales.</param>
    /// <param name="to">The last one.</param>
    public static PreparedTrades Prepare(HoldingsLedger ledger, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        if (ledger.Trades.Count > MaxTrades || ledger.Splits.Count > MaxSplits) { throw new ReportValidationException(ReportError.TooLarge); }
        if (ledger.Portfolio.BaseCurrencyCode != "USD") { throw new ReportValidationException(ReportError.UnsupportedCurrency); }
        var current = ledger.Trades.Where(t => !t.IsSuperseded).ToList();
        var dates = current.ToDictionary(t => t.Id, t => TradeRatePolicy.SelectDate(t)
            ?? throw new ReportValidationException(ReportError.InvalidLedger));
        // Only instruments sold in this period matter. Include their entire
        // preceding instant-ordered history, not just purchases made during the period.
        var cutoffs = current.Where(t => t.Side == TradeSide.Sell && dates[t.Id] >= from && dates[t.Id] <= to)
            .GroupBy(t => t.InstrumentId).ToDictionary(g => g.Key, g => g.Max(t => t.ExecutedAtUtc));
        var trades = current.Where(t => cutoffs.TryGetValue(t.InstrumentId, out var cutoff) && t.ExecutedAtUtc <= cutoff)
            .OrderBy(t => t.ExecutedAtUtc).ThenBy(t => t.FifoOrderId.ToString("D"), StringComparer.Ordinal)
            .ThenBy(t => t.Id).ToList();
        if (trades.Any(t => t.Instrument.CurrencyCode != "USD")) { throw new ReportValidationException(ReportError.UnsupportedCurrency); }
        return new(trades, dates);
    }

    /// <summary>Matches the whole history and returns the sales of the period. Every trade needs its rate.</summary>
    public static IEnumerable<(Guid InstrumentId, RealizedTaxLotMatch Match)> Matches(HoldingsLedger ledger, PreparedTrades prepared,
        DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(prepared);
        foreach (var group in prepared.Trades.GroupBy(t => t.InstrumentId).OrderBy(g => g.Key))
        {
            DateTimeOffset through = group.Max(t => t.ExecutedAtUtc);
            var purchases = group.Where(t => t.Side == TradeSide.Buy).Select(t => new PurchaseTaxLot(t.Id.ToString("D"),
                t.ExecutedAtUtc, t.Quantity, t.UnitPriceUsd, t.FeeUsd, t.ExchangeRate!.RateToUah, t.FifoOrderId.ToString("D")));
            var sales = group.Where(t => t.Side == TradeSide.Sell).Select(t => new SaleTaxTransaction(t.Id.ToString("D"),
                t.ExecutedAtUtc, t.Quantity, t.UnitPriceUsd, t.FeeUsd, t.ExchangeRate!.RateToUah, t.FifoOrderId.ToString("D")));
            var splits = ledger.Splits.Where(s => !s.IsSuperseded && s.InstrumentId == group.Key && s.EffectiveAtUtc <= through)
                .Select(s => new StockSplitEvent(s.Id.ToString("D"), s.EffectiveAtUtc, s.Numerator, s.Denominator, s.FifoOrderId.ToString("D")));
            var result = FifoRealizedGainCalculator.Calculate(purchases, sales, splits);
            foreach (var match in result.Matches)
            {
                var sold = prepared.BrokerDates[Guid.Parse(match.SaleId)];
                if (sold >= from && sold <= to) { yield return (group.Key, match); }
            }
        }
    }
}
