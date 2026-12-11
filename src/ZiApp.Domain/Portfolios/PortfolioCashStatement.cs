namespace ZiApp.Domain.Portfolios;

public enum CashMovementKind { Deposit = 1, Withdrawal, NetDividend }

public sealed class PortfolioCashStatement
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid PortfolioId { get; init; }
    public required int Revision { get; init; }
    public required DateTimeOffset OpeningAtUtc { get; init; }
    public required decimal OpeningUsd { get; init; }
    public DateTimeOffset? FlowsConfirmedThroughUtc { get; init; }
    public DateTimeOffset? DividendsConfirmedThroughUtc { get; init; }
    public List<PortfolioCashMovement> Movements { get; } = [];
}

public sealed class PortfolioCashMovement
{
    public required Guid StatementId { get; init; }
    public required int Line { get; init; }
    public required CashMovementKind Kind { get; init; }
    public required decimal AmountUsd { get; init; }
    public required string EffectiveAtOriginal { get; init; }
    public required DateTimeOffset EffectiveAtUtc { get; init; }
    public Guid? InstrumentId { get; init; }
}
