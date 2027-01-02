using ZiApp.Application.Ledger;
using ZiApp.Application.MarketData;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Tax;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.Portfolios;

/// <param name="ValueUsd">Null while the price of an owned asset is unknown.</param>
/// <param name="IndexUsd">What the account would have if the same money had followed the S&amp;P 500.</param>
/// <param name="ContributedUsd">The value at the beginning and the deposits less withdrawals after it.</param>
public sealed record ValuePoint(DateOnly Date, string? ValueUsd, string? IndexUsd, string? ContributedUsd);

/// <param name="From">The day at whose close the comparison starts.</param>
/// <param name="GainPercent">A share of the contributed money. Null without any.</param>
/// <param name="DifferenceUsd">The value less the index value.</param>
public sealed record ValueSummary(DateOnly From, DateOnly To, string ValueUsd, string ContributedUsd, string GainUsd, string? GainPercent,
    string? IndexUsd, string? DifferenceUsd);

/// <param name="PriceUsd">The last closing price. Null when it is unknown or does not match the trades.</param>
/// <param name="CostUsd">What the units that are still owned cost, with their fees.</param>
/// <param name="GainUsd">The value less the cost. Sales and dividends are not in it.</param>
/// <param name="SharePercent">Null while another owned asset has no price.</param>
public sealed record OwnedAsset(string Symbol, string Name, string Quantity, string? PriceUsd, string? ValueUsd, string CostUsd,
    string? GainUsd, string? GainPercent, string? SharePercent);

/// <param name="Date">The day of the newest price.</param>
public sealed record OldPrice(string Symbol, DateOnly Date);

/// <param name="ValueUsd">Null while it is unknown.</param>
public sealed record PortfolioShare(Guid Id, string Name, string? ValueUsd, string? SharePercent);

/// <param name="Date">The last day with prices. Null before the first prices arrive.</param>
/// <param name="CashUsd">Null without a cash statement. Negative when deposits are missing.</param>
/// <param name="Assets">The largest value first.</param>
/// <param name="Portfolios">The largest value first. Empty for a single portfolio.</param>
public sealed record OwnedNow(DateOnly? Date, string? TotalUsd, string? CashUsd, string? CashPercent, IReadOnlyList<OwnedAsset> Assets,
    IReadOnlyList<PortfolioShare> Portfolios);

/// <param name="KnownThrough">Deposits or dividends after this day may be missing. Null when none are confirmed.</param>
/// <param name="WithoutCash">Portfolios whose deposits and dividends were never entered. They are not in the points and the summary.</param>
/// <param name="MissingPrices">Owned assets without a price on some day.</param>
/// <param name="UnusualPrices">Assets whose prices are far from their trades, mostly because a split is not recorded. Their prices are not used.</param>
/// <param name="OldPrices">Assets and the S&amp;P 500 whose newest prices could not be loaded. The last known ones are used.</param>
/// <param name="Updating">Missing prices can arrive within a minute.</param>
/// <param name="Periods">The calendar years, quarters and months with trading, newest first.</param>
/// <param name="Points">One for each trading day, oldest first. The first one can be right before the period.</param>
public sealed record PortfolioValue(DateOnly? KnownThrough, IReadOnlyList<string> WithoutCash, IReadOnlyList<string> MissingPrices,
    IReadOnlyList<string> UnusualPrices, IReadOnlyList<OldPrice> OldPrices, bool Updating, IReadOnlyList<DayPeriod> Periods, IReadOnlyList<ValuePoint> Points,
    ValueSummary? Summary, OwnedNow Now);

public sealed record PortfolioLedger(Portfolio Portfolio, IReadOnlyList<InvestmentTransaction> Trades, IReadOnlyList<StockSplit> Splits,
    PortfolioCashStatement? Cash);

/// <summary>Values portfolios at every close and compares them with the same money in the S&amp;P 500.</summary>
internal sealed class PortfolioValuation
{
    private readonly IReadOnlyList<PortfolioLedger> _ledgers;
    private readonly MarketPrices _prices;
    private readonly DateTimeOffset _now;
    private readonly Dictionary<Guid, List<StockSplit>> _splits;
    private readonly HashSet<Guid> _unusual;
    private readonly HashSet<(string Symbol, DateOnly Day)> _missing = [];
    private readonly Dictionary<(string Symbol, DateOnly Day), DateOnly> _old = [];

