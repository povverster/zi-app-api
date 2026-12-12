using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.Ledger;

internal sealed record ClosingCash(decimal? Cash, decimal? Deposits, decimal? Withdrawals, decimal? Dividends);

internal sealed class PerformanceCash(PortfolioCashStatement? statement, IReadOnlyList<InvestmentTransaction> trades)
{
    private readonly Queue<PortfolioCashMovement> _movements = new(
        statement?.Movements.OrderBy(x => x.EffectiveAtUtc).ThenBy(x => x.Line) ?? Enumerable.Empty<PortfolioCashMovement>());
    private int _tradeIndex;
    private decimal _cash = statement?.OpeningUsd ?? 0m;
    private bool _hasPriorClose;

    public ClosingCash Advance(DateTimeOffset cutoff, List<string> gaps)
    {
        if (statement is null || cutoff < statement.OpeningAtUtc)
        {
            gaps.Add("MissingOpeningCash");
            return new(null, null, null, null);
        }

        // The opening balance already includes everything through its instant.
        while (_tradeIndex < trades.Count && trades[_tradeIndex].ExecutedAtUtc <= cutoff)
        {
            var trade = trades[_tradeIndex++];
            if (trade.ExecutedAtUtc <= statement.OpeningAtUtc) { continue; }
            decimal gross = trade.Quantity * trade.UnitPriceUsd;
            _cash += (trade.Side == TradeSide.Buy ? -gross : gross) - trade.FeeUsd;
        }

        decimal deposits = 0m, withdrawals = 0m, dividends = 0m;
        while (_movements.TryPeek(out var movement) && movement.EffectiveAtUtc <= cutoff)
        {
            _movements.Dequeue();
            switch (movement.Kind)
            {
                case CashMovementKind.Deposit: deposits += movement.AmountUsd; break;
                case CashMovementKind.Withdrawal: withdrawals += movement.AmountUsd; break;
                case CashMovementKind.NetDividend: dividends += movement.AmountUsd; break;
                default: throw new InvalidOperationException("Unsupported cash movement.");
            }
        }
        _cash += deposits + dividends - withdrawals;

        bool flows = cutoff == statement.OpeningAtUtc || statement.FlowsConfirmedThroughUtc >= cutoff;
        bool income = cutoff == statement.OpeningAtUtc || statement.DividendsConfirmedThroughUtc >= cutoff;
        if (!flows) { gaps.Add("MissingFlowCoverage"); }
        if (!income) { gaps.Add("MissingDividendCoverage"); }
        if (flows && income && _cash < 0m) { gaps.Add("NegativeCash"); }

        // An anchor has no prior session in this series. Its cash still includes all intervening history.
        var result = new ClosingCash(flows && income ? _cash : null, _hasPriorClose && flows ? deposits : null,
            _hasPriorClose && flows ? withdrawals : null, _hasPriorClose && income ? dividends : null);
        _hasPriorClose = true;
        return result;
    }
}
