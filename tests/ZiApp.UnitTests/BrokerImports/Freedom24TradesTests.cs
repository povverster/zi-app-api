using System.Globalization;

using ZiApp.Application.BrokerImports;
using ZiApp.Domain.Transactions;

namespace ZiApp.UnitTests.BrokerImports;

public sealed class Freedom24TradesTests
{
    private static readonly DateTime Winter = new(2025, 1, 15, 13, 30, 5);

    [Fact]
    public void TradesAreReadOldestFirstWithoutCurrencyExchanges()
    {
        var export = Read(
            TestWorkbook.Trade("12", new(2025, 7, 15, 13, 30, 0), "brk.b.us", "Sell", 1.5m, 20.25m, 1.02m),
            TestWorkbook.Trade("11", new(2025, 7, 14, 9, 0, 0), "EUR/USD", "Sell", 100m, 1.1m),
            TestWorkbook.Trade("10", new(2025, 7, 11, 13, 45, 30), "DEMO.US", "Buy", 2m, 10.5m, 0m));

        Assert.Equal(
        [
            new("10", "DEMO", TradeSide.Buy, Utc("2025-07-11T13:45:30Z"), 2m, 10.5m, 0m),
            new("12", "BRK.B", TradeSide.Sell, Utc("2025-07-15T13:30:00Z"), 1.5m, 20.25m, 1.02m),
        ], export.Trades);
        Assert.Equal((1, 0, null), (export.CurrencyExchanges, export.UnsupportedTickers.Count, export.InvalidRow));
    }

    [Theory]
    // The settlement midnight is written as 23:00 in the winter, so the trade is one hour behind UTC too.
    [InlineData("2025-01-15T13:30:05", "2025-01-15T23:00:00", "2025-01-15T14:30:05Z")]
    [InlineData("2025-07-15T13:30:05", "2025-07-16T00:00:00", "2025-07-15T13:30:05Z")]
    // The US already has summer time and Europe does not.
    [InlineData("2025-03-20T12:30:05", "2025-03-20T23:00:00", "2025-03-20T13:30:05Z")]
    // The clocks change between the trade and its settlement.
    [InlineData("2025-03-28T12:30:05", "2025-03-31T00:00:00", "2025-03-28T13:30:05Z")]
    [InlineData("2025-10-24T13:30:05", "2025-10-26T23:00:00", "2025-10-24T13:30:05Z")]
    // An export whose winter settlement is midnight already contains UTC.
    [InlineData("2025-01-15T14:30:05", "2025-01-16T00:00:00", "2025-01-15T14:30:05Z")]
    [InlineData("2025-01-15T13:30:05", null, "2025-01-15T14:30:05Z")]
    [InlineData("2025-07-15T13:30:05", "2025-07-16T07:20:00", "2025-07-15T13:30:05Z")]
    public void TimesBecomeUtc(string time, string? settlement, string expected)
    {
        var export = Read(TestWorkbook.Trade("1", Parse(time), "DEMO.US", "Buy", 1m, 10m,
            settlement: settlement is null ? null : Parse(settlement)));

        Assert.Equal(Utc(expected), Assert.Single(export.Trades).ExecutedAtUtc);
    }

    [Fact]
    public void TradesOfOneSecondKeepTheOrderOfTheirNumbers()
    {
        static string[] Row(string number) => TestWorkbook.Trade(number, Winter, "DEMO.US", "Buy", 1m, 10m);
        var export = Read(Row("100"), Row("99"), Row("9"));

        Assert.Equal(["9", "99", "100"], export.Trades.Select(trade => trade.Number));
    }

    [Fact]
    public void RoundingNoiseOfExcelIsRemoved()
    {
        string[] row = TestWorkbook.Trade("1", Winter, "DEMO.US", "Buy", 3m, 0.1m);
        row[6] = "0.10000000000000001";
        row[7] = "3.0000000000000004E-1";

        Assert.Equal(0.1m, Assert.Single(Read(row).Trades).UnitPriceUsd);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "yesterday")]
    [InlineData(1, "")]
    [InlineData(3, "")]
    [InlineData(4, "Split")]
    [InlineData(5, "0")]
    [InlineData(5, "-2")]
    [InlineData(6, "free")]
    [InlineData(7, "20.5")]
    [InlineData(8, "EUR")]
    [InlineData(10, "-1")]
    [InlineData(11, "EUR")]
    public void ARowThatCannotBeReadExactlyStopsTheFile(int column, string value)
    {
        string[] valid = TestWorkbook.Trade("1", Winter, "DEMO.US", "Buy", 2m, 10m);
        string[] broken = [.. valid];
        broken[0] = "2";
        broken[column] = value;

        var export = Read(valid, broken);

        Assert.Equal(3, export.InvalidRow);
        Assert.Empty(export.Trades);
    }

    [Fact]
    public void ARepeatedNumberStopsTheFileAndForeignMarketsAreReported()
    {
        string[] row = TestWorkbook.Trade("1", Winter, "DEMO.US", "Buy", 2m, 10m);
        Assert.Equal(3, Read(row, row).InvalidRow);

        var export = Read(row, TestWorkbook.Trade("2", Winter, "FAKE.EU", "Buy", 2m, 10m), [.. row.Select(_ => " ")]);
        Assert.Equal(["FAKE.EU"], export.UnsupportedTickers);
        Assert.Single(export.Trades);
        Assert.Null(export.InvalidRow);
    }

    [Fact]
    public void OnlyATradesWorkbookIsAccepted()
    {
        Assert.Null(Freedom24Trades.TryRead(new MemoryStream(TestWorkbook.CashFlow("Deposit"))));
        Assert.Null(Freedom24Trades.TryRead(new MemoryStream([1, 2, 3])));
        Assert.Empty(Read().Trades);
    }

    private static Freedom24Trades Read(params string[][] rows) =>
        Assert.IsType<Freedom24Trades>(Freedom24Trades.TryRead(new MemoryStream(TestWorkbook.TradeRows(rows))));

    private static DateTime Parse(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture);

    private static DateTimeOffset Utc(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