    public PortfolioValuation(IReadOnlyList<PortfolioLedger> ledgers, MarketPrices prices, DateTimeOffset now)
    {
        (_ledgers, _prices, _now) = (ledgers, prices, now);
        // The stored prices know nothing of a split after the newest of them.
        var newest = ledgers.SelectMany(item => item.Trades).DistinctBy(item => item.InstrumentId).ToDictionary(item => item.InstrumentId,
            item => prices.Newest(MarketSymbol.Of(item.Instrument.Symbol)) is { } day ? MarketPrices.CloseOf(day) : DateTimeOffset.MinValue);
        _splits = ledgers.SelectMany(item => item.Splits).DistinctBy(item => item.Id)
            .Where(item => newest.TryGetValue(item.InstrumentId, out var at) && item.EffectiveAtUtc <= at)
            .GroupBy(item => item.InstrumentId).ToDictionary(group => group.Key, group => group.ToList());
        _unusual = ledgers.SelectMany(item => item.Trades).Where(IsFarFromPrice).Select(item => item.InstrumentId).ToHashSet();
    }

    public PortfolioValue Calculate(DayPeriod? period, bool several, CancellationToken cancellationToken)
    {
        var closes = _prices.Days.Select(day => new Close(day, MarketPrices.CloseOf(day))).Where(item => item.AtUtc <= _now).ToList();
        var tracks = _ledgers.Where(item => item.Cash is not null).Select(item => Follow(item, closes, cancellationToken))
            .Where(item => item.Rows.Count > 0).ToList();
        var days = tracks.SelectMany(item => item.Rows).Select(item => item.Day).Distinct().Order().ToList();
        // The result of a period starts with the close before it, where the previous period ended.
        var before = period is null ? default : days.LastOrDefault(day => day < period.From);
        var start = days.FirstOrDefault(day => day >= before && tracks.TrueForAll(item => item.CanStart(day)), DateOnly.MaxValue);
        var points = Add(tracks.Select(item => Compare(item, start)).ToList(), days.Where(day => day >= start && (period is null || day <= period.To))).ToList();
        var months = days.Select(day => new DateOnly(day.Year, day.Month, 1)).Distinct();
        var now = Now(closes, tracks, several);
        var unusual = _ledgers.SelectMany(item => item.Trades).Where(item => _unusual.Contains(item.InstrumentId)).Select(item => item.Instrument.Symbol);
        // Assets without a price were found while the days were calculated.
        bool IsShown(DateOnly day) => day == now.Date || (day >= before && (period is null || day <= period.To));
        var missing = _missing.Where(item => IsShown(item.Day)).Select(item => item.Symbol);
        var old = _old.Where(item => IsShown(item.Key.Day)).Select(item => new OldPrice(item.Key.Symbol, item.Value));
        return new(Known(), _ledgers.Where(item => item.Cash is null && item.Trades.Count > 0).Select(item => item.Portfolio.Name).ToList(),
            missing.Distinct().Order(StringComparer.Ordinal).ToList(), unusual.Distinct().Order(StringComparer.Ordinal).ToList(),
            old.Distinct().OrderBy(item => item.Symbol, StringComparer.Ordinal).ToList(), false, DayPeriod.Around(months).ToList(),
            points.Select(item => new ValuePoint(item.Day, Cents(item.Value), Cents(item.Index), Cents(item.Contributed))).ToList(),
            points.Count > 0 ? Summarize(start, points[^1]) : null, now);
    }

    private DateOnly? Known()
    {
        var known = _ledgers.Select(item => item.Cash).OfType<PortfolioCashStatement>()
            .Select(item => item.FlowsConfirmedThroughUtc < item.DividendsConfirmedThroughUtc
                ? item.FlowsConfirmedThroughUtc : item.FlowsConfirmedThroughUtc is null ? null : item.DividendsConfirmedThroughUtc).ToList();
        return known.Count == 0 || known.Contains(null) ? null : DateOnly.FromDateTime(known.Min()!.Value.UtcDateTime);
    }

