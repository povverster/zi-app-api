using ZiApp.Application.Portfolios;
using ZiApp.Domain.Portfolios;

namespace ZiApp.UnitTests;

public sealed class PortfolioBalanceTests
{
    private static readonly Guid Portfolio = Guid.CreateVersion7();

    // Invented figures. The index grows by 10% between each two records.
    private static readonly PortfolioBalance[] Records =
    [
        Record(2025, 1, 1, 1000m, 5000m), Record(2025, 2, 1, 1600m, 5500m), Record(2025, 3, 3, 1900m, 6050m),
    ];

    [Fact]
    public void TheSameDepositsAreInvestedInTheIndex()
    {
        var cash = Cash(0m, (CashMovementKind.Deposit, 700m, "2025-01-01T20:00:00Z"), (CashMovementKind.Deposit, 550m, "2025-02-01T23:59:59Z"),
            (CashMovementKind.NetDividend, 9m, "2025-02-05T12:00:00Z"), (CashMovementKind.Fee, 1m, "2025-02-05T12:00:00Z"),
            (CashMovementKind.Deposit, 115.5m, "2025-02-16T12:00:00Z"), (CashMovementKind.Deposit, 80m, "2025-03-04T00:00:00Z"));
        var result = BalanceComparison.From(Records, cash);

        Assert.Equal(
        [
            // The first balance already has the deposit of its day.
            new(new(2025, 1, 1), "1000", "5000", "0", "1000", "0"),
            // 1000 grows by 10%, and the deposit of the day is added.
            new(new(2025, 2, 1), "1600", "5500", "550", "1650", "-50"),
            // 1650 grows by 10%. The deposit arrives halfway, at an estimated level of 5775, and buys 0.02 of the index.
            new(new(2025, 3, 3), "1900", "6050", "115.5", "1936", "-36"),
        ], result.Records);
        Assert.Equal(new(new(2025, 1, 1), new(2025, 3, 3), "1000", "665.5", "1665.5", "1900", "234.5", "14.08", "1936", "270.5", "16.24", "-36", "21"), result.Summary);
    }

    [Fact]
    public void APeriodStartsAgainWithItsOwnFirstBalance()
    {
        var cash = Cash(0m, (CashMovementKind.Deposit, 550m, "2025-02-01T12:00:00Z"), (CashMovementKind.Deposit, 115.5m, "2025-02-16T12:00:00Z"));
        var result = BalanceComparison.From(Records, cash, new(new(2025, 2, 1), new(2025, 2, 28)));

        // 1600 grows by 10%, and the later deposit grows from 5775 to 6050. The deposit of the first day is in the balance.
        Assert.Equal(new(new(2025, 2, 1), new(2025, 3, 3), "1600", "115.5", "1715.5", "1900", "184.5", "10.75", "1881", "165.5", "9.65", "19", "10"), result.Summary);
        // The list still follows the money from the first record.
        Assert.Equal(["1000", "1650", "1936"], result.Records.Select(item => item.IndexBalanceUsd));
        Assert.Equal(
        [
            new(new(2025, 1, 1), new(2025, 12, 31)), new(new(2025, 1, 1), new(2025, 3, 31)),
            new(new(2025, 2, 1), new(2025, 2, 28)), new(new(2025, 1, 1), new(2025, 1, 31)),
        ], result.Periods);
    }

    [Theory]
    // The nearest records, also a little outside the period.
    [InlineData("2026-01-01", "2026-12-31", "2026-01-01", "2027-01-02")]
    [InlineData("2026-10-01", "2026-12-31", "2026-10-05", "2027-01-02")]
    [InlineData("2026-11-01", "2026-11-30", "2026-10-31", "2026-12-02")]
    // The next period continues from the same record.
    [InlineData("2026-12-01", "2026-12-31", "2026-12-02", "2027-01-02")]
    // Two records are equally near, so the period does not become shorter.
    [InlineData("2026-12-22", "2026-12-31", "2026-12-20", "2027-01-02")]
    [InlineData("2026-12-01", "2026-12-22", "2026-12-02", "2026-12-24")]
    // One record is not a result, and a record far from the period is not its balance.
    [InlineData("2027-01-01", "2027-12-31", null, null)]
    [InlineData("2026-04-01", "2026-06-30", null, null)]
    [InlineData("2025-01-01", "2025-12-31", null, null)]
    [InlineData("2026-12-24", "2026-12-24", null, null)]
    public void APeriodUsesTheRecordsNearestToItsEnds(string from, string to, string? first, string? last)
    {
        static DateOnly Date(string text) => DateOnly.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var records = "2026-01-01 2026-10-05 2026-10-31 2026-12-02 2026-12-20 2026-12-24 2027-01-02".Split(' ')
            .Select(text => new PortfolioBalance { PortfolioId = Portfolio, Date = Date(text), BalanceUsd = 1m, IndexLevel = 5000m }).ToList();
        var summary = BalanceComparison.From(records, null, new(Date(from), Date(to))).Summary;
        Assert.Equal((first, last), (summary?.From.ToString("O", null), summary?.To.ToString("O", null)));
    }

