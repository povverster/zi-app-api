using ZiApp.Application.Security;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.ExchangeRates;

public sealed record PendingRateCount(int Pending);

// After is the last date the previous call finished, or null for the first call.
public sealed record ResolvePendingRatesInput(DateOnly? After);

// NextAfter is null when every date has been tried. Pending still includes trades on missing dates.
public sealed record ResolvePendingRatesResult(int Resolved, int Pending, DateOnly? NextAfter,
    IReadOnlyList<DateOnly> MissingDates);

public sealed record PendingRateTrades(bool IsArchived, IReadOnlyList<InvestmentTransaction> Trades);

public sealed record AttachedRates(int Resolved, int Pending);

public interface IPendingTradeRateRepository
{
    Task<int?> CountAsync(Guid ownerId, Guid portfolioId, CancellationToken cancellationToken);
    Task<PendingRateTrades?> FindAsync(Guid ownerId, Guid portfolioId, CancellationToken cancellationToken);
    Task<RateResult<AttachedRates>> AttachAsync(Guid ownerId, Guid portfolioId, IReadOnlyCollection<Guid> rateIds,
        DateTimeOffset resolvedAtUtc, CancellationToken cancellationToken);
}

public sealed class PendingTradeRateService(ICurrentAccount account, IPendingTradeRateRepository repository,
    ExchangeRateService rates, TimeProvider timeProvider)
{
    // One call stays short, so a browser can show progress and repeat it until NextAfter is null.
    public const int DatesPerCall = 10;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

    public async Task<RateResult<PendingRateCount>> CountAsync(Guid portfolioId, CancellationToken cancellationToken)
    {
        Guid? ownerId = await account.GetActiveAccountIdAsync(cancellationToken);
        if (ownerId is null) { return new(null, RateError.AccountUnavailable); }
        int? count = await repository.CountAsync(ownerId.Value, portfolioId, cancellationToken);
        return count is null ? new(null, RateError.NotFound) : new(new PendingRateCount(count.Value));
    }

    public async Task<RateResult<ResolvePendingRatesResult>> ResolveAsync(Guid portfolioId, DateOnly? after,
        CancellationToken cancellationToken)
    {
        Guid? ownerId = await account.GetActiveAccountIdAsync(cancellationToken);
        if (ownerId is null) { return new(null, RateError.AccountUnavailable); }
        var found = await repository.FindAsync(ownerId.Value, portfolioId, cancellationToken);
        if (found is null) { return new(null, RateError.NotFound); }
        if (found.IsArchived) { return new(null, RateError.Archived); }

        // A trade without a usable broker date has no date here and stays pending.
        var dates = found.Trades.Select(TradeRatePolicy.SelectDate).OfType<DateOnly>()
            .Where(date => after is null || date > after).Distinct().Order().ToList();
        List<Guid> rateIds = [];
        List<DateOnly> missing = [];
        int tried = 0;
        long started = timeProvider.GetTimestamp();
        // Never hold a portfolio lock while waiting for an external network call.
        while (tried < Math.Min(dates.Count, DatesPerCall)
            && (tried == 0 || timeProvider.GetElapsedTime(started) < TimeLimit))
        {
            var rate = await rates.GetOrFetchAsync(dates[tried], true, cancellationToken);
            if (rate.Error == RateError.UpstreamUnavailable)
            {
                // Keep the dates already found. The next call starts here and reports the failure.
                if (tried == 0) { return new(null, rate.Error); }
                break;
            }

            // One date that NBU cannot answer must not block all later dates.
            if (rate.Value is null) { missing.Add(dates[tried]); }
            else { rateIds.Add(rate.Value.Id); }
            tried++;
        }

        var attached = await repository.AttachAsync(ownerId.Value, portfolioId, rateIds,
            timeProvider.GetUtcNow(), cancellationToken);
        return attached.Value is null ? new(null, attached.Error)
            : new(new ResolvePendingRatesResult(attached.Value.Resolved, attached.Value.Pending,
                tried < dates.Count ? dates[tried - 1] : null, missing));
    }
}