    // The value at every close since the first movement of money, and what was paid in since the previous close.
    private Track Follow(PortfolioLedger ledger, List<Close> closes, CancellationToken cancellationToken)
    {
        var statement = ledger.Cash!;
        var trades = ledger.Trades.OrderBy(item => item.ExecutedAtUtc).ToList();
        var moves = statement.Movements.Select(item => (At: item.EffectiveAtUtc, Usd: CashEffect.Of(item),
                Flow: item.Kind is CashMovementKind.Deposit or CashMovementKind.Withdrawal ? CashEffect.Of(item) : 0m))
            // The opening balance already has everything up to its time.
            .Concat(trades.Where(item => item.ExecutedAtUtc > statement.OpeningAtUtc).Select(item => (At: item.ExecutedAtUtc, Usd: CashEffect.Of(item), Flow: 0m)))
            .OrderBy(item => item.At).ToList();
        bool empty = statement.OpeningUsd == 0m && trades.TrueForAll(item => item.ExecutedAtUtc > statement.OpeningAtUtc);
        if (empty && moves.Count == 0) { return new(ledger.Portfolio, true, [], []); }

        var begins = empty ? moves[0].At : statement.OpeningAtUtc;
        var replay = new TradeQuantityReplay(ledger.Trades, ledger.Splits);
        var instruments = Instruments(ledger.Trades);
        var rows = new List<Row>();
        decimal cash = statement.OpeningUsd;
        int next = 0;
        foreach (var close in closes.Where(item => item.AtUtc >= begins))
        {
            cancellationToken.ThrowIfCancellationRequested();
            decimal flow = 0m;
            for (; next < moves.Count && moves[next].At <= close.AtUtc; next++)
            {
                cash += moves[next].Usd;
                flow += moves[next].Flow;
            }

            decimal? value = cash;
            foreach (var (id, quantity) in replay.Through(close.AtUtc))
            {
                if (quantity != 0m) { value += Worth(instruments[id], quantity, close); }
            }

            rows.Add(new(close.Day, value, cash, flow));
        }

        return new(ledger.Portfolio, empty, rows, rows.ToDictionary(item => item.Day));
    }

    // Puts the same money into the index at the same closes.
    private Dictionary<DateOnly, Amounts> Compare(Track track, DateOnly start)
    {
        var result = new Dictionary<DateOnly, Amounts>();
        decimal? index = null, contributed = null, before = null;
        foreach (var row in track.Rows.Where(item => item.Day >= start))
        {
            decimal? level = _prices.At(MarketSymbol.Index, row.Day)?.CloseUsd;
            if (contributed is not null)
            {
                contributed += row.Flow;
                index = (index * level / before) + row.Flow;
            }
            else if (track.StartsEmpty && row == track.Rows[0]) { contributed = index = row.Flow; }
            else { contributed = index = row.Value; }

            before = level;
            result[row.Day] = new(row.Day, row.Value, level is null ? null : index, contributed);
        }

        return result;
    }

    // One unknown value makes the sum unknown. A portfolio that did not exist yet adds nothing.
    private static IEnumerable<Amounts> Add(List<Dictionary<DateOnly, Amounts>> portfolios, IEnumerable<DateOnly> days) =>
        days.Select(day => portfolios.Select(item => item.GetValueOrDefault(day)).OfType<Amounts>()
            .Aggregate(new Amounts(day, 0m, 0m, 0m), (sum, item) =>
                new(day, sum.Value + item.Value, sum.Index + item.Index, sum.Contributed + item.Contributed)));

    private static ValueSummary? Summarize(DateOnly from, Amounts last)
    {
        if (last is not { Value: { } value, Contributed: { } contributed }) { return null; }
        decimal gain = Round(value) - Round(contributed);
        return new(from, last.Day, Cents(value), Cents(contributed), Cents(gain), contributed > 0m ? Cents(gain / contributed * 100m) : null,
            Cents(last.Index), last.Index is { } index ? Cents(Round(value) - Round(index)) : null);
    }

