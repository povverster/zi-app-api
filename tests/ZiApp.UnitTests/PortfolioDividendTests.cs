using ZiApp.Application.Portfolios;
using ZiApp.Domain.Portfolios;

namespace ZiApp.UnitTests;

public sealed class PortfolioDividendTests
{
    private static readonly Guid Fund = Guid.CreateVersion7(), Stock = Guid.CreateVersion7();
    private static readonly Dictionary<Guid, DividendAssetName> Names = new()
    {
        [Fund] = new("FUND", "Invented fund"), [Stock] = new("STCK", "Invented stock"),
    };

    // Invented figures, not in the order of their dates.
    private static readonly PortfolioCashStatement TwoYears = Cash(0m,
        (CashMovementKind.NetDividend, 8.5m, 1.5m, "2025-06-02T10:00:00Z", Fund),
        (CashMovementKind.NetDividend, 20m, 0m, "2024-03-01T10:00:00Z", Stock),
        (CashMovementKind.Deposit, 1000m, 2m, "2025-06-02T10:00:00Z", null),
        (CashMovementKind.Fee, 3m, 0m, "2025-06-02T10:00:00Z", null),
        (CashMovementKind.NetDividend, 4.25m, 0.75m, "2024-12-31T23:59:59Z", Fund),
        (CashMovementKind.NetDividend, 1m, 0m, "2025-01-01T00:00:00Z", null));
    private static readonly Dictionary<DateOnly, decimal> Rates = new()
    {
        [new(2025, 6, 2)] = 41.5001m, [new(2025, 1, 1)] = 42m, [new(2024, 12, 31)] = 42.5m, [new(2024, 3, 1)] = 38m,
    };

    [Fact]
    public void DividendsAreTotalledByYearAndByAsset()
    {
        var result = DividendOverview.From(TwoYears, Names, Rates);

        // 10 × 41.5001 + 1 × 42 in 2025, and 5 × 42.5 + 20 × 38 in 2024. Nothing is rounded.
        Assert.Equal(new DividendTotal("33.75", "2.25", "36", "1429.501"), result.Total);
        Assert.Equal([new(2025, "9.5", "1.5", "11", "457.001"), new(2024, "24.25", "0.75", "25", "972.5")], result.Years);
        Assert.Equal([new("STCK", "Invented stock", "20", "0", "20", "760"), new("FUND", "Invented fund", "12.75", "2.25", "15", "627.501"),
            new(null, null, "1", "0", "1", "42")], result.Assets);
        Assert.Equal(
        [
            new(new(2025, 6, 2), "FUND", "8.5", "1.5", "10", "41.5001", "415.001"), new(new(2025, 1, 1), null, "1", "0", "1", "42", "42"),
            new(new(2024, 12, 31), "FUND", "4.25", "0.75", "5", "42.5", "212.5"), new(new(2024, 3, 1), "STCK", "20", "0", "20", "38", "760"),
        ], result.Payments);
    }

