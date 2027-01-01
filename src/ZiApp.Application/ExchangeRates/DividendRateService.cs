using ZiApp.Application.Portfolios;
using ZiApp.Application.Security;

namespace ZiApp.Application.ExchangeRates;

/// <summary>Gets the NBU rates that dividends need. The rates are shared public data, so the portfolio itself never changes.</summary>
public sealed class DividendRateService(ICurrentAccount account, IPortfolioCashRepository repository, ExchangeRateService rates)
{
    public async Task<RateResult<PendingRateCount>> CountAsync(Guid portfolioId, CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not { } ownerId) { return new(null, RateError.AccountUnavailable); }
        var days = await repository.GetDividendDaysWithoutRateAsync(ownerId, portfolioId, cancellationToken);
        return days is null ? new(null, RateError.NotFound) : new(new PendingRateCount(days.Count));
    }

    public async Task<RateResult<ResolvePendingRatesResult>> ResolveAsync(Guid portfolioId, DateOnly? after,
        CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not { } ownerId) { return new(null, RateError.AccountUnavailable); }
        var days = await repository.GetDividendDaysWithoutRateAsync(ownerId, portfolioId, cancellationToken);
        if (days is null) { return new(null, RateError.NotFound); }
        var fetched = await rates.FetchDatesAsync(days, after, cancellationToken);
        if (fetched.Value is null) { return new(null, fetched.Error); }
        var left = await repository.GetDividendDaysWithoutRateAsync(ownerId, portfolioId, cancellationToken);
        return left is null ? new(null, RateError.NotFound)
            : new(new ResolvePendingRatesResult(Math.Max(0, days.Count - left.Count), left.Count, fetched.Value.NextAfter, fetched.Value.MissingDates));
    }
}