    private OwnedNow Now(List<Close> closes, List<Track> tracks, bool several)
    {
        var last = closes.Count > 0 ? closes[^1] : null;
        var through = last?.AtUtc ?? _now;
        var lots = _ledgers.SelectMany(item => Lots(item, through)).GroupBy(item => item.Instrument.Id).Select(group =>
        {
            var instrument = group.First().Instrument;
            decimal quantity = group.Sum(item => item.Quantity), cost = group.Sum(item => item.Cost);
            var price = last is null || _unusual.Contains(instrument.Id) ? null : _prices.At(MarketSymbol.Of(instrument.Symbol), last.Day);
            return (Instrument: instrument, Quantity: quantity, Cost: cost, Price: price?.CloseUsd,
                Value: last is null ? null : Worth(instrument, quantity, last));
        }).ToList();
        bool known = _ledgers.Any(item => item.Cash is not null);
        decimal cash = tracks.Sum(item => item.Rows[^1].Cash);
        decimal? securities = lots.Aggregate((decimal?)0m, (sum, item) => sum + item.Value);
        // Cash below zero means that deposits are missing. It would make the other shares larger than they are.
        decimal? whole = securities + Math.Max(cash, 0m);
        string? Share(decimal? part) => part is { } value && whole > 0m ? Cents(value / whole.Value * 100m) : null;
        return new(last?.Day, Cents(securities + cash), known ? Cents(cash) : null, known && cash >= 0m ? Share(cash) : null,
            lots.OrderByDescending(item => item.Value ?? item.Cost).ThenBy(item => item.Instrument.Symbol, StringComparer.Ordinal)
                .Select(item => new OwnedAsset(item.Instrument.Symbol, item.Instrument.Name, LedgerDecimal.Format(item.Quantity),
                    item.Price is { } price ? LedgerDecimal.Format(price) : null, Cents(item.Value), Cents(item.Cost), Cents(item.Value - item.Cost),
                    item.Cost > 0m ? Cents((item.Value - item.Cost) / item.Cost * 100m) : null, Share(item.Value))).ToList(),
            several ? Shares(tracks, last, through) : []);
    }

    private List<PortfolioShare> Shares(List<Track> tracks, Close? last, DateTimeOffset through)
    {
        var portfolios = _ledgers.Select(ledger =>
        {
            decimal? cash = tracks.Find(item => item.Portfolio.Id == ledger.Portfolio.Id)?.Rows[^1].Cash;
            var lots = Lots(ledger, through).ToList();
            decimal? value = lots.Aggregate((decimal?)(cash ?? 0m), (sum, item) => sum + (last is null ? null : Worth(item.Instrument, item.Quantity, last)));
            return (ledger.Portfolio, Used: cash is not null || lots.Count > 0, Value: value);
        }).Where(item => item.Used).ToList();
        decimal? whole = portfolios.Aggregate((decimal?)0m, (sum, item) => sum + (item.Value is { } value ? Math.Max(value, 0m) : null));
        return portfolios.OrderByDescending(item => item.Value).ThenBy(item => item.Portfolio.Name, StringComparer.Ordinal)
            .Select(item => new PortfolioShare(item.Portfolio.Id, item.Portfolio.Name, Cents(item.Value),
                whole > 0m && item.Value >= 0m ? Cents(item.Value / whole * 100m) : null)).ToList();
    }

