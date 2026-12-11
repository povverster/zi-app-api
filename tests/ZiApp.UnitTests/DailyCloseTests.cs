using ZiApp.Domain.MarketData;

namespace ZiApp.UnitTests;

public sealed class DailyCloseTests
{
    private static readonly DateTimeOffset Close = new(2025, 2, 5, 21, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(CloseSeries.SplitAdjustedSecurity)]
    [InlineData(CloseSeries.DividendAdjustedSecurity)]
    [InlineData(CloseSeries.Sp500Price)]
    [InlineData(CloseSeries.Sp500GrossTotalReturn)]
    public void RejectsIncompatibleSeriesForSecurity(CloseSeries series)
    {
        Assert.ThrowsAny<ArgumentException>(() => Observation(series: series));
    }

    [Fact]
    public void RejectsInputsThatWouldLosePrecisionOrMisidentifyASession()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Observation(level: 0.0000000000001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => Observation(level: 10_000_000_000_000_000m));
        Assert.Throws<ArgumentException>(() => Observation(close: Close.AddTicks(1)));
        Assert.Throws<ArgumentException>(() => Observation(close: Close.AddDays(1)));
        Assert.Throws<ArgumentException>(() => Observation(currency: "EUR"));
    }

    private static DailyClose Observation(CloseSeries series = CloseSeries.RawSecurity, decimal level = 1m,
        DateTimeOffset? close = null, string currency = "USD") =>
        new(series, Guid.CreateVersion7(), "XNYS", currency, "fixture", "SYN", new DateOnly(2025, 2, 5),
            close ?? Close, 1, level);
}
