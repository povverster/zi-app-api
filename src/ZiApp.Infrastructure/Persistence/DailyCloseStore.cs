using Microsoft.EntityFrameworkCore;

using ZiApp.Application.MarketData;
using ZiApp.Domain.MarketData;

namespace ZiApp.Infrastructure.Persistence;

public sealed class DailyCloseStore(ApplicationDbContext db) : IDailyCloseStore
{
    public async Task<DailyClose> RecordAsync(DailyClose observation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        if (observation.InstrumentId is Guid id && !await db.Instruments.AnyAsync(
            x => x.Id == id && x.ExchangeCode == observation.Venue && x.CurrencyCode == observation.Currency, cancellationToken))
        {
            throw new ArgumentException("Instrument, venue and currency must match the security listing.", nameof(observation));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (observation.InstrumentId.HasValue)
        {
            // A provider symbol can be reused over time. Serialize assignments for this alias
            // so two concurrent imports cannot map it to different listings on the same day.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT pg_advisory_xact_lock(hashtext({observation.Source}), hashtext({observation.SourceSymbol}))
                """, cancellationToken);
            if (await db.Set<DailyClose>().AnyAsync(x => x.Series == CloseSeries.RawSecurity &&
                x.Source == observation.Source && x.SourceSymbol == observation.SourceSymbol &&
                x.Venue == observation.Venue && x.SessionDate == observation.SessionDate &&
                x.InstrumentId != observation.InstrumentId, cancellationToken))
            {
                throw new InvalidOperationException("This provider symbol already identifies another listing for the session.");
            }
        }

        // The unique index arbitrates concurrent deliveries, including null benchmark instrument IDs.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO daily_closes
                (id, series, instrument_id, venue, currency, source, source_symbol, session_date, closed_at_utc, revision, level)
            VALUES ({observation.Id}, {observation.Series.ToString()}, {observation.InstrumentId}, {observation.Venue},
                {observation.Currency}, {observation.Source}, {observation.SourceSymbol}, {observation.SessionDate},
                {observation.ClosedAtUtc}, {observation.Revision}, {observation.Level})
            ON CONFLICT (series, instrument_id, venue, source, session_date, revision) DO NOTHING
            """, cancellationToken);

        DailyClose saved = await Observations(observation.Series, observation.InstrumentId, observation.Venue,
            observation.Source, observation.SessionDate).SingleAsync(x => x.Revision == observation.Revision, cancellationToken);
        if (saved.Level != observation.Level || saved.ClosedAtUtc != observation.ClosedAtUtc ||
            saved.SourceSymbol != observation.SourceSymbol)
        {
            throw new InvalidOperationException("This source revision already has different data. Supply a new revision for a correction.");
        }

        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public Task<DailyClose?> FindLatestAsync(CloseSeries series, Guid? instrumentId, string venue,
        string source, DateOnly sessionDate, CancellationToken cancellationToken = default) =>
        Observations(series, instrumentId, venue.Trim().ToUpperInvariant(), source.Trim(), sessionDate)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(cancellationToken);

    private IQueryable<DailyClose> Observations(CloseSeries series, Guid? instrumentId, string venue,
        string source, DateOnly sessionDate) =>
        db.Set<DailyClose>().AsNoTracking().Where(x => x.Series == series && x.InstrumentId == instrumentId &&
            x.Venue == venue && x.Source == source && x.SessionDate == sessionDate);
}
