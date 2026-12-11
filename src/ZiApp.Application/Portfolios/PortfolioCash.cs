using ZiApp.Application.Ledger;
using ZiApp.Application.Trading;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Application.Portfolios;

public sealed record CashMovementInput(CashMovementKind Kind, string AmountUsd, string EffectiveAt, Guid? InstrumentId = null);
public sealed record CashStatementInput(int? ExpectedRevision, string OpeningAt, string OpeningUsd,
    string? FlowsConfirmedThrough, string? DividendsConfirmedThrough, IReadOnlyList<CashMovementInput> Movements);
public sealed record CashMovementDetails(CashMovementKind Kind, string AmountUsd, string EffectiveAtOriginal,
    DateTimeOffset EffectiveAtUtc, Guid? InstrumentId);
public sealed record CashStatementDetails(int Revision, DateTimeOffset? OpeningAtUtc, string? OpeningUsd,
    DateTimeOffset? FlowsConfirmedThroughUtc, DateTimeOffset? DividendsConfirmedThroughUtc,
    IReadOnlyList<CashMovementDetails> Movements)
{
    public static CashStatementDetails From(PortfolioCashStatement? statement) => statement is null
        ? new(0, null, null, null, null, [])
        : new(statement.Revision, statement.OpeningAtUtc, LedgerDecimal.Format(statement.OpeningUsd),
            statement.FlowsConfirmedThroughUtc, statement.DividendsConfirmedThroughUtc,
            statement.Movements.OrderBy(x => x.Line).Select(x => new CashMovementDetails(x.Kind,
                LedgerDecimal.Format(x.AmountUsd), x.EffectiveAtOriginal, x.EffectiveAtUtc, x.InstrumentId)).ToList());
}

public enum CashError { NotFound, Archived, StaleRevision, InvalidInput }
public sealed record CashResult(CashStatementDetails? Value, CashError? Error = null);

public interface IPortfolioCashRepository
{
    Task<CashResult> GetAsync(Guid owner, Guid portfolioId, int? revision, CancellationToken cancellationToken);
    Task<CashResult> SaveAsync(Guid owner, Guid portfolioId, CashStatementInput input, CancellationToken cancellationToken);
}

public static class CashStatementBuilder
{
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
                !TradingValidation.TryAmount(item.AmountUsd, false, out decimal amount))
            {
                return null;
            }

            statement.Movements.Add(new PortfolioCashMovement
            {
                StatementId = statement.Id, Line = statement.Movements.Count + 1, Kind = item.Kind,
                EffectiveAtOriginal = item.EffectiveAt, EffectiveAtUtc = instant, AmountUsd = amount,
                InstrumentId = item.InstrumentId,
            });
        }

        return statement;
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
