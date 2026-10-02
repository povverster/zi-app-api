using ZiApp.Domain.Tax;

namespace ZiApp.UnitTests.Tax;

public sealed class FifoRealizedGainCalculatorTests
{
    [Fact]
    public void CalculateMatchesThreeOldestLotsAcrossYears()
    {
        PurchaseTaxLot[] purchases =
        [
            Purchase("DEMO-B01", 2025, 5, 14, 15, 0, 0, 3m, 50m, 1.25m, 36.125m),
            Purchase("DEMO-B02", 2025, 6, 11, 15, 0, 0, 5m, 48m, 1.5m, 37.5m),
            Purchase("DEMO-B03", 2025, 8, 13, 15, 0, 0, 4m, 45m, 1.75m, 38.25m),
            Purchase("DEMO-B04", 2025, 9, 10, 15, 0, 0, 2m, 41m, 1m, 39m),
            Purchase("DEMO-B05", 2025, 10, 8, 15, 0, 0, 1m, 39m, 0m, 39m),
            Purchase("DEMO-B06", 2025, 11, 12, 15, 0, 0, 7m, 38m, 1m, 39m),
            Purchase("DEMO-B07", 2026, 1, 14, 15, 0, 0, 5m, 40m, 0m, 39m),
            Purchase("DEMO-B08", 2026, 3, 11, 15, 0, 0, 6m, 45m, 1m, 39m),
        ];
        SaleTaxTransaction[] sales =
        [
            Sale("DEMO-S01", 2026, 3, 11, 14, 0, 0, 12m, 40m, 2.1m, 39.625m),
        ];

        var result = FifoRealizedGainCalculator.Calculate(purchases, sales);

        Assert.Collection(
            result.Matches,
            match => AssertMatch(match, "DEMO-B01", "DEMO-S01", 3m),
            match => AssertMatch(match, "DEMO-B02", "DEMO-S01", 5m),
            match => AssertMatch(match, "DEMO-B03", "DEMO-S01", 4m));
        AssertClose(-90m, result.GrossDifferenceUsd);
        AssertClose(-2283.75m, result.GrossDifferenceUah);
        AssertClose(6.6m, result.ExpensesUsd);
        AssertClose(251.55625m, result.ExpensesUah);
        AssertClose(-96.6m, result.ProfitUsd);
        AssertClose(-2535.30625m, result.ProfitUah);
        var holdings = FifoRealizedGainCalculator.CalculateHoldings(purchases, sales);
        AssertClose(-96.6m, holdings.ProfitUsd);
        AssertClose(-2535.30625m, holdings.ProfitUah);
    }

    [Fact]
    public void CalculateConvertsEachTradeWhenCurrencyResultsHaveOppositeSigns()
    {
        PurchaseTaxLot[] purchases =
        [
            Purchase("FX-B01", 2023, 1, 15, 15, 0, 0, 1m, 60m, 0.5m, 34m),
            Purchase("FX-B02", 2023, 2, 15, 15, 0, 0, 2m, 61m, 0.75m, 34.25m),
            Purchase("FX-B03", 2023, 3, 15, 15, 0, 0, 3m, 62m, 1m, 34.5m),
            Purchase("FX-B04", 2023, 4, 15, 15, 0, 0, 4m, 60m, 1.25m, 34.75m),
            Purchase("FX-B05", 2023, 5, 15, 15, 0, 0, 1m, 61m, 0.5m, 35m),
            Purchase("FX-B06", 2023, 6, 15, 15, 0, 0, 2m, 62m, 0.75m, 34m),
            Purchase("FX-B07", 2023, 7, 15, 15, 0, 0, 3m, 60m, 1m, 34.25m),
            Purchase("FX-B08", 2023, 8, 15, 15, 0, 0, 4m, 61m, 1.25m, 34.5m),
            Purchase("FX-B09", 2023, 9, 15, 15, 0, 0, 1m, 62m, 0m, 34.75m),
            Purchase("FX-B10", 2023, 10, 15, 15, 0, 0, 2m, 60m, 0.75m, 35m),
            Purchase("FX-B11", 2023, 11, 15, 15, 0, 0, 3m, 61m, 1m, 34m),
            Purchase("FX-B12", 2023, 12, 15, 15, 0, 0, 4m, 62m, 1.25m, 34.25m),
            Purchase("FX-B13", 2024, 1, 15, 15, 0, 0, 1m, 60m, 0.5m, 34.5m),
            Purchase("FX-B14", 2024, 2, 15, 15, 0, 0, 2m, 61m, 0.75m, 34.75m),
            Purchase("FX-B15", 2024, 3, 15, 15, 0, 0, 3m, 62m, 1m, 35m),
            Purchase("FX-B16", 2024, 4, 15, 15, 0, 0, 4m, 60m, 1.25m, 34m),
            Purchase("FX-B17", 2024, 5, 15, 15, 0, 0, 1m, 61m, 0.5m, 34.25m),
            Purchase("FX-B18", 2024, 6, 15, 15, 0, 0, 2m, 62m, 0.75m, 34.5m),
            Purchase("FX-B19", 2024, 7, 15, 15, 0, 0, 3m, 60m, 1m, 34.75m),
            Purchase("FX-B20", 2024, 8, 15, 15, 0, 0, 4m, 61m, 1.25m, 35m),
            Purchase("FX-B21", 2024, 9, 15, 15, 0, 0, 1m, 62m, 0.5m, 34m),
        ];
        SaleTaxTransaction[] sales =
        [
            Sale("FX-S01", 2025, 1, 15, 14, 0, 0, 6m, 59m, 0.75m, 39m),
            Sale("FX-S02", 2025, 2, 12, 14, 0, 0, 11m, 60m, 1m, 39.25m),
            Sale("FX-S03", 2025, 2, 12, 14, 1, 0, 5m, 58m, 0.5m, 39.25m),
            Sale("FX-S04", 2025, 3, 12, 14, 0, 0, 13m, 59m, 1.25m, 39.5m),
            Sale("FX-S05", 2025, 4, 16, 14, 0, 0, 16m, 60m, 1.5m, 40m),
        ];

        var result = FifoRealizedGainCalculator.Calculate(purchases, sales);

        AssertClose(51m, result.Matches.Sum(match => match.MatchedQuantity));
        AssertClose(-78m, result.GrossDifferenceUsd);
        AssertClose(12560.25m, result.GrossDifferenceUah);
        AssertClose(22.5m, result.ExpensesUsd);
        AssertClose(800.875m, result.ExpensesUah);
        AssertClose(-100.5m, result.ProfitUsd);
        AssertClose(11759.375m, result.ProfitUah);
        Assert.True(result.ProfitUsd < 0m);
        Assert.True(result.ProfitUah > 0m);
        var holdings = FifoRealizedGainCalculator.CalculateHoldings(purchases, sales);
        AssertClose(-100.5m, holdings.ProfitUsd);
        AssertClose(11759.375m, holdings.ProfitUah);
    }

