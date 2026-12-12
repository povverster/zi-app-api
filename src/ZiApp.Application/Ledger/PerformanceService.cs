using ZiApp.Application.Security;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.Ledger;

public sealed class PerformanceService(ICurrentAccount account, IPerformanceRepository repository, TimeProvider clock)
{
    // Only synthetic observations are enabled until a licensed source is selected.
    public const string Source = "fixture";

    public async Task<LedgerResult<PerformanceSeries>> GetAsync(Guid portfolioId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        Guid? owner = await account.GetActiveAccountIdAsync(cancellationToken);
        if (owner is null) { return new(null, LedgerError.AccountUnavailable); }

        var sessions = UsEquityCalendar.Completed(from, to, clock.GetUtcNow());
        var through = sessions.Count == 0 ? DateTimeOffset.MinValue : sessions[^1].CloseUtc;
        var data = await repository.LoadAsync(owner.Value, portfolioId, from, through, cancellationToken);
        if (data is null) { return new(null, LedgerError.NotFound); }
        if (data.Ledger.Portfolio.BaseCurrencyCode != "USD" || data.Ledger.Trades.Any(t => t.Instrument.CurrencyCode != "USD"))
        {
            return new(null, LedgerError.UnsupportedCurrency);
        }

        try
        {
            var points = Calculate(data, sessions, cancellationToken);
            return new(new(portfolioId, from, to, data.Cash?.Revision, "daily-usd-twr-v1", Source,
                CloseSeries.Sp500GrossTotalReturn, points));
        }
        catch (OverflowException) { return new(null, LedgerError.ArithmeticNotRepresentable); }
        catch (InvalidOperationException) { return new(null, LedgerError.InvalidLedger); }
    }

    private static List<PerformancePoint> Calculate(PerformanceInputs data, IReadOnlyList<EquitySession> sessions,
        CancellationToken cancellationToken)
    {
        var quotes = data.Quotes.ToDictionary(q => (q.ClosedAtUtc, q.InstrumentId, q.Venue));
        var ledger = data.Ledger;
        var venues = ledger.Trades.DistinctBy(t => t.InstrumentId).ToDictionary(t => t.InstrumentId, t => t.Instrument.ExchangeCode);
        var cash = new PerformanceCash(data.Cash, ledger.Trades);
        var returns = new PerformanceReturns();
        var points = new List<PerformancePoint>(sessions.Count);
        var replay = new TradeQuantityReplay(ledger.Trades, ledger.Splits);

        foreach (var session in sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var gaps = new List<string>();
            var cutoff = session.CloseUtc;
            var holdings = replay.Through(cutoff);

            var positions = new List<ValuedPosition>();
            decimal? securities = 0m;
            foreach (var (id, quantity) in holdings)
            {
                if (quantity == 0m) { continue; }
                var mark = quotes.GetValueOrDefault((cutoff, id, venues[id]));
                decimal? positionValue = quantity * mark?.Level;
                if (positionValue == 0m && mark?.Level > 0m) { throw new OverflowException(); }
                securities += positionValue;
                positions.Add(new(id, LedgerDecimal.Format(quantity), PerformanceMark.From(mark), Format(positionValue)));
            }
            if (securities is null) { gaps.Add("MissingSecurityClose"); }

            var balance = cash.Advance(cutoff, gaps);
            decimal? value = balance.Cash >= 0m ? balance.Cash + securities : null;
            var index = quotes.GetValueOrDefault((cutoff, null, "US"));
            if (index is null) { gaps.Add("MissingBenchmarkClose"); }

            var linked = returns.Advance(session.Date, value, balance.Deposits, balance.Withdrawals, index?.Level, gaps);
            points.Add(new(session.Date, cutoff, Format(balance.Cash), Format(securities), Format(value),
                Format(balance.Deposits), Format(balance.Withdrawals), Format(balance.Dividends), positions,
                PerformanceMark.From(index), Format(linked.Day), linked.Since, Format(linked.Cumulative), linked.Comparison, gaps));
        }
        return points;
    }

    private static string? Format(decimal? value) => value.HasValue ? LedgerDecimal.Format(value.Value) : null;
}
