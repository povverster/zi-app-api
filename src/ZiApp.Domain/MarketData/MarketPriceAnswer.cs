namespace ZiApp.Domain.MarketData;

public enum MarketPriceError { Unavailable, UnknownSymbol, InvalidResponse }

/// <summary>One request to the price source and how it ended. Names no account or portfolio.</summary>
public sealed class MarketPriceAnswer
{
    public required Guid Id { get; init; }

    /// <summary>The name in the price source, such as DEMO.US.</summary>
    public required string Symbol { get; init; }
    public required DateTimeOffset AskedAtUtc { get; init; }

    /// <summary>The request was for the prices since this day.</summary>
    public required DateOnly FromDay { get; init; }
    public required int Milliseconds { get; init; }

    /// <summary>Null when nothing answered.</summary>
    public int? HttpStatus { get; init; }

    /// <summary>Null when the prices arrived.</summary>
    public MarketPriceError? Error { get; init; }

    /// <summary>The number of trading days with a price.</summary>
    public required int Days { get; init; }
}
