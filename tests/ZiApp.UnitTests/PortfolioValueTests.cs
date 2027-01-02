using ZiApp.Application.Ledger;
using ZiApp.Application.MarketData;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Security;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.UnitTests;

/// <summary>All names, prices and amounts are invented.</summary>
public sealed class PortfolioValueTests
{
    private const string Index = MarketSymbol.Index;
    // Monday to Friday. Trading ends at 21:00 UTC.
    private static readonly DateOnly Monday = new(2025, 2, 3);
    private static readonly DateTimeOffset Morning = new(2025, 2, 3, 15, 0, 0, TimeSpan.Zero);
    private static readonly Instrument Demo = new(Guid.CreateVersion7(), "DEMO", "Demo Company", InstrumentType.Stock, "USD");
    private static readonly Instrument Fund = new(Guid.CreateVersion7(), "FUND", "Demo Fund", InstrumentType.Etf, "USD");

    [Fact]
    public async Task ComparesTheValueWithTheSameMoneyInTheIndex()
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 0, 9, 100, 1).Deposit(2, 500).Withdraw(3, 200).Dividend(4, 30);
        world.Price("DEMO", 100, 110, 110, 120, 120).Price(Index, 1000, 1000, 1100, 990, 990);
        var result = await world.ReadAsync();

        // Cash 1000 - 901 = 99, then +500, -200 and +30.
        Assert.Equal(["999", "1089", "1589", "1479", "1509"], result.Points.Select(item => item.ValueUsd));
        Assert.Equal(["1000", "1000", "1500", "1300", "1300"], result.Points.Select(item => item.ContributedUsd));
        // 1000 grows to 1100, 500 more follow, everything falls by a tenth to 1440, and 200 leave.
        Assert.Equal(["1000", "1000", "1600", "1240", "1240"], result.Points.Select(item => item.IndexUsd));
        Assert.Equal(new ValueSummary(Monday, Monday.AddDays(4), "1509", "1300", "209", "16.08", "1240", "269"), result.Summary);
        Assert.Equal((Monday.AddDays(4), "1509", "429", "28.43"), (result.Now.Date!.Value, result.Now.TotalUsd, result.Now.CashUsd, result.Now.CashPercent));
        Assert.Equal(new OwnedAsset("DEMO", "Demo Company", "9", "120", "1080", "901", "179", "19.87", "71.57"), Assert.Single(result.Now.Assets));
        Assert.Empty(result.Now.Portfolios);
        Assert.Empty(result.MissingPrices);
        Assert.Empty(result.OldPrices);
    }

    [Fact]
    public async Task APeriodStartsWithTheCloseBeforeItAndAllLinesAtTheSameValue()
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 0, 10, 100, 0).Deposit(3, 100);
        world.Price("DEMO", 100, 110, 121, 121, 133.1m).Price(Index, 1000, 1000, 1000, 1050, 1050);
        var result = await world.ReadAsync(new(Monday.AddDays(2), Monday.AddDays(3)));

        Assert.Equal([Monday.AddDays(1), Monday.AddDays(2), Monday.AddDays(3)], result.Points.Select(item => item.Date));
        Assert.Equal(new ValuePoint(Monday.AddDays(1), "1100", "1100", "1100"), result.Points[0]);
        Assert.Equal(new ValuePoint(Monday.AddDays(3), "1310", "1255", "1200"), result.Points[2]);
        Assert.Equal(("110", "9.17", "55"), (result.Summary!.GainUsd, result.Summary.GainPercent, result.Summary.DifferenceUsd));
        // What is owned does not depend on the period.
        Assert.Equal(("1331", Monday.AddDays(4)), (result.Now.Assets[0].ValueUsd, result.Now.Date!.Value));
        Assert.Equal(new DateOnly(2025, 1, 1), result.Periods[0].From);
    }

    [Fact]
    public async Task ASplitChangesTheQuantityAndNotTheValue()
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 0, 10, 100, 0).Split(Demo, 2, 4, 1);
        // The source shows old prices in today's units.
        world.Price("DEMO", 25, 25, 25, 26, 26).Price(Index, 1000, 1000, 1000, 1000, 1000);
        var result = await world.ReadAsync();
        Assert.Equal(["1000", "1000", "1000", "1040", "1040"], result.Points.Select(item => item.ValueUsd));
        Assert.Equal(("40", "26", "1000"), (result.Now.Assets[0].Quantity, result.Now.Assets[0].PriceUsd, result.Now.Assets[0].CostUsd));
        Assert.Empty(result.UnusualPrices);
    }

    [Fact]
    public async Task ASplitAfterTheNewestPriceIsNotUsedYet()
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 0, 10, 100, 0).Split(Demo, 4, 4, 1);
        world.Price("DEMO", 100, 100, 100, 104).Price(Index, 1000, 1000, 1000, 1000);
        var result = await world.ReadAsync();
        Assert.Equal(["1000", "1000", "1000", "1040"], result.Points.Select(item => item.ValueUsd));
        Assert.Empty(result.UnusualPrices);
    }

    [Theory]
    [InlineData(25)]
    [InlineData(400)]
    public async Task APriceThatDoesNotFitTheTradesIsNotUsed(decimal price)
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 0, 5, 100, 0).Buy(Fund, 0, 5, 50, 0);
        world.Price("DEMO", price, price).Price("FUND", 50, 60).Price(Index, 1000, 1000);
        var result = await world.ReadAsync();
        Assert.Equal(["DEMO"], result.UnusualPrices);
        Assert.Empty(result.MissingPrices);
        Assert.All(result.Points, item => Assert.Null(item.ValueUsd));
        Assert.Null(result.Summary);
        Assert.Null(result.Now.TotalUsd);
        Assert.All(result.Now.Assets, item => Assert.Null(item.SharePercent));
        Assert.Equal(("300", "50"), (result.Now.Assets.Single(item => item.Symbol == "FUND").ValueUsd, result.Now.Assets.Single(item => item.Symbol == "FUND").GainUsd));
    }

    [Fact]
    public async Task APriceCanFallALotOnTheDayOfATrade()
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 1, 10, 98, 0);
        world.Price("DEMO", 100, 50).Price(Index, 1000, 1000);
        Assert.Empty((await world.ReadAsync()).UnusualPrices);
    }

    [Fact]
    public async Task ALongHoleInThePricesIsAGapAndTheNewestPriceStaysInUse()
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 0, 10, 100, 0);
        world.Price("DEMO", 100, 110).Price(Index, 1000, 1000, 1000, 1000, 1000);
        Assert.Equal(["1000", "1100", "1100", "1100", "1100"], (await world.ReadAsync()).Points.Select(item => item.ValueUsd));

        world.PriceAt(Index, Monday.AddDays(11), 1000).PriceAt(Index, Monday.AddDays(14), 1000);
        world.Clock = world.Clock.AddDays(10);
        var result = await world.ReadAsync();
        Assert.Equal(["1100", "1100"], result.Points.TakeLast(2).Select(item => item.ValueUsd));
        Assert.Equal(("1100", "1100"), (result.Summary!.ValueUsd, result.Now.TotalUsd));
        Assert.Empty(result.MissingPrices);
        // The newest price is too old not to mention it.
        Assert.Equal([new("DEMO", Monday.AddDays(1))], result.OldPrices);

        world.PriceAt("DEMO.US", Monday.AddDays(15), 120).PriceAt(Index, Monday.AddDays(15), 1000);
        world.Clock = world.Clock.AddDays(2);
        result = await world.ReadAsync();
        Assert.Equal(["1100", null, "1200"], result.Points.TakeLast(3).Select(item => item.ValueUsd));
        Assert.Equal(["DEMO"], result.MissingPrices);
        Assert.Empty(result.OldPrices);
    }

    [Fact]
    public async Task AFailedUpdateNamesTheAssetsWithOldPrices()
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 0, 10, 100, 0);
        world.Price("DEMO", 100, 110, 110, 120).Price(Index, 1000, 1000, 1000, 1000, 1000);
        Assert.Empty((await world.ReadAsync()).OldPrices);
        world.Requests.Failed("DEMO.US", MarketPriceError.Unavailable, TimeSpan.FromMinutes(14));
        world.Requests.Failed(Index, MarketPriceError.Unavailable, TimeSpan.FromMinutes(14));
        // The index already has the price of the last day.
        Assert.Equal([new("DEMO", Monday.AddDays(3))], (await world.ReadAsync()).OldPrices);
    }

    [Fact]
    public async Task WithoutAnyPricesOnlyTheCostIsKnown()
    {
        var world = new World();
        world.Deposit(0, 1000).Buy(Demo, 0, 10, 90, 1);
        var result = await world.ReadAsync();
        Assert.Empty(result.Points);
        Assert.Null(result.Now.Date);
        Assert.Null(result.Now.TotalUsd);
        Assert.Equal(("10", "901", null), (result.Now.Assets[0].Quantity, result.Now.Assets[0].CostUsd, result.Now.Assets[0].ValueUsd));
        // The background work does not run here.
        Assert.False(result.Updating);
    }

    [Fact]
    public async Task WithoutDepositsThereIsNoComparison()
    {
        var world = new World { HasCash = false };
        world.Buy(Demo, 0, 10, 100, 0);
        world.Price("DEMO", 100, 110).Price(Index, 1000, 1000);
        var result = await world.ReadAsync();
        Assert.Equal(["Main"], result.WithoutCash);
        Assert.Empty(result.Points);
        Assert.Equal((null, "1100", "100"), (result.Now.CashUsd, result.Now.TotalUsd, result.Now.Assets[0].SharePercent));
    }

    [Fact]
    public async Task CashBelowZeroDoesNotMakeTheSharesLarger()
    {
        var world = new World();
        world.Deposit(0, 100).Buy(Demo, 0, 3, 100, 0).Buy(Fund, 0, 2, 50, 0);
        world.Price("DEMO", 100).Price("FUND", 50).Price(Index, 1000);
        var result = await world.ReadAsync();
        Assert.Equal(("-300", null, "100"), (result.Now.CashUsd, result.Now.CashPercent, result.Now.TotalUsd));
        Assert.Equal(["75", "25"], result.Now.Assets.Select(item => item.SharePercent));
    }

    [Fact]
    public async Task ABalanceThatExistedBeforeTheFirstRecordStartsTheComparison()
    {
        var world = new World { OpeningAt = Morning.AddDays(1), OpeningUsd = 50 };
        world.Buy(Demo, 0, 10, 100, 0).Deposit(2, 100);
        world.Price("DEMO", 100, 110, 110).Price(Index, 1000, 1000, 1100);
        var result = await world.ReadAsync();
        Assert.Equal([new(Monday.AddDays(1), "1150", "1150", "1150"), new(Monday.AddDays(2), "1250", "1365", "1250")], result.Points);
    }

    [Fact]
    public async Task SeveralPortfoliosAreAddedUp()
    {
        var first = new World("First");
        first.Deposit(0, 1000).Buy(Demo, 0, 5, 100, 0).Sell(Demo, 1, 1, 110, 0);
        var second = new World("Second");
        second.Deposit(2, 200).Buy(Demo, 2, 1, 120, 2);
        var third = new World("Third") { HasCash = false };
        third.Buy(Fund, 0, 2, 50, 0);
        first.Price("DEMO", 100, 110, 120).Price("FUND", 50, 50, 50).Price(Index, 1000, 1000, 1000);
        first.Others.AddRange([second, third]);
        var result = await first.ReadAsync(all: true);

        Assert.Equal(["1000", "1050", "1288"], result.Points.Select(item => item.ValueUsd));
        Assert.Equal(["1000", "1000", "1200"], result.Points.Select(item => item.ContributedUsd));
        Assert.Equal(["Third"], result.WithoutCash);
        Assert.Equal(["DEMO", "FUND"], result.Now.Assets.Select(item => item.Symbol));
        Assert.Equal(("5", "600", "522"), (result.Now.Assets[0].Quantity, result.Now.Assets[0].ValueUsd, result.Now.Assets[0].CostUsd));
        Assert.Equal([("First", "1090", "78.53"), ("Second", "198", "14.27"), ("Third", "100", "7.2")],
            result.Now.Portfolios.Select(item => (item.Name, item.ValueUsd!, item.SharePercent!)));
        Assert.Equal("1388", result.Now.TotalUsd);
    }

    [Fact]
    public async Task ADayCountsOnlyAfterItsClose()
    {
        var world = new World { Clock = new(2025, 2, 4, 20, 59, 0, TimeSpan.Zero) };
        world.Deposit(0, 1000).Buy(Demo, 0, 10, 100, 0);
        world.Price("DEMO", 100, 110).Price(Index, 1000, 1000);
        Assert.Equal(Monday, Assert.Single((await world.ReadAsync()).Points).Date);
    }

    private sealed class World(string name = "Main") : IPortfolioValueRepository, IMarketCloseStore, ICurrentAccount
    {
        private readonly Portfolio _portfolio = new(Guid.CreateVersion7(), Guid.CreateVersion7(), name, "USD", Morning);
        private readonly List<InvestmentTransaction> _trades = [];
        private readonly List<StockSplit> _splits = [];
        private readonly List<PortfolioCashMovement> _movements = [];
        private readonly List<MarketClose> _closes = [];
        private MarketPriceRequests? _requests;

        public bool HasCash { get; init; } = true;
        public DateTimeOffset OpeningAt { get; init; } = Morning.AddSeconds(-1);
        public decimal OpeningUsd { get; init; }
        public List<World> Others { get; } = [];
        // Friday evening.
        public DateTimeOffset Clock { get; set; } = new(2025, 2, 7, 22, 30, 0, TimeSpan.Zero);
        public MarketPriceRequests Requests => _requests ??= new(TimeProvider.System);

        public World Buy(Instrument asset, int day, decimal quantity, decimal price, decimal fee) => Trade(TradeSide.Buy, asset, day, quantity, price, fee);

        public World Sell(Instrument asset, int day, decimal quantity, decimal price, decimal fee) => Trade(TradeSide.Sell, asset, day, quantity, price, fee);

        public World Deposit(int day, decimal amount) => Move(CashMovementKind.Deposit, day, amount);

        public World Withdraw(int day, decimal amount) => Move(CashMovementKind.Withdrawal, day, amount);

        public World Dividend(int day, decimal amount) => Move(CashMovementKind.NetDividend, day, amount);

        public World Split(Instrument asset, int day, decimal numerator, decimal denominator)
        {
            _splits.Add(new(Guid.CreateVersion7(), asset.Id, Morning.AddDays(day), numerator, denominator));
            return this;
        }

        public World Price(string symbol, params decimal[] closes)
        {
            for (int i = 0; i < closes.Length; i++) { PriceAt(symbol == Index ? symbol : symbol + ".US", Monday.AddDays(i), closes[i]); }
            return this;
        }

        public World PriceAt(string symbol, DateOnly day, decimal close)
        {
            _closes.Add(new() { Symbol = symbol, Day = day, CloseUsd = close });
            return this;
        }

        public async Task<PortfolioValue> ReadAsync(DayPeriod? period = null, bool all = false)
        {
            var result = await new PortfolioValueService(this, this, this, Requests, new TestClock(Clock))
                .GetAsync(all ? null : _portfolio.Id, period, CancellationToken.None);
            Assert.Null(result.Error);
            return result.Value!;
        }

        public Task<IReadOnlyList<PortfolioLedger>?> LoadAsync(Guid owner, Guid? portfolioId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PortfolioLedger>?>(Others.Prepend(this).Select(item => item.Ledger()).ToList());

        public Task<Guid?> GetActiveAccountIdAsync(CancellationToken cancellationToken) => Task.FromResult<Guid?>(_portfolio.OwnerAccountId);

        public Task<IReadOnlyList<MarketClose>> GetAsync(IReadOnlyCollection<string> symbols, DateOnly from, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MarketClose>>(_closes.Where(item => symbols.Contains(item.Symbol) && item.Day >= from).ToList());

        public Task<IReadOnlyList<MarketPriceNeed>> FindNeedsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAsync(string symbol, IReadOnlyList<MarketClose> closes, bool replaceAll, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task AddAnswerAsync(MarketPriceAnswer answer, DateTimeOffset keepFrom, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MarketPriceSummary> SummarizeAnswersAsync(DateTimeOffset countFrom, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MarketPriceAnswers> ListAnswersAsync(MarketPriceAnswerQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        private PortfolioLedger Ledger()
        {
            if (!HasCash) { return new(_portfolio, _trades, _splits, null); }
            var statement = new PortfolioCashStatement { PortfolioId = _portfolio.Id, Revision = 1, OpeningAtUtc = OpeningAt, OpeningUsd = OpeningUsd };
            statement.Movements.AddRange(_movements);
            return new(_portfolio, _trades, _splits, statement);
        }

        private World Trade(TradeSide side, Instrument asset, int day, decimal quantity, decimal price, decimal fee)
        {
            var trade = new InvestmentTransaction(Guid.CreateVersion7(), _portfolio.Id, asset.Id, null, side, Morning.AddDays(day).AddMinutes(1), quantity, price, fee);
            // The database fills this property.
            typeof(InvestmentTransaction).GetProperty(nameof(InvestmentTransaction.Instrument))!.SetValue(trade, asset);
            _trades.Add(trade);
            return this;
        }

        private World Move(CashMovementKind kind, int day, decimal amount)
        {
            _movements.Add(new()
            {
                StatementId = Guid.CreateVersion7(), Line = _movements.Count + 1, Kind = kind, AmountUsd = amount,
                EffectiveAtUtc = Morning.AddDays(day), EffectiveAtOriginal = "test",
            });
            return this;
        }
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