    [Fact]
    public void APeriodLimitsTheAmountsAndKeepsTheListOfPeriods()
    {
        // Both days of the period count.
        var result = DividendOverview.From(TwoYears, Names, Rates, new(new(2024, 3, 1), new(2024, 12, 31)));
        Assert.Equal(new DividendTotal("24.25", "0.75", "25", "972.5"), result.Total);
        Assert.Equal(2024, Assert.Single(result.Years).Year);
        Assert.Equal(["STCK", "FUND"], result.Assets.Select(item => item.Symbol));
        Assert.Equal(["212.5", "760"], result.Payments.Select(item => item.BeforeTaxUah));

        var overNewYear = DividendOverview.From(TwoYears, Names, Rates, new(new(2024, 12, 31), new(2025, 1, 1)));
        Assert.Equal(("6", 2, 2), (overNewYear.Total.BeforeTaxUsd, overNewYear.Years.Count, overNewYear.Payments.Count));

        var none = DividendOverview.From(TwoYears, Names, Rates, new(new(2024, 3, 2), new(2024, 12, 30)));
        Assert.Equal(new DividendTotal("0", "0", "0", "0"), none.Total);
        Assert.Empty(none.Years);
        Assert.Empty(none.Payments);
        Assert.Equal(new DateOnly(2025, 7, 1), none.KnownThrough);

        // The years, quarters and months with dividends, the longer ones first.
        DayPeriod[] periods =
        [
            new(new(2025, 1, 1), new(2025, 12, 31)), new(new(2025, 4, 1), new(2025, 6, 30)), new(new(2025, 6, 1), new(2025, 6, 30)),
            new(new(2025, 1, 1), new(2025, 3, 31)), new(new(2025, 1, 1), new(2025, 1, 31)),
            new(new(2024, 1, 1), new(2024, 12, 31)), new(new(2024, 10, 1), new(2024, 12, 31)), new(new(2024, 12, 1), new(2024, 12, 31)),
            new(new(2024, 1, 1), new(2024, 3, 31)), new(new(2024, 3, 1), new(2024, 3, 31)),
        ];
        Assert.Equal(periods, result.Periods);
        Assert.Equal(periods, none.Periods);
    }

