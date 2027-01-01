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

    [Fact]
    public void DividendsAreTotalledByYearAndByAsset()
    {
        // Invented figures, not in the order of their dates.
        var cash = Cash(0m,
            (CashMovementKind.NetDividend, 8.5m, 1.5m, "2025-06-02T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, 20m, 0m, "2024-03-01T10:00:00Z", Stock),
            (CashMovementKind.Deposit, 1000m, 2m, "2025-06-02T10:00:00Z", null),
            (CashMovementKind.Fee, 3m, 0m, "2025-06-02T10:00:00Z", null),
            (CashMovementKind.NetDividend, 4.25m, 0.75m, "2024-12-31T23:59:59Z", Fund),
            // 2024 in New York, but already 2025 in UTC.
            (CashMovementKind.NetDividend, 1m, 0m, "2025-01-01T00:00:00Z", null));
        var result = DividendOverview.From(cash, Names);

        Assert.Equal(new DividendTotal("33.75", "2.25"), result.Total);
        Assert.Equal([new(2025, "9.5", "1.5"), new(2024, "24.25", "0.75")], result.Years);
        Assert.Equal([new("STCK", "Invented stock", "20", "0"), new("FUND", "Invented fund", "12.75", "2.25"), new(null, null, "1", "0")], result.Assets);
        Assert.Equal(
        [
            new(new(2025, 6, 2), "FUND", "8.5", "1.5"), new(new(2025, 1, 1), null, "1", "0"),
            new(new(2024, 12, 31), "FUND", "4.25", "0.75"), new(new(2024, 3, 1), "STCK", "20", "0"),
        ], result.Payments);
    }

    [Fact]
    public void ACancelledDividendAndATaxRefundLowerTheTotals()
    {
        var result = DividendOverview.From(Cash(0m,
            (CashMovementKind.NetDividend, 8.5m, 1.5m, "2025-06-02T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, -8.5m, -1.5m, "2025-06-03T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, 9m, 1m, "2025-06-04T10:00:00Z", Fund),
            (CashMovementKind.NetDividend, 0.4m, -0.4m, "2025-06-05T10:00:00Z", Fund)), Names);

        Assert.Equal(new DividendTotal("9.4", "0.6"), result.Total);
        Assert.Equal(new DividendYear(2025, "9.4", "0.6"), Assert.Single(result.Years));
        Assert.Equal(new DividendPayment(new(2025, 6, 3), "FUND", "-8.5", "-1.5"), result.Payments[2]);
    }

    [Fact]
    public void TheKnownDaysComeFromTheCashStatement()
    {
        var none = DividendOverview.From(null, Names);
        Assert.Equal((null, null, new DividendTotal("0", "0")), (none.KnownFrom, none.KnownThrough, none.Total));
        Assert.Empty(none.Years);
        Assert.Empty(none.Assets);
        Assert.Empty(none.Payments);
        // An account that opens with nothing has no earlier dividends.
        var empty = DividendOverview.From(Cash(0m), Names);
        Assert.Equal((null, new DateOnly(2025, 7, 1)), (empty.KnownFrom, empty.KnownThrough));
        Assert.Equal(new DateOnly(2023, 12, 1), DividendOverview.From(Cash(5m), Names).KnownFrom);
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