    // First in, first out, in USD only. The calculator also needs hryvnia rates, which change nothing here.
    private static IEnumerable<(Instrument Instrument, decimal Quantity, decimal Cost)> Lots(PortfolioLedger ledger, DateTimeOffset through)
    {
        foreach (var group in ledger.Trades.Where(item => item.ExecutedAtUtc <= through).GroupBy(item => item.InstrumentId))
        {
            var result = FifoRealizedGainCalculator.Calculate(
                group.Where(item => item.Side == TradeSide.Buy).Select(item => new PurchaseTaxLot(item.Id.ToString("D"), item.ExecutedAtUtc,
                    item.Quantity, item.UnitPriceUsd, item.FeeUsd, 1m, item.FifoOrderId.ToString("D"))),
                group.Where(item => item.Side == TradeSide.Sell).Select(item => new SaleTaxTransaction(item.Id.ToString("D"), item.ExecutedAtUtc,
                    item.Quantity, item.UnitPriceUsd, item.FeeUsd, 1m, item.FifoOrderId.ToString("D"))),
                ledger.Splits.Where(item => item.InstrumentId == group.Key && item.EffectiveAtUtc <= through).Select(item =>
                    new StockSplitEvent(item.Id.ToString("D"), item.EffectiveAtUtc, item.Numerator, item.Denominator, item.FifoOrderId.ToString("D"))));
            if (result.OpenLots.Count > 0)
            {
                yield return (group.First().Instrument, result.OpenLots.Sum(item => item.Quantity),
                    result.OpenLots.Sum(item => item.PurchaseCostUsd + item.PurchaseFeeUsd));
            }
        }
    }

    private decimal? Worth(Instrument instrument, decimal quantity, Close close)
    {
        if (!_unusual.Contains(instrument.Id) && _prices.At(MarketSymbol.Of(instrument.Symbol), close.Day) is { } price)
        {
            if (MarketPrices.IsOld(price, close.Day)) { _old[(instrument.Symbol, close.Day)] = price.Day; }
            // The source counts old prices in today's units, so the quantity must be in today's units too.
            return Later(instrument.Id, close.AtUtc, quantity) * price.CloseUsd;
        }

        if (!_unusual.Contains(instrument.Id)) { _missing.Add((instrument.Symbol, close.Day)); }
        return null;
    }

    private decimal Later(Guid instrumentId, DateTimeOffset at, decimal quantity) => (_splits.GetValueOrDefault(instrumentId) ?? [])
        .Where(item => item.EffectiveAtUtc > at).Aggregate(quantity, (sum, item) => sum * item.Numerator / item.Denominator);

    // A split of 2 to 1 or more that is missing here, or a symbol that means another asset there.
    // A price can also fall a lot on a single day, so the trade must be far from the closes before and after it.
    private bool IsFarFromPrice(InvestmentTransaction trade)
    {
        string symbol = MarketSymbol.Of(trade.Instrument.Symbol);
        var day = MarketPrices.DayOf(trade.ExecutedAtUtc);
        var closes = new[] { _prices.At(symbol, day.AddDays(-1)), _prices.At(symbol, day) }.OfType<MarketClose>().ToList();
        return closes.Count > 0 && closes.TrueForAll(item =>
            Later(trade.InstrumentId, trade.ExecutedAtUtc, item.CloseUsd) / trade.UnitPriceUsd is < 0.6m or > 1.67m);
    }

    private static Dictionary<Guid, Instrument> Instruments(IEnumerable<InvestmentTransaction> trades) =>
        trades.Select(item => item.Instrument).DistinctBy(item => item.Id).ToDictionary(item => item.Id);

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Cents(decimal value) => LedgerDecimal.Format(Round(value));

    private static string? Cents(decimal? value) => value is { } known ? Cents(known) : null;

    private sealed record Close(DateOnly Day, DateTimeOffset AtUtc);

    /// <param name="Flow">Deposits less withdrawals since the previous close.</param>
    private sealed record Row(DateOnly Day, decimal? Value, decimal Cash, decimal Flow);

    /// <param name="StartsEmpty">Everything since the first deposit is known.</param>
    private sealed record Track(Portfolio Portfolio, bool StartsEmpty, IReadOnlyList<Row> Rows, Dictionary<DateOnly, Row> Days)
    {
        /// <summary>The result needs the value at its start, or a start without any money. A later portfolio joins later.</summary>
        public bool CanStart(DateOnly day) => !Days.TryGetValue(day, out var row) || row.Value is not null || (StartsEmpty && row == Rows[0]);
    }

    private sealed record Amounts(DateOnly Day, decimal? Value, decimal? Index, decimal? Contributed);
}
