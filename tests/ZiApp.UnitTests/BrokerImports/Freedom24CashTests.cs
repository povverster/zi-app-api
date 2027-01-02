using System.Globalization;

using ZiApp.Application.BrokerImports;
using ZiApp.Domain.Portfolios;

namespace ZiApp.UnitTests.BrokerImports;

public sealed class Freedom24CashTests
{
    private const string Dividend = "Dividends on security (Example Fund (DEMO.US)), record date 2025-07-01. Per security 0.5 USD. ";
    private const string Tax = "Corporate action tax on security ( DEMO.US ), record date 2025-07-01 . Tax rate 15 ";
    private static readonly DateTime Summer = new(2025, 7, 15, 10, 0, 0);

    [Fact]
    public void ACardFeeIsTakenFromItsOwnDeposit()
    {
        var export = Read(
            TestWorkbook.Cash("9", Summer.AddHours(5), "Other fees", -3m, "Something else 100"),
            TestWorkbook.Cash("8", Summer.AddHours(2), "Other fees", -2m, Fee("100", "2")),
            TestWorkbook.Cash("7", Summer.AddHours(1), "Card payment", 2m),
            TestWorkbook.Cash("6", Summer, "Card payment", 100m, "Deposit with a bank card"),
            TestWorkbook.Cash("5", Summer.AddDays(-3), "Card payment", 100m));

        Assert.Equal(
        [
            new(CashMovementKind.Deposit, null, Utc("2025-07-12T10:00:00Z"), 100m, 0m, "5"),
            new(CashMovementKind.Deposit, null, Utc("2025-07-15T10:00:00Z"), 98m, 2m, "6 8"),
            new(CashMovementKind.Deposit, null, Utc("2025-07-15T11:00:00Z"), 2m, 0m, "7"),
            // A fee without a deposit is still money that left the account.
            new(CashMovementKind.Fee, null, Utc("2025-07-15T15:00:00Z"), 3m, 0m, "9"),
        ], export.Movements);
        Assert.Equal(Utc("2025-07-15T15:00:00Z"), export.LastOperationAtUtc);
    }

    [Theory]
    [InlineData("1", "0.02", "2%")]
    [InlineData("10", "1.25", "12.5%")]
    public void APercentageIsNotTakenForTheAmount(string amount, string fee, string percentage)
    {
        var export = Read(
            TestWorkbook.Cash("1", Summer, "Card payment", decimal.Parse(amount, CultureInfo.InvariantCulture)),
            TestWorkbook.Cash("2", Summer, "Other fees", -decimal.Parse(fee, CultureInfo.InvariantCulture),
                $"Date 2025-07-15, amount for calculating the commission {amount}. Commission is {fee} ({percentage})"));

        Assert.Equal("1 2", Assert.Single(export.Movements).Numbers);
    }

    [Fact]
    public void EuroDepositsCountTheDollarsReceivedInTheOrderTheyArrived()
    {
        var export = Read([Sale("101", Summer.AddDays(1), 60m, 66m), Sale("102", Summer.AddDays(2), 88m, 110m)],
            TestWorkbook.Cash("1", Summer, "Card payment", 100m, currency: "EUR"),
            TestWorkbook.Cash("2", Summer, "Other fees", -2m, Fee("100", "2"), "EUR"),
            TestWorkbook.Cash("3", Summer.AddHours(1), "Bank transfer", 50m, "FICTIONAL PERSON", "EUR"),
            TestWorkbook.Cash("4", Summer.AddDays(3), "Account funding via digital assets", 7m, currency: "EUR"));

        // The first sale takes 60 of the 98 euros that arrived first. The second takes the other 38 and the next 50.
        Assert.Equal(
        [
            new(CashMovementKind.Deposit, null, Utc("2025-07-16T10:00:00Z"), 66m, 1.35m, "101 1 2"),
            new(CashMovementKind.Deposit, null, Utc("2025-07-17T10:00:00Z"), 110m, 0.97m, "102 1 2 3"),
        ], export.Movements);
        Assert.Equal(7m, export.UnconvertedEur);
    }

    [Theory]
    [InlineData(0, 101)]
    [InlineData(2, 100)]
    public void ASaleOfMoreEurosThanDepositedStopsTheImport(int depositDay, int eur)
    {
        var export = Read([Sale("101", Summer.AddDays(1), eur, 110m)],
            TestWorkbook.Cash("1", Summer.AddDays(depositDay), "Bank transfer", 100m, currency: "EUR"));

        Assert.Equal(("101", 0), (export.UnfundedConversion, export.Movements.Count));
    }

