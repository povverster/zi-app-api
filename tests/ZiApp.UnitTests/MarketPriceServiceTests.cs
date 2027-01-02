using ZiApp.Application.MarketData;
using ZiApp.Domain.MarketData;

namespace ZiApp.UnitTests;

public sealed class MarketPriceServiceTests
{
    // Thursday evening in New York.
    private static readonly DateTimeOffset Evening = new(2025, 3, 13, 22, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Monday = new(2025, 3, 10), Wednesday = new(2025, 3, 12), Thursday = new(2025, 3, 13);

    [Theory]
    [InlineData("2025-03-13T20:59:00Z", 12)]
    [InlineData("2025-03-13T21:00:00Z", 13)]
    [InlineData("2025-03-15T15:00:00Z", 14)]
    [InlineData("2025-03-17T12:00:00Z", 14)]
    public void ADayIsFinishedAnHourAfterTheClose(string now, int day) => Assert.Equal(new DateOnly(2025, 3, day),
        MarketPriceService.LastFinishedDay(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public async Task ANewAssetGetsItsWholeHistoryAndNoUnfinishedDay()
    {
        var world = new World(new MarketPriceNeed("NEW.US", Monday, null, null));
        world.Source["NEW.US"] = [Close("NEW.US", Monday, 10), Close("NEW.US", Thursday, 11), Close("NEW.US", Thursday.AddDays(1), 12)];
        Assert.Null(Assert.Single(await world.UpdateAsync()).Error);

        Assert.Equal([("NEW.US", Monday.AddDays(-10))], world.Asked);
        Assert.Equal([Monday, Thursday], world.Stored.Select(item => item.Day));
        Assert.True(world.Replaced);
    }

    [Fact]
    public async Task CurrentPricesNeedNoRequestAndOlderOnesOnlyTheLastDays()
    {
        var world = new World(new("DONE.US", Monday, Monday, Thursday), new("LATE.US", new(2024, 1, 2), new(2024, 1, 2), Wednesday));
        world.Stored.Add(Close("LATE.US", Wednesday, 20m));
        // The source corrected its newest price by a cent.
        world.Source["LATE.US"] = [Close("LATE.US", Wednesday, 20.01m), Close("LATE.US", Thursday, 21)];
        await world.UpdateAsync();

        Assert.Equal([("LATE.US", Wednesday.AddDays(-10))], world.Asked);
        Assert.False(world.Replaced);
        Assert.Equal([20.01m, 21m], world.Stored.Where(item => item.Symbol == "LATE.US").Select(item => item.CloseUsd));
    }

    [Fact]
    public async Task ASplitReplacesEveryStoredPrice()
    {
        var world = new World(new MarketPriceNeed("SPLIT.US", Monday, Monday, Wednesday));
        world.Stored.AddRange([Close("SPLIT.US", Monday, 100), Close("SPLIT.US", Wednesday, 104)]);
        world.Source["SPLIT.US"] = [Close("SPLIT.US", Monday, 50), Close("SPLIT.US", Wednesday, 52), Close("SPLIT.US", Thursday, 53)];
        await world.UpdateAsync();

        Assert.Equal([("SPLIT.US", Wednesday.AddDays(-10)), ("SPLIT.US", Monday.AddDays(-10))], world.Asked);
        Assert.True(world.Replaced);
        Assert.Equal([50m, 52m, 53m], world.Stored.Select(item => item.CloseUsd));
    }

    [Fact]
    public async Task AnOlderTradeNeedsOlderPrices()
    {
        var world = new World(new MarketPriceNeed("OLD.US", Monday, Wednesday, Thursday));
        world.Source["OLD.US"] = [Close("OLD.US", Monday, 10), Close("OLD.US", Thursday, 11)];
        await world.UpdateAsync();
        Assert.Equal([("OLD.US", Monday.AddDays(-10))], world.Asked);
    }

    [Fact]
    public async Task ARefusedRequestIsRepeatedAFewTimes()
    {
        var world = new World(new MarketPriceNeed("BUSY.US", Monday, null, null)) { Refusals = 3 };
        world.Source["BUSY.US"] = [Close("BUSY.US", Monday, 10), Close("BUSY.US", Thursday, 11)];
        Assert.Null(Assert.Single(await world.UpdateAsync()).Error);
        Assert.Equal(4, world.Asked.Count);
        Assert.Equal([2, 6, 18], world.Clock.Pauses.Select(item => item.TotalSeconds));
        Assert.Equal(2, world.Stored.Count);
    }

    [Fact]
    public async Task AFailedUpdateWaitsForTheNextRoundAndAnUnknownSymbolLonger()
    {
        var world = new World(new("GONE.US", Monday, null, null), new("BUSY.US", Monday, Monday, Wednesday));
        world.Errors["GONE.US"] = MarketPriceError.UnknownSymbol;
        world.Errors["BUSY.US"] = MarketPriceError.Unavailable;
        Assert.Equal([MarketPriceError.UnknownSymbol, MarketPriceError.Unavailable], (await world.UpdateAsync()).Select(item => item.Error!.Value));
        // Only the refused request was repeated.
        Assert.Equal(["GONE.US", "BUSY.US", "BUSY.US", "BUSY.US", "BUSY.US"], world.Asked.Select(item => item.Symbol));
        Assert.Equal([new("GONE.US", MarketPriceError.UnknownSymbol, null), new("BUSY.US", MarketPriceError.Unavailable, Wednesday)],
            await world.ProblemsAsync());
        Assert.Empty(await world.UpdateAsync());
        world.Clock.Now += TimeSpan.FromMinutes(15);
        Assert.Equal(["BUSY.US"], (await world.UpdateAsync()).Select(item => item.Symbol));
        world.Clock.Now += TimeSpan.FromHours(3);
        Assert.Equal(2, (await world.UpdateAsync()).Count);
        Assert.Empty(world.Stored);
    }

    [Fact]
    public async Task ASourceThatIsNotAvailableIsLeftInPeaceAndEveryAssetIsReported()
    {
        var world = new World(Enumerable.Range(0, 9).Select(item => new MarketPriceNeed("A" + item + ".US", Monday, null, null)).ToArray()) { Refusals = 99 };
        Assert.Equal(3, (await world.UpdateAsync()).Count);
        Assert.Equal(12, world.Asked.Count);
        Assert.Equal(9, (await world.ProblemsAsync()).Count);
        Assert.Empty(await world.UpdateAsync());
    }

    [Fact]
    public void PricesAreOldAfterAFailureOrAfterALongWeekend()
    {
        Assert.False(MarketPriceService.IsOld(Thursday, MarketPriceError.Unavailable, Evening));
        Assert.True(MarketPriceService.IsOld(Wednesday, MarketPriceError.Unavailable, Evening));
        Assert.False(MarketPriceService.IsOld(Thursday.AddDays(-4), null, Evening));
        Assert.True(MarketPriceService.IsOld(Thursday.AddDays(-5), null, Evening));
    }

    [Fact]
    public async Task APriceThatStaysOldIsNotRequestedAgainSoon()
    {
        // Nobody trades this asset any more.
        var world = new World(new MarketPriceNeed("SOLD.US", Monday, Monday, Monday));
        world.Source["SOLD.US"] = [Close("SOLD.US", Monday, 10)];
        Assert.Single(await world.UpdateAsync());
        Assert.Empty(await world.UpdateAsync());
    }

    [Fact]
    public async Task APageCanAskForMissingPrices()
    {
        var clock = new TestClock(Evening);
        using var requests = new MarketPriceRequests(clock);
        // Nothing would answer before the background work runs.
        Assert.False(requests.Request(["NEW.US"]));
        var waiting = requests.WaitAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.False(requests.Request([]));
        Assert.True(requests.Request(["NEW.US"]));
        Assert.True(requests.Request(["NEW.US"]));
        await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        requests.Pause("NEW.US", TimeSpan.FromHours(1));
        Assert.False(requests.Request(["NEW.US"]));
    }

    private static MarketClose Close(string symbol, DateOnly day, decimal price) => new() { Symbol = symbol, Day = day, CloseUsd = price };

    private sealed class World(params MarketPriceNeed[] needs) : IMarketCloseStore, IMarketPriceClient
    {
        public TestClock Clock { get; } = new(Evening);
        public Dictionary<string, MarketClose[]> Source { get; } = [];
        public Dictionary<string, MarketPriceError> Errors { get; } = [];
        public List<(string Symbol, DateOnly From)> Asked { get; } = [];
        public List<MarketClose> Stored { get; private set; } = [];
        public bool Replaced { get; private set; }
        public int Refusals { get; set; }
        private MarketPriceRequests? _requests;

        private MarketPriceService Service => new(this, this, _requests ??= new(Clock), Clock);

        public Task<IReadOnlyList<MarketPriceUpdate>> UpdateAsync() => Service.UpdateAsync(CancellationToken.None);

        public Task<IReadOnlyList<MarketPriceProblem>> ProblemsAsync() => Service.FindProblemsAsync(CancellationToken.None);

        public Task<IReadOnlyList<MarketPriceNeed>> FindNeedsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MarketPriceNeed>>(needs);

        public Task<IReadOnlyList<MarketClose>> GetAsync(IReadOnlyCollection<string> symbols, DateOnly from, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MarketClose>>(Stored.Where(item => symbols.Contains(item.Symbol) && item.Day >= from).ToList());

        public Task SaveAsync(string symbol, IReadOnlyList<MarketClose> closes, bool replaceAll, CancellationToken cancellationToken)
        {
            Replaced = replaceAll;
            Stored = Stored.Where(item => item.Symbol != symbol || (!replaceAll && closes.All(next => next.Day != item.Day))).Concat(closes).ToList();
            return Task.CompletedTask;
        }

        public Task<MarketPriceResult> FetchAsync(string symbol, DateOnly from, CancellationToken cancellationToken)
        {
            Asked.Add((symbol, from));
            if (Refusals > 0)
            {
                Refusals--;
                return Task.FromResult(new MarketPriceResult(null, MarketPriceError.Unavailable));
            }

            return Task.FromResult(Errors.TryGetValue(symbol, out var error) ? new MarketPriceResult(null, error) : new(Source[symbol]));
        }
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;

        public List<TimeSpan> Pauses { get; } = [];

        // A pause takes no time here.
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Pauses.Add(dueTime);
            return System.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