    [Fact]
    public void AWithdrawalLeavesBothSides()
    {
        var result = BalanceComparison.From(Records[..2], Cash(0m, (CashMovementKind.Withdrawal, 300m, "2025-02-01T10:00:00Z")));
        Assert.Equal(("-300", "800", "800"), (result.Records[1].DepositsUsd, result.Records[1].IndexBalanceUsd, result.Records[1].DifferenceUsd));
        Assert.Equal(("700", "900", "128.57"), (result.Summary!.ContributedUsd, result.Summary.GainUsd, result.Summary.GainPercent));
    }

    [Fact]
    public void AComparisonNeedsTwoRecordsAndAPositiveContribution()
    {
        Assert.Empty(BalanceComparison.From([], null).Records);
        var single = BalanceComparison.From(Records[..1], null);
        Assert.Equal("1000", Assert.Single(single.Records).IndexBalanceUsd);
        Assert.Null(single.Summary);

        var empty = BalanceComparison.From([Record(2025, 1, 1, 0m, 5000m), Record(2025, 2, 1, 10m, 5500m)], null).Summary!;
        Assert.Equal(("0", "10", null, null), (empty.ContributedUsd, empty.GainUsd, empty.GainPercent, empty.IndexGainPercent));
    }

    [Fact]
    public void TheDaysWithKnownDepositsComeFromTheCashStatement()
    {
        var none = BalanceComparison.From(Records, null);
        Assert.Equal((null, null), (none.DepositsKnownFrom, none.DepositsKnownThrough));
        // An account that opens with nothing has no earlier deposits.
        var empty = BalanceComparison.From(Records, Cash(0m));
        Assert.Equal((null, new DateOnly(2025, 2, 20)), (empty.DepositsKnownFrom, empty.DepositsKnownThrough));
        Assert.Equal(new DateOnly(2024, 12, 1), BalanceComparison.From(Records, Cash(5m)).DepositsKnownFrom);
    }

    [Theory]
    [InlineData("2025-02-01", "0", "500", true)]
    [InlineData("2025-02-01", "1000000000000", "1000000", true)]
    [InlineData("2025-02-01", "1234.56", "5500.1234", true)]
    [InlineData("2025-02-01", "1234.567", "5500", false)]
    [InlineData("2025-02-01", "1000000000000.01", "5500", false)]
    [InlineData("2025-02-01", "-1", "5500", false)]
    [InlineData("2025-02-01", "1,5", "5500", false)]
    [InlineData("2025-02-01", null, "5500", false)]
    [InlineData("2025-02-01", "1", "499.99", false)]
    [InlineData("2025-02-01", "1", "1000001", false)]
    [InlineData("2025-02-01", "1", "5500.12345", false)]
    // It can already be the next day far in the east.
    [InlineData("2025-02-11", "1", "5500", true)]
    [InlineData("2025-02-12", "1", "5500", false)]
    [InlineData("0202-02-01", "1", "5500", false)]
    public void ARecordIsChecked(string date, string? balance, string level, bool valid)
    {
        var now = new DateTimeOffset(2025, 2, 10, 12, 0, 0, TimeSpan.Zero);
        var record = BalanceBuilder.Build(Portfolio, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), balance, level, now);
        Assert.Equal(valid, record is not null);
    }

    private static PortfolioBalance Record(int year, int month, int day, decimal balance, decimal level) =>
        new() { PortfolioId = Portfolio, Date = new(year, month, day), BalanceUsd = balance, IndexLevel = level };

    private static PortfolioCashStatement Cash(decimal opening, params (CashMovementKind Kind, decimal Usd, string At)[] movements)
    {
        var statement = new PortfolioCashStatement
        {
            PortfolioId = Portfolio, Revision = 1, OpeningUsd = opening,
            OpeningAtUtc = new(2024, 12, 1, 0, 0, 0, TimeSpan.Zero),
            FlowsConfirmedThroughUtc = new(2025, 2, 20, 14, 30, 0, TimeSpan.Zero),
        };
        statement.Movements.AddRange(movements.Select((item, index) => new PortfolioCashMovement
        {
            StatementId = statement.Id, Line = index + 1, Kind = item.Kind, AmountUsd = item.Usd, EffectiveAtOriginal = item.At,
            EffectiveAtUtc = DateTimeOffset.Parse(item.At, System.Globalization.CultureInfo.InvariantCulture),
        }));
        return statement;
    }
}