using System.Globalization;

using ZiApp.Application.Ledger;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Application.Portfolios;

public sealed record DividendAssetName(string Symbol, string Name);

/// <param name="ReceivedUsd">What the account received, after the withheld tax.</param>
/// <param name="WithheldUsd">The withheld tax less tax that was paid back.</param>
/// <param name="BeforeTaxUah">Every payment at the NBU rate of its day. Null while one of these rates is missing.</param>
public sealed record DividendTotal(string ReceivedUsd, string WithheldUsd, string BeforeTaxUsd, string? BeforeTaxUah);

public sealed record DividendYear(int Year, string ReceivedUsd, string WithheldUsd, string BeforeTaxUsd, string? BeforeTaxUah);

/// <param name="Symbol">Null for dividends entered by hand without an asset.</param>
public sealed record DividendAsset(string? Symbol, string? Name, string ReceivedUsd, string WithheldUsd, string BeforeTaxUsd,
    string? BeforeTaxUah);

/// <param name="ReceivedUsd">Negative when the broker cancelled the dividend.</param>
/// <param name="WithheldUsd">Negative when tax was paid back.</param>
/// <param name="RateToUah">The NBU rate of this day. Null while ZiApp does not have it.</param>
public sealed record DividendPayment(DateOnly Date, string? Symbol, string ReceivedUsd, string WithheldUsd, string BeforeTaxUsd,
    string? RateToUah, string? BeforeTaxUah);

/// <summary>What the account received in one month, quarter or year of the chart.</summary>
public sealed record DividendBar(DateOnly From, DateOnly To, string ReceivedUsd);

