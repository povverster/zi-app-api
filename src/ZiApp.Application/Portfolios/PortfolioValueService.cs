using ZiApp.Application.Ledger;
using ZiApp.Application.MarketData;
using ZiApp.Application.Security;

namespace ZiApp.Application.Portfolios;

public interface IPortfolioValueRepository
{
    /// <param name="portfolioId">Null for every portfolio that is not archived.</param>
    /// <returns>Null when the owner has no such portfolio.</returns>
    Task<IReadOnlyList<PortfolioLedger>?> LoadAsync(Guid owner, Guid? portfolioId, CancellationToken cancellationToken);
}

public sealed class PortfolioValueService(ICurrentAccount account, IPortfolioValueRepository repository, IMarketCloseStore store,
    MarketPriceRequests requests, TimeProvider clock)
{
    private const string IndexName = "S&P 500";

    public async Task<LedgerResult<PortfolioValue>> GetAsync(Guid? portfolioId, DayPeriod? period, CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not { } owner) { return new(null, LedgerError.AccountUnavailable); }
        if (await repository.LoadAsync(owner, portfolioId, cancellationToken) is not { } ledgers) { return new(null, LedgerError.NotFound); }
        var trades = ledgers.SelectMany(item => item.Trades).ToList();
        if (ledgers.Any(item => item.Portfolio.BaseCurrencyCode != "USD") || trades.Any(item => item.Instrument.CurrencyCode != "USD"))
        {
            return new(null, LedgerError.UnsupportedCurrency);
        }

        var starts = trades.Select(item => item.ExecutedAtUtc)
            .Concat(ledgers.SelectMany(item => item.Cash?.Movements ?? []).Select(item => item.EffectiveAtUtc)).ToList();
        var symbols = trades.Select(item => MarketSymbol.Of(item.Instrument.Symbol)).Append(MarketSymbol.Index).Distinct().ToList();
        // The price of a first day can be from before a weekend or a holiday.
        var prices = new MarketPrices(starts.Count == 0 ? []
            : await store.GetAsync(symbols, DateOnly.FromDateTime(starts.Min().UtcDateTime).AddDays(-10), cancellationToken));
        try
        {
            var now = clock.GetUtcNow();
            var value = new PortfolioValuation(ledgers, prices, now).Calculate(period, portfolioId is null, cancellationToken);
            var absent = starts.Count == 0 ? [] : symbols.Where(item => !prices.Has(item)).ToList();
            var used = value.Now.Assets.Select(item => (Name: item.Symbol, Symbol: MarketSymbol.Of(item.Symbol))).ToList();
            if (value.Points.Count > 0) { used.Add((IndexName, MarketSymbol.Index)); }
            return new(value with
            {
                Updating = requests.Request(absent),
                MissingPrices = value.Points.Count > 0 && absent.Contains(MarketSymbol.Index) ? [.. value.MissingPrices, IndexName] : value.MissingPrices,
                OldPrices = value.OldPrices.Union(used.Where(item => prices.Newest(item.Symbol) is { } newest
                        && MarketPriceService.IsOld(newest, requests.ErrorOf(item.Symbol), now))
                    .Select(item => new OldPrice(item.Name, prices.Newest(item.Symbol)!.Value))).ToList(),
            });
        }
        catch (OverflowException) { return new(null, LedgerError.ArithmeticNotRepresentable); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return new(null, LedgerError.InvalidLedger); }
    }
}