    [Fact]
    public void TheChartHasABarForEveryMonthQuarterOrYear()
    {
        // From March 2024 to June 2025, also the months without dividends.
        var months = DividendOverview.From(TwoYears, Names, Rates).Bars;
        Assert.Equal(16, months.Count);
        Assert.Equal([new(new(2024, 3, 1), new(2024, 3, 31), "20"), new(new(2024, 4, 1), new(2024, 4, 30), "0")], months.Take(2));
        Assert.Equal(new DividendBar(new(2025, 6, 1), new(2025, 6, 30), "8.5"), months[^1]);
        Assert.Equal(33.75m, months.Sum(item => decimal.Parse(item.ReceivedUsd, System.Globalization.CultureInfo.InvariantCulture)));

        var year = DividendOverview.From(TwoYears, Names, Rates, new(new(2024, 1, 1), new(2024, 12, 31))).Bars;
        Assert.Equal((12, "0", "4.25"), (year.Count, year[0].ReceivedUsd, year[^1].ReceivedUsd));
        // A single bar says nothing.
        Assert.Empty(DividendOverview.From(TwoYears, Names, Rates, new(new(2024, 3, 1), new(2024, 3, 31))).Bars);
        Assert.Empty(DividendOverview.From(TwoYears, Names, Rates, new(new(2024, 4, 1), new(2024, 9, 30))).Bars);

        var longer = Cash(0m, (CashMovementKind.NetDividend, 1m, 0m, "2023-02-01T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, 2m, 0m, "2025-02-01T10:00:00Z", Fund));
        var quarters = DividendOverview.From(longer, Names, Rates, new(new(2000, 1, 1), new(2025, 12, 31))).Bars;
        Assert.Equal((9, new DateOnly(2023, 1, 1), new DateOnly(2025, 3, 31)), (quarters.Count, quarters[0].From, quarters[^1].To));
        longer = Cash(0m, (CashMovementKind.NetDividend, 1m, 0m, "2018-02-01T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, 2m, 0m, "2025-02-01T10:00:00Z", Fund));
        Assert.Equal(["1", "0", "0", "0", "0", "0", "0", "2"], DividendOverview.From(longer, Names, Rates).Bars.Select(item => item.ReceivedUsd));
    }

    [Fact]
    public void AMissingRateLeavesTheSumsThatNeedItUnknown()
    {
        var rates = new Dictionary<DateOnly, decimal>(Rates);
        rates.Remove(new(2024, 3, 1));
        var result = DividendOverview.From(TwoYears, Names, rates);
        Assert.Equal(("36", null), (result.Total.BeforeTaxUsd, result.Total.BeforeTaxUah));
        Assert.Equal(["457.001", null], result.Years.Select(item => item.BeforeTaxUah));
        Assert.Equal([null, "627.501", "42"], result.Assets.Select(item => item.BeforeTaxUah));
        Assert.Equal((null, null), (result.Payments[3].RateToUah, result.Payments[3].BeforeTaxUah));
    }

    [Fact]
    public void TheDayIsTheCalendarDateOfTheBroker()
    {
        // It is already 2025 in UTC.
        var cash = Cash(0m, (CashMovementKind.NetDividend, 2m, 0m, "2024-12-31T20:00:00-05:00", Fund));
        Assert.Equal([new(2024, 12, 31)], DividendOverview.RateDays(cash));
        var payment = Assert.Single(DividendOverview.From(cash, Names, Rates, new(new(2024, 12, 1), new(2024, 12, 31))).Payments);
        Assert.Equal((new DateOnly(2024, 12, 31), "42.5", "85"), (payment.Date, payment.RateToUah, payment.BeforeTaxUah));
    }

    [Fact]
    public void ACancelledDividendAndATaxRefundLowerTheTotals()
    {
        var cash = Cash(0m,
            (CashMovementKind.NetDividend, 8.5m, 1.5m, "2025-06-02T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, -8.5m, -1.5m, "2025-06-03T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, 9m, 1m, "2025-06-04T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, 0.4m, -0.4m, "2025-06-05T10:00:00Z", Fund));
        var rates = new Dictionary<DateOnly, decimal> { [new(2025, 6, 2)] = 40m, [new(2025, 6, 3)] = 41m, [new(2025, 6, 4)] = 42m };
        var result = DividendOverview.From(cash, Names, rates);

        // 400 - 410 + 420. The refund has nothing before tax, so it needs no rate.
        Assert.Equal(new DividendTotal("9.4", "0.6", "10", "410"), result.Total);
        Assert.Equal(new DividendYear(2025, "9.4", "0.6", "10", "410"), Assert.Single(result.Years));
        Assert.Equal(new DividendPayment(new(2025, 6, 3), "FUND", "-8.5", "-1.5", "-10", "41", "-410"), result.Payments[2]);
        Assert.Equal(new DividendPayment(new(2025, 6, 5), "FUND", "0.4", "-0.4", "0", null, "0"), result.Payments[0]);
        Assert.Equal(3, DividendOverview.RateDays(cash).Count);
    }

    [Fact]
    public void TheKnownDaysComeFromTheCashStatement()
    {
        var none = DividendOverview.From(null, Names, Rates);
        Assert.Equal((null, null, new DividendTotal("0", "0", "0", "0")), (none.KnownFrom, none.KnownThrough, none.Total));
        Assert.Empty(none.Periods);
        Assert.Empty(none.Years);
        Assert.Empty(none.Assets);
        Assert.Empty(none.Payments);
        // An account that opens with nothing has no earlier dividends.
        var empty = DividendOverview.From(Cash(0m), Names, Rates);
        Assert.Equal((null, new DateOnly(2025, 7, 1)), (empty.KnownFrom, empty.KnownThrough));
        Assert.Equal(new DateOnly(2023, 12, 1), DividendOverview.From(Cash(5m), Names, Rates).KnownFrom);
    }

    private static PortfolioCashStatement Cash(decimal opening,
        params (CashMovementKind Kind, decimal Usd, decimal Deducted, string At, Guid? Asset)[] movements)
    {
        var statement = new PortfolioCashStatement
        {
            PortfolioId = Guid.CreateVersion7(), Revision = 1, OpeningAtUtc = Instant("2023-12-01T00:00:00Z"), OpeningUsd = opening,
            FlowsConfirmedThroughUtc = Instant("2025-08-01T00:00:00Z"), DividendsConfirmedThroughUtc = Instant("2025-07-01T00:00:00Z"),
        };
        foreach (var (kind, usd, deducted, at, asset) in movements)
        {
            statement.Movements.Add(new()
            {
                StatementId = statement.Id, Line = statement.Movements.Count + 1, Kind = kind, AmountUsd = usd, DeductedUsd = deducted,
                EffectiveAtOriginal = at, EffectiveAtUtc = Instant(at), InstrumentId = asset,
            });
        }

        return statement;
    }

    private static DateTimeOffset Instant(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
