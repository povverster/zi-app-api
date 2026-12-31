using System.Globalization;

using ZiApp.Application.BrokerImports;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.UnitTests.BrokerImports;

public sealed class TradeImportPlanTests
{
    private static readonly DateTimeOffset Day = new(2025, 7, 15, 13, 30, 5, TimeSpan.Zero);
    private static readonly Portfolio Portfolio = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "Invented", "USD", Day);
    private static readonly Instrument Demo = new(Guid.CreateVersion7(), "DEMO", "TEST", "Demo", InstrumentType.Etf, "USD");
    private static readonly Instrument Other = new(Guid.CreateVersion7(), "OTHER", "TEST", "Other", InstrumentType.Etf, "USD");

    [Fact]
    public void NewTradesKeepTheFileOrderAndTheOriginalTime()
    {
        var plan = Plan([Row("1"), Row("2") with { Side = TradeSide.Sell }], []);

        Assert.Equal(["1", "2"], plan.Added.OrderBy(trade => trade.FifoOrderId.ToString()).Select(trade => trade.BrokerTransactionId));
        Assert.Equal("2025-07-15T13:30:05Z", plan.Added[0].ExecutedAtOriginal);
        Assert.Equal((Portfolio.Id, Demo.Id, null), (plan.Added[0].PortfolioId, plan.Added[0].InstrumentId, plan.Added[0].ExchangeRateId));
        Assert.Empty(plan.Oversold(false));
    }

    [Fact]
    public void ATradeWithTheSameNumberIsUnchangedOrUpdated()
    {
        var same = Trade(Row("1"));
        var different = Trade(Row("2") with { FeeUsd = 9m });

        var plan = Plan([Row("1"), Row("2")], [same, different]);

        Assert.Equal((1, 0, 0), (plan.Unchanged, plan.Added.Count, plan.NotInFile.Count));
        var update = Assert.Single(plan.Updated);
        Assert.Same(different, update.Current);
        Assert.Equal((different.FifoOrderId, 1m, "2"), (update.Replacement.FifoOrderId, update.Replacement.FeeUsd, update.Replacement.BrokerTransactionId));
    }

    [Theory]
    [InlineData("1")]
    // The owner can also remove or mistype the number while correcting the trade.
    [InlineData(null)]
    [InlineData("typo")]
    public void AnOwnersCorrectionIsKeptWhileTheFileStaysTheSame(string? number)
    {
        var imported = Trade(Row("1"));
        imported.Supersede();
        var corrected = Trade(Row(number!) with { UnitPriceUsd = 11m }, imported.FifoOrderId);

        var plan = Plan([Row("1")], [imported, corrected]);

        Assert.Same(corrected, Assert.Single(plan.KeptCorrections).Current);
        Assert.Equal((0, 0, 0), (plan.Added.Count, plan.Updated.Count, plan.NotInFile.Count));

        // New broker data is a real change.
        Assert.Single(Plan([Row("1") with { FeeUsd = 5m }], [imported, Trade(Row("1") with { UnitPriceUsd = 11m }, imported.FifoOrderId)]).Updated);
    }

    [Fact]
    public void AHandEnteredTradeWithoutANumberIsMatchedOnce()
    {
        var typed = Trade(Row(null!) with { ExecutedAtUtc = Day.AddHours(-3), FeeUsd = 0m });

        var plan = Plan([Row("1"), Row("2")], [typed]);

        Assert.Same(typed, Assert.Single(plan.Updated).Current);
        Assert.Equal("2", Assert.Single(plan.Added).BrokerTransactionId);

        foreach (var row in new[]
        {
            Row("1") with { ExecutedAtUtc = Day.AddDays(1) }, Row("1") with { Quantity = 3m }, Row("1") with { UnitPriceUsd = 10.01m },
            Row("1") with { Side = TradeSide.Sell }, Row("1") with { Symbol = "OTHER" },
        })
        {
            var separate = Plan([row], [typed]);
            Assert.Equal((1, 0, 1), (separate.Added.Count, separate.Updated.Count, separate.NotInFile.Count));
        }
    }

    [Fact]
    public void AnExactNumberWinsOverASimilarTrade()
    {
        var typed = Trade(Row(null!));
        var numbered = Trade(Row("2"));

        var plan = Plan([Row("1"), Row("2")], [typed, numbered]);

        Assert.Equal((1, 1, 0), (plan.Unchanged, plan.Updated.Count, plan.Added.Count));
        Assert.Same(typed, plan.Updated[0].Current);
    }

    [Fact]
    public void ADeletedTradeCanComeBack()
    {
        var removed = Trade(Row("1"));
        removed.Supersede();

        var plan = Plan([Row("1")], [removed]);

        Assert.NotEqual(removed.FifoOrderId, Assert.Single(plan.Added).FifoOrderId);
        Assert.Empty(plan.NotInFile);
    }

    [Fact]
    public void SalesAreCheckedSeparatelyForBothOptions()
    {
        var bought = Trade(Row("1"));
        var sale = Row("2") with { Side = TradeSide.Sell, ExecutedAtUtc = Day.AddDays(1) };

        // Adding is possible with the purchase in the portfolio. A replacement would delete that purchase.
        var plan = Plan([sale], [bought]);
        Assert.Same(bought, Assert.Single(plan.NotInFile));
        Assert.Empty(plan.Oversold(false));
        Assert.Equal([Demo.Id], plan.Oversold(true));

        // The other way round: an old sale blocks adding, and disappears in a replacement.
        var oldSale = Trade(Row("8") with { Side = TradeSide.Sell, Quantity = 5m, ExecutedAtUtc = Day.AddDays(2) });
        plan = Plan([Row("1")], [oldSale]);
        Assert.Equal([Demo.Id], plan.Oversold(false));
        Assert.Empty(plan.Oversold(true));
    }

    [Fact]
    public void SplitsCountInTheSalesCheck()
    {
        BrokerTrade[] file = [Row("1"), Row("2") with { Side = TradeSide.Sell, Quantity = 6m, ExecutedAtUtc = Day.AddDays(2) }];
        Assert.Equal([Demo.Id], Plan(file, []).Oversold(false));

        var split = new StockSplit(Guid.CreateVersion7(), Demo.Id, Day.AddDays(1), 3m, 1m);
        Assert.Empty(new TradeImportPlan(file, new(Portfolio, [Demo], [], [split]), Day).Oversold(false));
    }

    private static TradeImportPlan Plan(BrokerTrade[] file, InvestmentTransaction[] trades) =>
        new(file, new(Portfolio, [Demo, Other], trades, []), Day.AddYears(1));

    private static BrokerTrade Row(string number) => new(number, "DEMO", TradeSide.Buy, Day, 2m, 10m, 1m);

    private static InvestmentTransaction Trade(BrokerTrade row, Guid? fifoOrderId = null) => new(Guid.CreateVersion7(), Portfolio.Id,
        row.Symbol == "DEMO" ? Demo.Id : Other.Id, null, row.Side, row.ExecutedAtUtc, row.Quantity, row.UnitPriceUsd, row.FeeUsd,
        row.Number, fifoOrderId, row.ExecutedAtUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
}
