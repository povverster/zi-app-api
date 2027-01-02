using System.Globalization;
using System.Linq.Expressions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

using Npgsql;

using ZiApp.Application.Portfolios;
using ZiApp.Application.Trading;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Transactions;

namespace ZiApp.Infrastructure.Persistence;

public sealed class TradingRepository(ApplicationDbContext db) : ITradingRepository
{
    public async Task<TradingPage<InstrumentDetails>> ListInstrumentsAsync(
        string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.Instruments.AsNoTracking();
        if (!string.IsNullOrEmpty(search))
        {
            string term = "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            query = query.Where(item => EF.Functions.ILike(item.Symbol, term, "\\")
                || EF.Functions.ILike(item.Name, term, "\\"));
        }

        int count = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(item => item.Symbol)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new(items.Select(InstrumentDetails.From).ToList(), page, pageSize, count);
    }

    public Task<Instrument?> FindInstrumentAsync(Guid id, CancellationToken cancellationToken) =>
        db.Instruments.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Instrument>> FindInstrumentsBySymbolAsync(
        IReadOnlyCollection<string> symbols, CancellationToken cancellationToken) =>
        await db.Instruments.AsNoTracking().Where(item => symbols.Contains(item.Symbol))
            .OrderBy(item => item.Symbol).ToListAsync(cancellationToken);

    public async Task<Instrument?> AddInstrumentsAsync(IReadOnlyCollection<Instrument> instruments, CancellationToken cancellationToken)
    {
        await using var transaction = await BeginCatalogChangeAsync(db, cancellationToken);
        if (await FindTakenAsync(db, instruments, cancellationToken) is { } conflict) { return conflict; }

        db.Instruments.AddRange(instruments);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<TradingResult<InstrumentDetails>> UpdateInstrumentAsync(
        Guid id, Action<Instrument> change, CancellationToken cancellationToken)
    {
        await using var transaction = await BeginCatalogChangeAsync(db, cancellationToken);
        var instrument = await db.Instruments.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (instrument is null) { return new(null, TradingError.NotFound); }

        change(instrument);
        if (await db.Instruments.AnyAsync(item => item.Id != id
            && (item.Symbol == instrument.Symbol || item.Isin != null && item.Isin == instrument.Isin), cancellationToken))
        {
            db.Entry(instrument).State = EntityState.Detached;
            return new(null, TradingError.Duplicate);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(InstrumentDetails.From(instrument));
    }

    // Catalog changes wait for each other, so a taken symbol or ISIN is found and named before saving.
    internal static async Task<IDbContextTransaction> BeginCatalogChangeAsync(ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('ziapp:instruments'))", cancellationToken);
        return transaction;
    }

    /// <summary>Returns the first new asset whose symbol or ISIN already exists. Call it inside a catalog change.</summary>
    internal static async Task<Instrument?> FindTakenAsync(
        ApplicationDbContext db, IReadOnlyCollection<Instrument> instruments, CancellationToken cancellationToken)
    {
        var symbols = instruments.Select(item => item.Symbol).ToArray();
        var isins = instruments.Where(item => item.Isin is not null).Select(item => item.Isin).ToArray();
        var taken = await db.Instruments.AsNoTracking()
            .Where(item => symbols.Contains(item.Symbol) || isins.Contains(item.Isin)).ToListAsync(cancellationToken);
        return instruments.FirstOrDefault(item => taken.Any(other => other.Symbol == item.Symbol
            || other.Isin is not null && other.Isin == item.Isin));
    }

    public async Task<TradeHistory?> ListTradesAsync(Guid ownerId, Guid portfolioId, TradeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!await OwnsAsync(ownerId, portfolioId, cancellationToken))
        {
            return null;
        }

        var all = db.InvestmentTransactions.AsNoTracking()
            .Where(item => item.PortfolioId == portfolioId && (query.IncludeSuperseded || !item.IsSuperseded))
            .Select(item => new TradeRow
            {
                Trade = item,
                Symbol = item.Instrument.Symbol,
                Amount = item.Quantity * item.UnitPriceUsd,
                Rate = item.ExchangeRate == null ? null : item.ExchangeRate.RateToUah,
            });
        // The broker's calendar date is the start of the recorded text, such as 2025-12-31T23:00:00-05:00.
        var months = await all.Select(row => new
        {
            Original = row.Trade.ExecutedAtOriginal == null ? null : row.Trade.ExecutedAtOriginal.Substring(0, 7),
            row.Trade.ExecutedAtUtc.Year,
            row.Trade.ExecutedAtUtc.Month,
        }).Distinct().ToListAsync(cancellationToken);
        var assets = await all.Select(row => new { row.Trade.InstrumentId, row.Symbol }).Distinct()
            .OrderBy(row => row.Symbol).ToListAsync(cancellationToken);

        var rows = all;
        if (query.InstrumentId is { } instrumentId) { rows = rows.Where(row => row.Trade.InstrumentId == instrumentId); }
        if (query.Side is { } side) { rows = rows.Where(row => row.Trade.Side == side); }
        if (query.From is { } from)
        {
            string text = from.ToString("O", CultureInfo.InvariantCulture);
            var utc = new DateTimeOffset(from, TimeOnly.MinValue, TimeSpan.Zero);
            rows = rows.Where(row => row.Trade.ExecutedAtOriginal == null ? row.Trade.ExecutedAtUtc >= utc
                : row.Trade.ExecutedAtOriginal.Substring(0, 10).CompareTo(text) >= 0);
        }

        if (query.To is { } to)
        {
            string text = to.ToString("O", CultureInfo.InvariantCulture);
            // The last moment that PostgreSQL can tell apart from the next day.
            var utc = new DateTimeOffset(to, TimeOnly.MaxValue, TimeSpan.Zero);
            rows = rows.Where(row => row.Trade.ExecutedAtOriginal == null ? row.Trade.ExecutedAtUtc <= utc
                : row.Trade.ExecutedAtOriginal.Substring(0, 10).CompareTo(text) <= 0);
        }

        int count = await rows.CountAsync(cancellationToken);
        var items = await Sorted(rows, query).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        return new(items.Select(row => new TradeListItem(row.Trade, row.Symbol, row.Rate)).ToList(),
            query.Page, query.PageSize, count,
            DayPeriod.Around(months.Select(row => DateOnly.TryParseExact(row.Original + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day) ? day : new(row.Year, row.Month, 1))).ToList(),
            assets.Select(row => new TradeAsset(row.InstrumentId, row.Symbol)).ToList());
    }

    private static IQueryable<TradeRow> Sorted(IQueryable<TradeRow> rows, TradeQuery query)
    {
        var sorted = query.Sort switch
        {
            TradeSort.Symbol => By(row => row.Symbol),
            TradeSort.Side => By(row => row.Trade.Side),
            TradeSort.Quantity => By(row => row.Trade.Quantity),
            TradeSort.Price => By(row => row.Trade.UnitPriceUsd),
            TradeSort.Amount => By(row => row.Amount),
            TradeSort.Fee => By(row => row.Trade.FeeUsd),
            TradeSort.Rate => By(row => row.Rate),
            _ => By(row => row.Trade.ExecutedAtUtc),
        };

        // Equal values show the newest trade first. Trades at the same instant keep their FIFO order.
        return query.Sort == TradeSort.Date && !query.Descending
            ? sorted.ThenBy(row => row.Trade.FifoOrderId).ThenBy(row => row.Trade.Id)
            : sorted.ThenByDescending(row => row.Trade.ExecutedAtUtc).ThenByDescending(row => row.Trade.FifoOrderId)
                .ThenByDescending(row => row.Trade.Id);

        IOrderedQueryable<TradeRow> By<TKey>(Expression<Func<TradeRow, TKey>> key) =>
            query.Descending ? rows.OrderByDescending(key) : rows.OrderBy(key);
    }

    private sealed record TradeRow
    {
        public required InvestmentTransaction Trade { get; init; }
        public required string Symbol { get; init; }
        public required decimal Amount { get; init; }
        public required decimal? Rate { get; init; }
    }

    public async Task<TradeDetails?> FindTradeAsync(Guid ownerId, Guid portfolioId, Guid tradeId, CancellationToken cancellationToken)
    {
        var trade = await db.InvestmentTransactions.AsNoTracking().SingleOrDefaultAsync(item =>
            item.Id == tradeId && item.PortfolioId == portfolioId && item.Portfolio.OwnerAccountId == ownerId,
            cancellationToken);
        return trade is null ? null : TradeDetails.From(trade);
    }

    public async Task<TradingPage<CorrectionDetails>?> ListCorrectionsAsync(Guid ownerId, Guid portfolioId,
        int page, int pageSize, CancellationToken cancellationToken)
    {
        if (!await OwnsAsync(ownerId, portfolioId, cancellationToken))
        {
            return null;
        }

        var query = db.TradeCorrections.AsNoTracking().Where(correction => db.InvestmentTransactions
            .Any(trade => trade.Id == correction.OriginalTradeId && trade.PortfolioId == portfolioId));
        int count = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new(items.Select(CorrectionDetails.From).ToList(), page, pageSize, count);
    }

    public async Task<TradingResult<TradeDetails>> MutateAsync(Guid ownerId, Guid portfolioId, Guid instrumentId,
        Func<TradeLedger, TradingResult<TradeMutation>> decide, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decide);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LedgerWriteLock.SharedAsync(db, cancellationToken);
        // Parameterized row lock serializes the entire ledger decision with other writes and archive updates.
        var portfolios = await db.Portfolios.FromSql(
            $"SELECT * FROM portfolios WHERE id = {portfolioId} AND owner_account_id = {ownerId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (portfolios.Count == 0)
        {
            return new(null, TradingError.NotFound);
        }

        var instrument = await FindInstrumentAsync(instrumentId, cancellationToken);
        var trades = await db.InvestmentTransactions.Where(item => item.PortfolioId == portfolioId).ToListAsync(cancellationToken);
        var instrumentIds = trades.Where(item => !item.IsSuperseded).Select(item => item.InstrumentId)
            .Append(instrumentId).Distinct().ToArray();
        var splits = await db.StockSplits.AsNoTracking().Where(item => instrumentIds.Contains(item.InstrumentId) && !item.IsSuperseded)
            .ToListAsync(cancellationToken);
        var decision = decide(new TradeLedger(portfolios[0], instrument, trades, splits));
        if (decision.Value is not { } mutation)
        {
            return new(null, decision.Error);
        }

        try
        {
            if (mutation.Original is not null)
            {
                // Release the active broker-ID reservation before inserting the replacement, within the same transaction.
                mutation.Original.Supersede();
                await db.SaveChangesAsync(cancellationToken);
            }

            db.InvestmentTransactions.Add(mutation.Replacement);
            if (mutation.Correction is not null)
            {
                db.TradeCorrections.Add(mutation.Correction);
            }

            await db.SaveChangesAsync(cancellationToken);
            await db.Entry(mutation.Replacement).ReloadAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(TradeDetails.From(mutation.Replacement));
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "ux_investment_transactions_portfolio_broker_id",
        })
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return new(null, TradingError.Duplicate);
        }
    }

    private Task<bool> OwnsAsync(Guid ownerId, Guid portfolioId, CancellationToken cancellationToken) =>
        db.Portfolios.AnyAsync(item => item.Id == portfolioId && item.OwnerAccountId == ownerId, cancellationToken);
}