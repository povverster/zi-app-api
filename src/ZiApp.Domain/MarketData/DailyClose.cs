using ZiApp.Domain.Common;

namespace ZiApp.Domain.MarketData;

public enum CloseSeries
{
    RawSecurity = 1,
    Sp500GrossTotalReturn = 2,
    Sp500Price = 3,
    SplitAdjustedSecurity = 4,
    DividendAdjustedSecurity = 5,
}

/// <summary>A provider's immutable revision of one regular-session USD observation.</summary>
public sealed class DailyClose
{
    private DailyClose() { }

    public DailyClose(CloseSeries series, Guid? instrumentId, string venue, string currency,
        string source, string sourceSymbol, DateOnly sessionDate, DateTimeOffset closedAt,
        int revision, decimal level)
    {
        Series = DomainGuard.DefinedEnum(series, nameof(series));
        if (series is CloseSeries.SplitAdjustedSecurity or CloseSeries.DividendAdjustedSecurity)
        {
            throw new ArgumentException("As-traded security closes are required for split-aware positions.", nameof(series));
        }

        if ((series == CloseSeries.RawSecurity) != instrumentId.HasValue || instrumentId == Guid.Empty)
        {
            throw new ArgumentException("A raw security close requires an instrument. Index levels have no instrument.", nameof(instrumentId));
        }

        if (!string.Equals(currency, "USD", StringComparison.Ordinal))
        {
            throw new ArgumentException("This store accepts USD observations.", nameof(currency));
        }

        ClosedAtUtc = closedAt.ToUniversalTime();
        if (sessionDate == default || DateOnly.FromDateTime(ClosedAtUtc.UtcDateTime) != sessionDate ||
            ClosedAtUtc.Ticks % TimeSpan.TicksPerMicrosecond != 0)
        {
            throw new ArgumentException("Supply the US session date and a close instant representable to microseconds.", nameof(closedAt));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        if (level < 0m || (series != CloseSeries.RawSecurity && level == 0m) ||
            level >= 10_000_000_000_000_000m || decimal.Round(level, 12) != level)
        {
            throw new ArgumentOutOfRangeException(nameof(level), "Supply an exact numeric(28,12) close. Index levels must be positive.");
        }

        Id = Guid.CreateVersion7();
        InstrumentId = instrumentId;
        Venue = DomainGuard.RequiredText(venue, 32, nameof(venue)).ToUpperInvariant();
        Source = DomainGuard.RequiredText(source, 100, nameof(source));
        SourceSymbol = DomainGuard.RequiredText(sourceSymbol, 100, nameof(sourceSymbol));
        Currency = currency;
        SessionDate = sessionDate;
        Revision = revision;
        Level = level;
    }

    public Guid Id { get; private set; }
    public CloseSeries Series { get; private set; }
    public Guid? InstrumentId { get; private set; }
    public string Venue { get; private set; } = null!;
    public string Currency { get; private set; } = null!;
    public string Source { get; private set; } = null!;
    public string SourceSymbol { get; private set; } = null!;
    public DateOnly SessionDate { get; private set; }
    public DateTimeOffset ClosedAtUtc { get; private set; }
    public int Revision { get; private set; }
    public decimal Level { get; private set; }
}
