using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.Ledger;

/// <summary>How much a trade or a movement changes the cash of an account.</summary>
internal static class CashEffect
{
    // A broker settles every trade in whole cents.
    public static decimal Of(InvestmentTransaction trade)
    {
        decimal gross = Math.Round(trade.Quantity * trade.UnitPriceUsd, 2, MidpointRounding.AwayFromZero);
        return (trade.Side == TradeSide.Buy ? -gross : gross) - trade.FeeUsd;
    }

    public static decimal Of(PortfolioCashMovement movement) =>
        movement.Kind is CashMovementKind.Withdrawal or CashMovementKind.Fee ? -movement.AmountUsd : movement.AmountUsd;
}
