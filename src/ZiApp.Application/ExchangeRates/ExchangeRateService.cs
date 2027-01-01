using ZiApp.Application.Security;
using ZiApp.Domain.ExchangeRates;

namespace ZiApp.Application.ExchangeRates;

/// <param name="NextAfter">The last date that was tried, or null when every date has been tried.</param>
/// <param name="MissingDates">Dates for which NBU gave no usable rate.</param>
public sealed record FetchedRates(IReadOnlyList<Guid> RateIds, DateOnly? NextAfter, IReadOnlyList<DateOnly> MissingDates);

public sealed class ExchangeRateService(ICurrentAccount account, IExchangeRateRepository repository,
    INbuRateClient client, TimeProvider timeProvider)
{
    // One call stays short, so a browser can show progress and repeat it until NextAfter is null.
    public const int DatesPerCall = 10;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

    public async Task<RateResult<ExchangeRateDetails>> GetAsync(DateOnly date, bool fetch,
        CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is null)
        {
            return new(null, RateError.AccountUnavailable);
        }

        var result = await GetOrFetchAsync(date, fetch, cancellationToken);
        return result.Value is null ? new(null, result.Error) : new(ExchangeRateDetails.From(result.Value));
    }

    /// <summary>Gets the rates of the first dates after <paramref name="after"/>, oldest first.</summary>
    public async Task<RateResult<FetchedRates>> FetchDatesAsync(IEnumerable<DateOnly> dates, DateOnly? after,
        CancellationToken cancellationToken)
    {
        var due = dates.Where(date => after is null || date > after).Distinct().Order().ToList();
        List<Guid> rateIds = [];
        List<DateOnly> missing = [];
        int tried = 0;
        long started = timeProvider.GetTimestamp();
        while (tried < Math.Min(due.Count, DatesPerCall)
            && (tried == 0 || timeProvider.GetElapsedTime(started) < TimeLimit))
        {
            var rate = await GetOrFetchAsync(due[tried], true, cancellationToken);
            if (rate.Error == RateError.UpstreamUnavailable)
            {
                // Keep the dates already found. The next call starts here and reports the failure.
                if (tried == 0) { return new(null, rate.Error); }
                break;
            }

            // One date that NBU cannot answer must not block all later dates.
            if (rate.Value is null) { missing.Add(due[tried]); }
            else { rateIds.Add(rate.Value.Id); }
            tried++;
        }

        return new(new FetchedRates(rateIds, tried < due.Count ? due[tried - 1] : null, missing));
    }

    // Callers must authorize the owning resource before requesting a trade's rate.
    public async Task<RateResult<ExchangeRate>> GetOrFetchAsync(DateOnly date, bool fetch,
        CancellationToken cancellationToken)
    {
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        if (date < NbuRateSource.FirstUahDate || date > today)
        {
            return new(null, RateError.InvalidDate);
        }

        ExchangeRate? cached = await repository.FindAsync(date, cancellationToken);
        if (cached is not null)
        {
            return new(cached);
        }

        if (!fetch)
        {
            return new(null, RateError.NotFound);
        }

        var response = await client.FetchAsync(date, cancellationToken);
        return response.Value is null ? response : await repository.CacheAsync(response.Value, cancellationToken);
    }
}