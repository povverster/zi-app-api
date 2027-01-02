namespace ZiApp.Domain.MarketData;

/// <summary>
/// The closing price of one day, as the price source shows it now. The source adjusts old prices for later splits,
/// so a split replaces them. See docs/market-prices/freedom24-prices.md.
/// </summary>
public sealed class MarketClose
{
    /// <summary>The name in the price source, such as DEMO.US. Prices belong to it and not to a catalog asset.</summary>
    public required string Symbol { get; init; }
    public required DateOnly Day { get; init; }
    public required decimal CloseUsd { get; init; }
}
