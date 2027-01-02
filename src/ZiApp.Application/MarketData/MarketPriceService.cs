using ZiApp.Domain.MarketData;

namespace ZiApp.Application.MarketData;

/// <param name="Error">Null when the prices arrived.</param>
public sealed record MarketPriceUpdate(string Symbol, MarketPriceError? Error);

/// <param name="Symbol">The name in the price source.</param>
/// <param name="Reason">Why the last update failed.</param>
/// <param name="PricesThrough">The newest stored price. Null without any.</param>
public sealed record MarketPriceProblem(string Symbol, MarketPriceError Reason, DateOnly? PricesThrough);

/// <summary>Brings the stored closing prices up to date. Only symbols and dates leave the application.</summary>
public sealed class MarketPriceService(IMarketCloseStore store, IMarketPriceClient client, MarketPriceRequests requests, TimeProvider clock)
{
    // A few days back, because a price from before a weekend or a holiday can be the newest one.
    private const int DaysBefore = 10;
    // The source corrects its newest prices by a few cents. A split changes them much more.
    private const decimal MaximumCorrection = 0.01m;
    // A long weekend, and one day that the source misses.
    private const int UsualAge = 4;
    private const int MaximumFailures = 3;
    private static readonly TimeSpan BetweenRequests = TimeSpan.FromSeconds(1);
    // The source refuses some requests and answers the next one. After these repeats the next round continues.
    private static readonly TimeSpan[] BeforeRepeats = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(18)];
    private static readonly TimeSpan AfterUnavailable = TimeSpan.FromMinutes(14);
    private static readonly TimeSpan AfterNothingNew = TimeSpan.FromHours(3);
    private static readonly TimeSpan KeepAnswers = TimeSpan.FromDays(90);
    private static readonly TimeSpan CountAnswers = TimeSpan.FromDays(30);
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>The last Monday to Friday whose trading has ended, with an hour for the final price. It can be a holiday.</summary>
    public static DateOnly LastFinishedDay(DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, NewYork);
        var day = DateOnly.FromDateTime(local.DateTime);
        if (local.Hour < 17) { day = day.AddDays(-1); }
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) { day = day.AddDays(-1); }
        return day;
    }

    /// <summary>Whether people must know that the newest price is from an earlier day.</summary>
    /// <param name="error">Why the last update failed.</param>
    public static bool IsOld(DateOnly newest, MarketPriceError? error, DateTimeOffset now)
    {
        var last = LastFinishedDay(now);
        return newest < (error is null ? last.AddDays(-UsualAge) : last);
    }

    /// <summary>Assets whose prices could not be loaded, for administrators. Names no account or portfolio.</summary>
    public async Task<IReadOnlyList<MarketPriceProblem>> FindProblemsAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        // The source can also have no newer price because nobody trades the asset any more. Nothing can be done about that.
        return (await store.FindNeedsAsync(cancellationToken))
            .Where(need => requests.ErrorOf(need.Symbol) is { } error && (need.StoredTo is not { } newest || IsOld(newest, error, now)))
            .Select(need => new MarketPriceProblem(need.Symbol, requests.ErrorOf(need.Symbol)!.Value, need.StoredTo)).ToList();
    }

    /// <summary>Every traded asset with its newest price and how the last update ended, for administrators.</summary>
    public async Task<MarketPriceState> GetStateAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var needs = await store.FindNeedsAsync(cancellationToken);
        var answers = await store.SummarizeAnswersAsync(now - CountAnswers, cancellationToken);
        var assets = needs.Select(need =>
        {
            var last = answers.LastAnswers.GetValueOrDefault(need.Symbol);
            // The source is not asked for every asset when it is not available at all. After a restart only the answers are known.
            var error = requests.ErrorOf(need.Symbol) ?? last?.Error;
            return new MarketPriceAsset(need.Symbol, need.StoredTo, need.StoredTo is not { } newest || IsOld(newest, error, now), error, last?.AskedAtUtc);
        });
        return new(requests.CheckedAtUtc, answers.Requests, answers.Failed, assets.ToList());
    }

    /// <returns>Null when the query is not valid.</returns>
    public async Task<MarketPriceAnswers?> ListAnswersAsync(MarketPriceAnswerQuery query, CancellationToken cancellationToken) =>
        query.IsValid ? await store.ListAnswersAsync(query, cancellationToken) : null;

    /// <returns>One entry for every symbol that the source was asked for.</returns>
    public async Task<IReadOnlyList<MarketPriceUpdate>> UpdateAsync(CancellationToken cancellationToken)
    {
        requests.Checked();
        var last = LastFinishedDay(clock.GetUtcNow());
        var updates = new List<MarketPriceUpdate>();
        int failures = 0;
        foreach (var need in await store.FindNeedsAsync(cancellationToken))
        {
            bool early = need.StoredFrom is null || need.StoredFrom > need.FirstDay;
            if ((!early && need.StoredTo >= last) || !requests.MayTry(need.Symbol)) { continue; }
            if (failures == MaximumFailures)
            {
                // The source is not available at all. The next round asks for the rest.
                requests.Failed(need.Symbol, MarketPriceError.Unavailable, AfterUnavailable);
                continue;
            }

            if (updates.Count > 0) { await Task.Delay(BetweenRequests, clock, cancellationToken); }
            var error = await UpdateAsync(need, early, last, cancellationToken);
            updates.Add(new(need.Symbol, error));
            failures = error == MarketPriceError.Unavailable ? failures + 1 : 0;
        }

        return updates;
    }

    private async Task<MarketPriceError?> UpdateAsync(MarketPriceNeed need, bool early, DateOnly last, CancellationToken cancellationToken)
    {
        var start = need.FirstDay.AddDays(-DaysBefore);
        var from = early ? start : need.StoredTo!.Value.AddDays(-DaysBefore);
        var (closes, error, _) = await FetchAsync(need.Symbol, from, last, cancellationToken);
        bool replace = early;
        if (!early && error is null && closes is not null && WasAdjusted(await store.GetAsync([need.Symbol], from, cancellationToken), closes))
        {
            // The source changed its old prices after a split, so the stored ones are of no use any more.
            await Task.Delay(BetweenRequests, clock, cancellationToken);
            (closes, error, _) = await FetchAsync(need.Symbol, start, last, cancellationToken);
            replace = true;
        }

        if (closes is null || error is not null)
        {
            error ??= MarketPriceError.InvalidResponse;
            requests.Failed(need.Symbol, error.Value, error == MarketPriceError.Unavailable ? AfterUnavailable : AfterNothingNew);
            return error;
        }

        await store.SaveAsync(need.Symbol, closes, replace, cancellationToken);
        requests.Succeeded(need.Symbol);
        // On a holiday, and for an asset that is no longer traded, the newest price stays the same.
        if (closes[^1].Day < last || closes[0].Day > need.FirstDay) { requests.Pause(need.Symbol, AfterNothingNew); }
        return null;
    }

    private async Task<MarketPriceResult> FetchAsync(string symbol, DateOnly from, DateOnly last, CancellationToken cancellationToken)
    {
        var result = await AskAsync(symbol, from, last, cancellationToken);
        foreach (var pause in BeforeRepeats)
        {
            if (result.Error != MarketPriceError.Unavailable) { break; }
            await Task.Delay(pause, clock, cancellationToken);
            result = await AskAsync(symbol, from, last, cancellationToken);
        }

        return result;
    }

    private async Task<MarketPriceResult> AskAsync(string symbol, DateOnly from, DateOnly last, CancellationToken cancellationToken)
    {
        var askedAt = clock.GetUtcNow();
        long started = clock.GetTimestamp();
        var result = await client.FetchAsync(symbol, from, cancellationToken);
        int milliseconds = (int)clock.GetElapsedTime(started).TotalMilliseconds;
        // The price of a day that is not over yet still changes.
        var closes = result.Closes?.Where(item => item.Day >= from && item.Day <= last).ToList();
        result = result with { Closes = closes, Error = result.Error ?? (closes is { Count: > 0 } ? null : MarketPriceError.InvalidResponse) };
        await store.AddAnswerAsync(new()
        {
            Id = Guid.CreateVersion7(), Symbol = symbol, AskedAtUtc = askedAt, FromDay = from, Milliseconds = milliseconds,
            HttpStatus = result.HttpStatus, Error = result.Error, Days = closes?.Count ?? 0,
        }, askedAt - KeepAnswers, cancellationToken);
        return result;
    }

    private static bool WasAdjusted(IReadOnlyList<MarketClose> stored, IReadOnlyList<MarketClose> closes)
    {
        var known = stored.ToDictionary(item => item.Day, item => item.CloseUsd);
        return closes.Any(item => known.TryGetValue(item.Day, out decimal old) && Math.Abs(item.CloseUsd - old) > old * MaximumCorrection);
    }
}