    [Fact]
    public void ADividendIsSavedWithItsTaxAndACancelledOneAsALaterRefund()
    {
        DateTime later = new(2026, 2, 6, 11, 0, 0);
        var export = Read(
            TestWorkbook.Cash("1", Summer, "Dividends", 20m, Dividend),
            TestWorkbook.Cash("2", Summer, "Taxes", -3m, Tax),
            TestWorkbook.Cash("3", later, "Dividends", -20m, "Reverted: " + Dividend),
            TestWorkbook.Cash("4", later, "Taxes", 3m, "Reverted: " + Tax),
            TestWorkbook.Cash("5", later.AddMinutes(4), "Dividends", 20m, Dividend),
            TestWorkbook.Cash("6", Summer.AddDays(1), "Dividends", 1.5m,
                "Dividends on paper (Example Fund (DEMO.US) ), cut date 2025-07-02 . For one paper 0.1 USD . "),
            TestWorkbook.Cash("7", Summer.AddDays(2), "Dividends", 4m,
                "Dividends on security (Other Fund (DEMO2.US)), record date 2025-07-03 00:00:00. Per security USD 1. "),
            TestWorkbook.Cash("8", Summer.AddDays(3), "Dividends", -4m,
                "Reverted: Dividends on security (Other Fund (DEMO2.US)), record date 2025-07-03 00:00:00. Per security USD 1. "));

        Assert.Equal(
        [
            new(CashMovementKind.NetDividend, "DEMO", Utc("2025-07-15T10:00:00Z"), 17m, 3m, "1 2"),
            new(CashMovementKind.NetDividend, "DEMO", Utc("2025-07-16T10:00:00Z"), 1.5m, 0m, "6"),
            new(CashMovementKind.NetDividend, "DEMO2", Utc("2025-07-17T10:00:00Z"), 4m, 0m, "7"),
            // The export can end before a cancelled dividend is paid again.
            new(CashMovementKind.NetDividend, "DEMO2", Utc("2025-07-18T10:00:00Z"), -4m, 0m, "8"),
            new(CashMovementKind.NetDividend, "DEMO", Utc("2026-02-06T10:04:00Z"), 3m, -3m, "3 4 5"),
        ], export.Movements);
    }

    [Theory]
    // Without a trading fee, the file is one hour ahead of UTC in the winter.
    [InlineData("2025-01-15T10:00:00", null, "2025-01-15T09:00:00Z")]
    [InlineData("2025-07-15T10:00:00", null, "2025-07-15T10:00:00Z")]
    // A trading fee has the time of its trade, so it shows the real difference.
    [InlineData("2025-01-15T10:00:00", "2025-01-10T14:30:00", "2025-01-15T10:00:00Z")]
    [InlineData("2025-07-15T10:00:00", "2025-07-10T15:30:00", "2025-07-15T08:00:00Z")]
    // The other half of the year does not count.
    [InlineData("2025-07-15T10:00:00", "2025-01-10T14:30:00", "2025-07-15T10:00:00Z")]
    public void TimesBecomeUtc(string time, string? feeTime, string expected)
    {
        // The trade file is one hour behind UTC in the winter.
        string[][] trades = [TestWorkbook.Trade("500", new(2025, 1, 10, 13, 30, 0), "DEMO.US", "Buy", 1m, 10m),
            TestWorkbook.Trade("501", new(2025, 7, 10, 13, 30, 0), "DEMO.US", "Buy", 1m, 10m)];
        string[] deposit = TestWorkbook.Cash("1", Parse(time), "Card payment", 10m);
        var export = feeTime is null ? Read(trades, deposit) : Read(trades, deposit, TestWorkbook.Cash("2", Parse(feeTime),
            "Trading fee", -1m, $"Fee (Trade {(Parse(feeTime).Month == 1 ? 500 : 501)} buy DEMO.US )"));

        Assert.Equal(Utc(expected), Assert.Single(export.Movements).AtUtc);
    }