/// <param name="KnownFrom">Dividends up to this day may be missing. Null when the cash statement opens with nothing.</param>
/// <param name="KnownThrough">Dividends after this day may be missing. Null when none are confirmed.</param>
/// <param name="Periods">Every calendar year, quarter and month with dividends, newest first. The newest year is the first one.</param>
/// <param name="Years">Newest first.</param>
/// <param name="Assets">The largest amount before tax first.</param>
/// <param name="Payments">Newest first.</param>
/// <param name="Bars">Oldest first, also without dividends. Empty when there would be only one.</param>
public sealed record DividendOverview(DateOnly? KnownFrom, DateOnly? KnownThrough, IReadOnlyList<DayPeriod> Periods, DividendTotal Total,
    IReadOnlyList<DividendYear> Years, IReadOnlyList<DividendAsset> Assets, IReadOnlyList<DividendPayment> Payments,
    IReadOnlyList<DividendBar> Bars)
{
    private const int MaximumBars = 24;

    /// <param name="period">Limits all amounts. <see cref="Periods"/> and the known days stay the same.</param>
    public static DividendOverview From(PortfolioCashStatement? cash, IReadOnlyDictionary<Guid, DividendAssetName> names,
        IReadOnlyDictionary<DateOnly, decimal> rates, DayPeriod? period = null)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(rates);
        var all = Of(cash).Select(item => (Item: item, Day: Day(item)))
            .OrderByDescending(row => row.Day).ThenByDescending(row => row.Item.EffectiveAtUtc).ThenByDescending(row => row.Item.Line)
            .Select(row => new Payment(row.Day, row.Item.InstrumentId is { } id ? names[id] : null, row.Item.AmountUsd, row.Item.DeductedUsd,
                rates.TryGetValue(row.Day, out decimal rate) ? rate : null)).ToList();
        var shown = period is null ? all : all.Where(item => period.Contains(item.Day)).ToList();
        var total = Amounts.Sum(shown);
        return new(cash is { OpeningUsd: not 0m } ? UtcDay(cash.OpeningAtUtc) : null,
            cash?.DividendsConfirmedThroughUtc is { } through ? UtcDay(through) : null,
            DayPeriod.Around(all.Select(item => item.Day)).ToList(),
            new(Text(total.Received), Text(total.Withheld), Text(total.BeforeTax), Text(total.Uah)),
            shown.GroupBy(item => item.Day.Year).Select(group => (Year: group.Key, Sum: Amounts.Sum(group)))
                .Select(item => new DividendYear(item.Year, Text(item.Sum.Received), Text(item.Sum.Withheld), Text(item.Sum.BeforeTax), Text(item.Sum.Uah))).ToList(),
            shown.GroupBy(item => item.Asset).Select(group => (Asset: group.Key, Sum: Amounts.Sum(group)))
                .OrderByDescending(item => item.Sum.BeforeTax).ThenBy(item => item.Asset?.Symbol, StringComparer.Ordinal)
                .Select(item => new DividendAsset(item.Asset?.Symbol, item.Asset?.Name, Text(item.Sum.Received), Text(item.Sum.Withheld),
                    Text(item.Sum.BeforeTax), Text(item.Sum.Uah))).ToList(),
            shown.Select(item => new DividendPayment(item.Day, item.Asset?.Symbol, Text(item.Received), Text(item.Withheld), Text(item.BeforeTax),
                Text(item.Rate), Text(item.Uah))).ToList(), Chart(shown, period));
    }

    private static List<DividendBar> Chart(List<Payment> shown, DayPeriod? period)
    {
        static int Months(DateOnly from, DateOnly to) => ((to.Year - from.Year) * 12) + to.Month - from.Month + 1;

        if (shown.Count == 0) { return []; }
        // A long period can begin years before the first dividend.
        var (from, to) = period is not null && Months(period.From, period.To) <= MaximumBars ? (period.From, period.To) : (shown[^1].Day, shown[0].Day);
        int size = Months(from, to) switch { <= MaximumBars => 1, <= MaximumBars * 3 => 3, _ => 12 };
        var sums = shown.GroupBy(item => DayPeriod.Of(item.Day, size)).ToDictionary(group => group.Key, group => group.Sum(item => item.Received));
        var bars = new List<DividendBar>();
        for (var next = DayPeriod.Of(from, size); next.From <= to; next = DayPeriod.Of(next.To.AddDays(1), size))
        {
            bars.Add(new(next.From, next.To, Text(sums.GetValueOrDefault(next))));
        }

        return bars.Count > 1 ? bars : [];
    }

    /// <summary>The days whose NBU rates the dividends need.</summary>
    public static IReadOnlyList<DateOnly> RateDays(PortfolioCashStatement? cash) => Of(cash).Where(NeedsRate).Select(Day).ToList();

    private static IEnumerable<PortfolioCashMovement> Of(PortfolioCashStatement? cash) =>
        (cash?.Movements ?? []).Where(item => item.Kind == CashMovementKind.NetDividend);

    // A tax refund has nothing before tax, so it is zero at any rate.
    private static bool NeedsRate(PortfolioCashMovement item) => item.AmountUsd + item.DeductedUsd != 0m;

    // The broker's calendar date, the same rule as for the rate of a trade.
    private static DateOnly Day(PortfolioCashMovement item) =>
        DateOnly.FromDateTime(DateTimeOffset.Parse(item.EffectiveAtOriginal, CultureInfo.InvariantCulture, DateTimeStyles.None).DateTime);

    private static DateOnly UtcDay(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);

    private static string Text(decimal value) => LedgerDecimal.Format(value);

    private static string? Text(decimal? value) => value is { } known ? LedgerDecimal.Format(known) : null;

    private sealed record Payment(DateOnly Day, DividendAssetName? Asset, decimal Received, decimal Withheld, decimal? Rate)
    {
        public decimal BeforeTax => Received + Withheld;
        public decimal? Uah => BeforeTax == 0m ? 0m : BeforeTax * Rate;
    }

    private readonly record struct Amounts(decimal Received, decimal Withheld, decimal? Uah)
    {
        public decimal BeforeTax => Received + Withheld;

        // One missing rate makes the whole hryvnia sum unknown instead of too small.
        public static Amounts Sum(IEnumerable<Payment> payments) => payments.Aggregate(new Amounts(0m, 0m, 0m),
            (sum, item) => new(sum.Received + item.Received, sum.Withheld + item.Withheld, sum.Uah + item.Uah));
    }
}
