using ZiApp.Application.Ledger;
using ZiApp.Application.Trading;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Application.Portfolios;

/// <param name="DeductedUsd">A deposit fee or withheld tax that <paramref name="AmountUsd"/> no longer contains.</param>
/// <param name="BrokerOperationIds">Set only by an import. Send it back unchanged.</param>
public sealed record CashMovementInput(CashMovementKind Kind, string AmountUsd, string EffectiveAt, Guid? InstrumentId = null,
    string? DeductedUsd = null, string? BrokerOperationIds = null);
public sealed record CashStatementInput(int? ExpectedRevision, string OpeningAt, string OpeningUsd,
    string? FlowsConfirmedThrough, string? DividendsConfirmedThrough, IReadOnlyList<CashMovementInput> Movements);
/// <param name="Symbol">The asset of a dividend, only for reading.</param>
public sealed record CashMovementDetails(CashMovementKind Kind, string AmountUsd, string EffectiveAtOriginal,
    DateTimeOffset EffectiveAtUtc, Guid? InstrumentId, string DeductedUsd, string? BrokerOperationIds, string? Symbol = null)
{
    public static CashMovementDetails From(PortfolioCashMovement movement)
    {
        ArgumentNullException.ThrowIfNull(movement);
        return new(movement.Kind, LedgerDecimal.Format(movement.AmountUsd), movement.EffectiveAtOriginal, movement.EffectiveAtUtc,
            movement.InstrumentId, LedgerDecimal.Format(movement.DeductedUsd), movement.BrokerOperationIds);
    }
}

public sealed record CashStatementDetails(int Revision, DateTimeOffset? OpeningAtUtc, string? OpeningUsd,
    DateTimeOffset? FlowsConfirmedThroughUtc, DateTimeOffset? DividendsConfirmedThroughUtc,
    IReadOnlyList<CashMovementDetails> Movements)
{
    public static CashStatementDetails From(PortfolioCashStatement? statement) => statement is null
        ? new(0, null, null, null, null, [])
        : new(statement.Revision, statement.OpeningAtUtc, LedgerDecimal.Format(statement.OpeningUsd),
            statement.FlowsConfirmedThroughUtc, statement.DividendsConfirmedThroughUtc,
            statement.Movements.OrderBy(x => x.Line).Select(CashMovementDetails.From).ToList());
}

public enum CashError { NotFound, Archived, StaleRevision, InvalidInput }
public sealed record CashResult(CashStatementDetails? Value, CashError? Error = null);

public interface IPortfolioCashRepository
{
    Task<CashResult> GetAsync(Guid owner, Guid portfolioId, int? revision, CancellationToken cancellationToken);
    Task<CashResult> SaveAsync(Guid owner, Guid portfolioId, CashStatementInput input, CancellationToken cancellationToken);

    /// <summary>Returns null when the owner has no such portfolio.</summary>
    Task<DividendOverview?> GetDividendsAsync(Guid owner, Guid portfolioId, DayPeriod? period, CancellationToken cancellationToken);

    /// <summary>One entry per dividend whose NBU rate is not stored yet. Returns null when the owner has no such portfolio.</summary>
    Task<IReadOnlyList<DateOnly>?> GetDividendDaysWithoutRateAsync(Guid owner, Guid portfolioId, CancellationToken cancellationToken);
}

public static class CashStatementBuilder
{
    public const int MaximumOperationIds = 1000;

    public static PortfolioCashStatement? Build(Guid portfolioId, CashStatementInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.ExpectedRevision is null or < 0 or int.MaxValue || input.Movements is null ||
            !TradingValidation.TryAmount(input.OpeningUsd, true, out decimal openingUsd) ||
            !TradingValidation.TryInstant(input.OpeningAt, out var openingAt) ||
            !TryCoverage(input.FlowsConfirmedThrough, openingAt, out var flows) ||
            !TryCoverage(input.DividendsConfirmedThrough, openingAt, out var dividends))
        {
            return null;
        }

        var statement = new PortfolioCashStatement
        {
            PortfolioId = portfolioId, Revision = input.ExpectedRevision.Value + 1,
            OpeningAtUtc = openingAt, OpeningUsd = openingUsd,
            FlowsConfirmedThroughUtc = flows, DividendsConfirmedThroughUtc = dividends,
        };
        foreach (var item in input.Movements)
        {
            if (item is null || !Enum.IsDefined(item.Kind) || item.InstrumentId == Guid.Empty ||
                (item.InstrumentId.HasValue && item.Kind != CashMovementKind.NetDividend) ||
                !TradingValidation.TryInstant(item.EffectiveAt, out var instant) || instant <= openingAt ||
                !TryAmounts(item, out decimal amount, out decimal deducted))
            {
                return null;
            }

            statement.Movements.Add(new PortfolioCashMovement
            {
                StatementId = statement.Id, Line = statement.Movements.Count + 1, Kind = item.Kind,
                EffectiveAtOriginal = item.EffectiveAt, EffectiveAtUtc = instant, AmountUsd = amount,
                InstrumentId = item.InstrumentId, DeductedUsd = deducted, BrokerOperationIds = item.BrokerOperationIds,
            });
        }

        return statement;
    }

    // Only the broker can take a dividend back or refund its tax, so a movement entered by hand stays positive.
    private static bool TryAmounts(CashMovementInput item, out decimal amount, out decimal deducted)
    {
        bool imported = item.BrokerOperationIds is not null;
        bool signed = imported && item.Kind == CashMovementKind.NetDividend;
        deducted = 0m;
        return TrySigned(item.AmountUsd, signed, out amount) && amount != 0m
            && (item.DeductedUsd is null || TrySigned(item.DeductedUsd, signed, out deducted))
            && (deducted == 0m || item.Kind is CashMovementKind.Deposit or CashMovementKind.NetDividend)
            && (!imported || TradingValidation.IsTextValid(item.BrokerOperationIds, MaximumOperationIds));
    }

    private static bool TrySigned(string? text, bool signed, out decimal value)
    {
        bool negative = signed && text?.StartsWith('-') == true;
        bool valid = TradingValidation.TryAmount(negative ? text![1..] : text, true, out value);
        if (negative) { value = -value; }
        return valid;
    }

    private static bool TryCoverage(string? text, DateTimeOffset opening, out DateTimeOffset? through)
    {
        through = null;
        if (text is null) { return true; }
        if (!TradingValidation.TryInstant(text, out var instant) || instant < opening) { return false; }
        through = instant;
        return true;
    }
}
