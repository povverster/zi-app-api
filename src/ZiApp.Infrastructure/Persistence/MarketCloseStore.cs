using Microsoft.EntityFrameworkCore;

using ZiApp.Application.MarketData;
using ZiApp.Domain.MarketData;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Infrastructure.Persistence;

public sealed class MarketCloseStore(ApplicationDbContext db) : IMarketCloseStore
{
    private DbSet<MarketClose> Closes => db.Set<MarketClose>();
    private DbSet<MarketPriceAnswer> Answers => db.Set<MarketPriceAnswer>();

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

    public async Task AddAnswerAsync(MarketPriceAnswer answer, DateTimeOffset keepFrom, CancellationToken cancellationToken)
    {
        await Answers.Where(x => x.AskedAtUtc < keepFrom).ExecuteDeleteAsync(cancellationToken);
        Answers.Add(answer);
        await db.SaveChangesAsync(cancellationToken);
        db.Entry(answer).State = EntityState.Detached;
    }

    public async Task<MarketPriceSummary> SummarizeAnswersAsync(DateTimeOffset countFrom, CancellationToken cancellationToken)
    {
        var counts = await Answers.Where(x => x.AskedAtUtc >= countFrom).GroupBy(x => x.Error != null)
            .Select(group => new { Failed = group.Key, Count = group.Count() }).ToListAsync(cancellationToken);
        var last = await Answers.AsNoTracking().GroupBy(x => x.Symbol)
            .Select(group => group.OrderByDescending(x => x.AskedAtUtc).ThenByDescending(x => x.Id).First()).ToListAsync(cancellationToken);
        return new(counts.Sum(x => x.Count), counts.Where(x => x.Failed).Sum(x => x.Count), last.ToDictionary(x => x.Symbol));
    }

    public async Task<MarketPriceAnswers> ListAnswersAsync(MarketPriceAnswerQuery query, CancellationToken cancellationToken)
    {
        var symbols = await Answers.Select(x => x.Symbol).Distinct().OrderBy(x => x).ToListAsync(cancellationToken);
        var since = await Answers.MinAsync(x => (DateTimeOffset?)x.AskedAtUtc, cancellationToken);
        var found = Answers.AsNoTracking();
        if (query.Symbol is { Length: > 0 } symbol) { found = found.Where(x => x.Symbol == symbol); }
        if (query.Start is { } start) { found = found.Where(x => x.AskedAtUtc >= start); }
        if (query.End is { } end) { found = found.Where(x => x.AskedAtUtc < end); }
        found = query.Outcome switch
        {
            null => found,
            MarketPriceOutcome.Received => found.Where(x => x.Error == null),
            MarketPriceOutcome.Failed => found.Where(x => x.Error != null),
            MarketPriceOutcome.Unavailable => found.Where(x => x.Error == MarketPriceError.Unavailable),
            MarketPriceOutcome.UnknownSymbol => found.Where(x => x.Error == MarketPriceError.UnknownSymbol),
            _ => found.Where(x => x.Error == MarketPriceError.InvalidResponse),
        };
        int total = await found.CountAsync(cancellationToken);
        var items = await found.OrderByDescending(x => x.AskedAtUtc).ThenByDescending(x => x.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        return new(items, query.Page, query.PageSize, total, symbols, since);
    }
}