    [Fact]
    public void CalculateAppliesSplitToOpenLotsWithoutChangingTheirTotalCost()
    {
        PurchaseTaxLot[] purchases =
        [
            Purchase("SPLIT-B01", 2025, 1, 1, 12, 0, 0, 2m, 100m, 2m, 40m),
        ];
        StockSplitEvent[] splits =
        [
            new("SPLIT-E01", Utc(2025, 2, 1, 12, 0, 0), 5m, 1m),
        ];
        SaleTaxTransaction[] sales =
        [
            Sale("SPLIT-S01", 2025, 3, 1, 12, 0, 0, 10m, 22m, 1m, 41m),
        ];

        var result = FifoRealizedGainCalculator.Calculate(purchases, sales, splits);

        var match = Assert.Single(result.Matches);
        AssertClose(10m, match.MatchedQuantity);
        AssertClose(200m, match.PurchaseCostUsd);
        AssertClose(2m, match.PurchaseFeeUsd);
        AssertClose(220m, match.SaleProceedsUsd);
        AssertClose(17m, result.ProfitUsd);
        AssertClose(899m, result.ProfitUah);
    }

    [Fact]
    public void CalculateRejectsSaleThatExceedsAvailableQuantity()
    {
        PurchaseTaxLot[] purchases =
        [
            Purchase("OVER-B01", 2025, 1, 1, 12, 0, 0, 1m, 100m, 0m, 40m),
        ];
        SaleTaxTransaction[] sales =
        [
            Sale("OVER-S01", 2025, 1, 2, 12, 0, 0, 2m, 110m, 0m, 41m),
        ];

        var exception = Assert.Throws<InvalidOperationException>(
            () => FifoRealizedGainCalculator.Calculate(purchases, sales));

        Assert.Contains("exceeds the available FIFO quantity", exception.Message, StringComparison.Ordinal);
    }

    private static void AssertMatch(
        RealizedTaxLotMatch match,
        string purchaseLotId,
        string saleId,
        decimal quantity)
    {
        Assert.Equal(purchaseLotId, match.PurchaseLotId);
        Assert.Equal(saleId, match.SaleId);
        AssertClose(quantity, match.MatchedQuantity);
    }

    private static void AssertClose(decimal expected, decimal actual)
    {
        const decimal tolerance = 0.000001m;
        Assert.InRange(actual, expected - tolerance, expected + tolerance);
    }

    private static PurchaseTaxLot Purchase(
        string id,
        int year,
        int month,
        int day,
        int hour,
        int minute,
        int second,
        decimal quantity,
        decimal unitPriceUsd,
        decimal feeUsd,
        decimal usdToUahRate) =>
        new(id, Utc(year, month, day, hour, minute, second), quantity, unitPriceUsd, feeUsd, usdToUahRate);

    private static SaleTaxTransaction Sale(
        string id,
        int year,
        int month,
        int day,
        int hour,
        int minute,
        int second,
        decimal quantity,
        decimal unitPriceUsd,
        decimal feeUsd,
        decimal usdToUahRate) =>
        new(id, Utc(year, month, day, hour, minute, second), quantity, unitPriceUsd, feeUsd, usdToUahRate);

    private static DateTimeOffset Utc(
        int year,
        int month,
        int day,
        int hour,
        int minute,
        int second) =>
        new(year, month, day, hour, minute, second, TimeSpan.Zero);
}