using Microsoft.EntityFrameworkCore;

using ZiApp.Application.MarketData;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence;

public sealed class MarketCloseStore(ApplicationDbContext db) : IMarketCloseStore
{
    private DbSet<MarketClose> Closes => db.Set<MarketClose>();

    public async Task<IReadOnlyList<MarketPriceNeed>> FindNeedsAsync(CancellationToken cancellationToken)
    {
        var traded = await db.InvestmentTransactions.Where(x => !x.IsSuperseded && x.Instrument.CurrencyCode == "USD")
            .GroupBy(x => x.Instrument.Symbol).Select(group => new { Symbol = group.Key, First = group.Min(x => x.ExecutedAtUtc) })
            .OrderBy(x => x.Symbol).ToListAsync(cancellationToken);
        var moved = await db.Set<PortfolioCashMovement>().MinAsync(x => (DateTimeOffset?)x.EffectiveAtUtc, cancellationToken);
        var needs = traded.Select(x => (Symbol: MarketSymbol.Of(x.Symbol), x.First)).ToList();
        var starts = needs.Select(x => x.First).Concat(moved is { } at ? [at] : []).ToList();
        if (starts.Count == 0) { return []; }
        needs.Insert(0, (MarketSymbol.Index, starts.Min()));

        var symbols = needs.Select(x => x.Symbol).ToArray();
        var stored = await Closes.Where(x => symbols.Contains(x.Symbol)).GroupBy(x => x.Symbol)
            .Select(group => new { Symbol = group.Key, From = group.Min(x => x.Day), To = group.Max(x => x.Day) })
            .ToDictionaryAsync(x => x.Symbol, cancellationToken);
        return needs.Select(need =>
        {
            var known = stored.GetValueOrDefault(need.Symbol);
            return new MarketPriceNeed(need.Symbol, DateOnly.FromDateTime(need.First.UtcDateTime), known?.From, known?.To);
        }).ToList();
    }

    public async Task<IReadOnlyList<MarketClose>> GetAsync(IReadOnlyCollection<string> symbols, DateOnly from, CancellationToken cancellationToken) =>
        await Closes.AsNoTracking().Where(x => symbols.Contains(x.Symbol) && x.Day >= from)
            .OrderBy(x => x.Symbol).ThenBy(x => x.Day).ToListAsync(cancellationToken);

    public async Task SaveAsync(string symbol, IReadOnlyList<MarketClose> closes, bool replaceAll, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (replaceAll) { await Closes.Where(x => x.Symbol == symbol).ExecuteDeleteAsync(cancellationToken); }
        var days = closes.Select(x => x.Day).ToArray();
        var prices = closes.Select(x => x.CloseUsd).ToArray();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO market_closes (symbol, day, close_usd)
            SELECT {symbol}, item.day, item.price FROM unnest({days}, {prices}) AS item(day, price)
            ON CONFLICT (symbol, day) DO UPDATE SET close_usd = excluded.close_usd
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
