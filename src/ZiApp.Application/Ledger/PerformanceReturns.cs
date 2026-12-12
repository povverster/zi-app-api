namespace ZiApp.Application.Ledger;

internal sealed record LinkedReturns(decimal? Day, DateOnly? Since, decimal? Cumulative, PerformanceComparison? Comparison);

internal sealed class PerformanceReturns
{
    private decimal? _previous;
    private DateOnly? _since;
    private decimal _growth;
    private DateOnly? _commonSince;
    private decimal _commonGrowth;
    private decimal _openingIndex;

    public LinkedReturns Advance(DateOnly date, decimal? value, decimal? deposits, decimal? withdrawals,
        decimal? index, List<string> gaps)
    {
        decimal? denominator = _previous + deposits;
        decimal? factor = null;
        if (value.HasValue && denominator > 0m && withdrawals.HasValue)
        {
            decimal numerator = value.Value + withdrawals.Value;
            factor = numerator / denominator.Value;
            if (factor == 0m && numerator != 0m) { throw new OverflowException(); }
        }
        else if (value.HasValue && denominator == 0m)
        {
            gaps.Add("NoInvestedCapital");
        }

        // A missing valuation or an unfunded period breaks the chain. The close that
        // reached zero still reports its final return, including a possible total loss.
        if (factor is null || _previous == 0m)
        {
            _since = value > 0m ? date : null;
            _growth = 1m;
            _commonSince = null;
        }
        else
        {
            _growth = Link(_growth, factor.Value);
        }
        _previous = value;

        PerformanceComparison? comparison = null;
        if (index is null || _since is null)
        {
            _commonSince = null;
        }
        else
        {
            if (_commonSince is null)
            {
                _commonSince = date;
                _commonGrowth = 1m;
                _openingIndex = index.Value;
            }
            else
            {
                _commonGrowth = Link(_commonGrowth, factor!.Value);
            }
            decimal benchmark = index.Value / _openingIndex;
            if (benchmark == 0m) { throw new OverflowException(); }
            comparison = new(_commonSince.Value, LedgerDecimal.Format(Percent(_commonGrowth)),
                LedgerDecimal.Format(Percent(benchmark)), LedgerDecimal.Format((_commonGrowth - benchmark) * 100m));
        }
        return new(factor.HasValue ? Percent(factor.Value) : null, _since,
            _since.HasValue ? Percent(_growth) : null, comparison);
    }

    private static decimal Link(decimal growth, decimal factor)
    {
        decimal linked = growth * factor;
        if (linked == 0m && growth != 0m && factor != 0m) { throw new OverflowException(); }
        return linked;
    }

    private static decimal Percent(decimal factor) => (factor - 1m) * 100m;
}
