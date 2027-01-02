using ZiApp.Application.Trading;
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

/// <param name="Closes">Oldest first. Only Mondays to Fridays.</param>
/// <param name="HttpStatus">Null when nothing answered.</param>
public sealed record MarketPriceResult(IReadOnlyList<MarketClose>? Closes, MarketPriceError? Error = null, int? HttpStatus = null);

/// <param name="Symbol">The name in the price source.</param>
/// <param name="PricesThrough">The newest stored price. Null without any.</param>
/// <param name="IsOld">People are told that this price is from an earlier day. Also true without any price.</param>
/// <param name="Error">Why the last update failed. Null when it worked.</param>
/// <param name="AskedAtUtc">The last request. Null when there was none in the kept time.</param>
public sealed record MarketPriceAsset(string Symbol, DateOnly? PricesThrough, bool IsOld, MarketPriceError? Error, DateTimeOffset? AskedAtUtc);

/// <param name="CheckedAtUtc">When the application last looked for missing prices. Null before the first time after a start.</param>
/// <param name="Requests">Every request of the last 30 days, also repeated ones.</param>
/// <param name="Failed">The requests among them that brought no prices.</param>
public sealed record MarketPriceState(DateTimeOffset? CheckedAtUtc, int Requests, int Failed, IReadOnlyList<MarketPriceAsset> Assets);

/// <param name="LastAnswers">The newest answer for each symbol.</param>
public sealed record MarketPriceSummary(int Requests, int Failed, IReadOnlyDictionary<string, MarketPriceAnswer> LastAnswers);

/// <summary>How a request ended. Failed means any of the three errors.</summary>
public enum MarketPriceOutcome { Received, Failed, Unavailable, UnknownSymbol, InvalidResponse }

/// <summary>Filters cover all pages.</summary>
public sealed record MarketPriceAnswerQuery
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? Symbol { get; init; }
    public MarketPriceOutcome? Outcome { get; init; }

    /// <summary>The first day in Kyiv.</summary>
    public DateOnly? From { get; init; }

    /// <summary>The last day in Kyiv.</summary>
    public DateOnly? To { get; init; }

    public bool IsValid => TradingValidation.IsPageValid(Page, PageSize) && (Outcome is not { } outcome || Enum.IsDefined(outcome))
        && Symbol is not { Length: > 40 } && !(From > To) && IsUsual(From) && IsUsual(To);

    public DateTimeOffset? Start => From is { } day ? Midnight(day) : null;

    /// <summary>The first moment after the last day.</summary>
    public DateTimeOffset? End => To is { } day ? Midnight(day.AddDays(1)) : null;

    private static bool IsUsual(DateOnly? day) => day is null or { Year: >= 2000 and < 9999 };

    private static DateTimeOffset Midnight(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local)).ToUniversalTime();
    }
}

/// <param name="Symbols">Every symbol with an answer, before the filters.</param>
/// <param name="Since">The oldest answer, before the filters. Null without any.</param>
public sealed record MarketPriceAnswers(IReadOnlyList<MarketPriceAnswer> Items, int Page, int PageSize, int TotalCount,
    IReadOnlyList<string> Symbols, DateTimeOffset? Since);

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

    /// <param name="keepFrom">Answers from before this time are deleted.</param>
    Task AddAnswerAsync(MarketPriceAnswer answer, DateTimeOffset keepFrom, CancellationToken cancellationToken);

    /// <param name="countFrom">Older answers are not counted.</param>
    Task<MarketPriceSummary> SummarizeAnswersAsync(DateTimeOffset countFrom, CancellationToken cancellationToken);

    /// <summary>The newest answers first.</summary>
    Task<MarketPriceAnswers> ListAnswersAsync(MarketPriceAnswerQuery query, CancellationToken cancellationToken);
}
