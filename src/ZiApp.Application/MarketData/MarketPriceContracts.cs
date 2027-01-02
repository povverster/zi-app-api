using ZiApp.Domain.MarketData;

namespace ZiApp.Application.MarketData;

/// <summary>The names that the price source uses.</summary>
public static class MarketSymbol
{
    /// <summary>The S&amp;P 500 without dividends, the same index that people type into their balance records.</summary>
    public const string Index = "SP500.IDX";

    /// <param name="symbol">A catalog symbol, such as DEMO. The catalog has only assets of US exchanges.</param>
    public static string Of(string symbol) => symbol + ".US";
}

/// <param name="FirstDay">The first day that needs a price.</param>
/// <param name="StoredFrom">The first day with a stored price. Null without any.</param>
/// <param name="StoredTo">The last day with a stored price.</param>
public sealed record MarketPriceNeed(string Symbol, DateOnly FirstDay, DateOnly? StoredFrom, DateOnly? StoredTo);

public enum MarketPriceError { Unavailable, UnknownSymbol, InvalidResponse }

/// <param name="Closes">Oldest first. Only Mondays to Fridays.</param>
public sealed record MarketPriceResult(IReadOnlyList<MarketClose>? Closes, MarketPriceError? Error = null);

public interface IMarketPriceClient
{
    /// <summary>Asks for one symbol, because one unknown symbol would fail a request for several.</summary>
    Task<MarketPriceResult> FetchAsync(string symbol, DateOnly from, CancellationToken cancellationToken);
}

public interface IMarketCloseStore
{
    /// <summary>Every asset that was ever traded and the index. Names no account or portfolio.</summary>
    Task<IReadOnlyList<MarketPriceNeed>> FindNeedsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<MarketClose>> GetAsync(IReadOnlyCollection<string> symbols, DateOnly from, CancellationToken cancellationToken);

    /// <param name="replaceAll">Deletes every older price of the symbol first.</param>
    Task SaveAsync(string symbol, IReadOnlyList<MarketClose> closes, bool replaceAll, CancellationToken cancellationToken);
}