    [Fact]
    public void OperationsThatAreNotKnownAreNamedWithoutTheirComments()
    {
        var export = Read(
            TestWorkbook.Cash("1", Summer, "Bank transfer", -10m, "FICTIONAL PERSON"),
            TestWorkbook.Cash("2", Summer, "Card payment", 10m, currency: "UAH"),
            TestWorkbook.Cash("3", Summer, "Loyalty reward", 10m),
            TestWorkbook.Cash("4", Summer, "Taxes", -1m, "Tax without an asset"),
            TestWorkbook.Cash("5", Summer, "Dividends", 1m, "Dividends on security (Example (FAKE.EU)), record date 2025-07-01."));

        Assert.Equal(["Bank transfer (−USD)", "Card payment (+UAH)", "Loyalty reward (+USD)", "Taxes (−USD)"], export.UnsupportedOperations);
        Assert.Equal(["FAKE.EU"], export.UnsupportedTickers);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(0, "1 2")]
    [InlineData(0, "7")]
    [InlineData(1, "yesterday")]
    [InlineData(2, "")]
    [InlineData(4, "ten")]
    [InlineData(4, "--1")]
    [InlineData(5, "")]
    public void ARowThatCannotBeReadExactlyIsReported(int column, string text)
    {
        string[] row = TestWorkbook.Cash("8", Summer, "Card payment", 10m);
        row[column] = text;
        var export = Read(TestWorkbook.Cash("7", Summer, "Card payment", 5m), row);

        Assert.Equal((3, 0), (export.InvalidRow, export.Movements.Count));
    }

    [Fact]
    public void AFeeAsLargeAsItsDepositIsReported() => Assert.Equal(3, Read(
        TestWorkbook.Cash("1", Summer, "Card payment", 10m), TestWorkbook.Cash("2", Summer, "Other fees", -10m, Fee("10", "10"))).InvalidRow);

    [Fact]
    public void AnotherFileIsRejected()
    {
        var trades = Freedom24Trades.TryRead(new MemoryStream(TestWorkbook.TradeRows()))!;
        Assert.Null(Freedom24Cash.TryRead(new MemoryStream(TestWorkbook.Trades("DEMO.US")), trades));
        Assert.Null(Freedom24Cash.TryRead(new MemoryStream([1, 2, 3]), trades));
    }

    [Fact]
    public void OnlyEurosSoldForDollarsAreAKnownExchange()
    {
        string[] bought = TestWorkbook.Trade("3", Summer, "EUR/USD", "Buy", 10m, 1.1m, 0m);
        var export = Freedom24Trades.TryRead(new MemoryStream(TestWorkbook.TradeRows(Sale("2", Summer, 10m, 11m), bought)))!;

        Assert.Equal([new("2", Utc("2025-07-15T10:00:00Z"), 10m, 11m)], export.Conversions);
        Assert.Equal((2, 3), (export.CurrencyExchanges, export.OtherExchangeRow));
    }

    [Theory]
    [InlineData("2025-08-05T10:15:30Z", "2025-08-05T10:15:30Z")]
    [InlineData("2025-08-05T12:15:30+02:00", "2025-08-05T10:15:30Z")]
    [InlineData("yesterday", null)]
    // Broken XML is no reason to refuse the rows.
    [InlineData("<", null)]
    public void TheFileTellsWhenItWasExported(string created, string? expected)
    {
        byte[] plain = TestWorkbook.CashRows(TestWorkbook.Cash("1", Summer, "Card payment", 100m));
        var trades = Freedom24Trades.TryRead(new MemoryStream(TestWorkbook.TradeRows()))!;
        Assert.Null(Freedom24Cash.TryRead(new MemoryStream(plain), trades)!.ExportedAtUtc);

        var export = Freedom24Cash.TryRead(new MemoryStream(TestWorkbook.ExportedAt(plain, created)), trades)!;
        Assert.Equal(expected is null ? null : Utc(expected), export.ExportedAtUtc);
        Assert.Single(export.Movements);
    }

    private static string Fee(string amount, string fee) =>
        $"Account deposit commission. Date 2025-07-15, amount for calculating the commission {amount}  Commission is {fee} (2%) ";

    private static string[] Sale(string number, DateTime time, decimal eur, decimal usd) =>
        TestWorkbook.Trade(number, time, "EUR/USD", "Sell", eur, usd / eur, 0m);

    private static Freedom24Cash Read(params string[][] rows) => Read([], rows);

    private static Freedom24Cash Read(string[][] trades, params string[][] rows)
    {
        var export = Freedom24Trades.TryRead(new MemoryStream(TestWorkbook.TradeRows(trades)));
        return Assert.IsType<Freedom24Cash>(Freedom24Cash.TryRead(new MemoryStream(TestWorkbook.CashRows(rows)), export!));
    }

    private static DateTime Parse(string time) => DateTime.Parse(time, CultureInfo.InvariantCulture);

    private static DateTimeOffset Utc(string time) => DateTimeOffset.Parse(time, CultureInfo.InvariantCulture);
}