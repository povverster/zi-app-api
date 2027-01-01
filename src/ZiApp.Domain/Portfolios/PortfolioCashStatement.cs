namespace ZiApp.Domain.Portfolios;

public enum CashMovementKind { Deposit = 1, Withdrawal, NetDividend, Fee }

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

    /// <summary>What the account received or paid. Only a dividend can be negative, when the broker cancels it.</summary>
    public required decimal AmountUsd { get; init; }

    /// <summary>The fee taken from a deposit or the tax withheld from a dividend. A tax refund is negative.</summary>
    public decimal DeductedUsd { get; init; }
    public required string EffectiveAtOriginal { get; init; }
    public required DateTimeOffset EffectiveAtUtc { get; init; }
    public Guid? InstrumentId { get; init; }

    /// <summary>The broker's operation numbers, separated by spaces. Null for a movement entered by hand.</summary>
    public string? BrokerOperationIds { get; init; }
}
