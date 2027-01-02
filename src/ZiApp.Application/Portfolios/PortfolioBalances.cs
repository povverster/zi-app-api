using ZiApp.Application.Ledger;
using ZiApp.Application.Trading;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Application.Portfolios;

public sealed record BalanceInput(string BalanceUsd, string IndexLevel);

public sealed record NewBalanceInput(DateOnly Date, string BalanceUsd, string IndexLevel);

/// <param name="DepositsUsd">Deposits less withdrawals since the previous record. The first record has none.</param>
/// <param name="IndexBalanceUsd">What the account would have if the same money had followed the S&amp;P 500.</param>
/// <param name="DifferenceUsd">The balance less the index balance.</param>
public sealed record BalanceRow(DateOnly Date, string BalanceUsd, string IndexLevel, string DepositsUsd,
    string IndexBalanceUsd, string DifferenceUsd);

/// <param name="From">The day of the first record of the summary.</param>
/// <param name="To">The day of its last record.</param>
/// <param name="ContributedUsd">The first balance and the deposits after it. Both percentages are shares of it.</param>
/// <param name="IndexChangePercent">How much the index itself changed, without any deposits.</param>
public sealed record BalanceSummary(DateOnly From, DateOnly To, string StartUsd, string DepositsUsd, string ContributedUsd, string BalanceUsd, string GainUsd,
    string? GainPercent, string IndexBalanceUsd, string IndexGainUsd, string? IndexGainPercent, string DifferenceUsd, string IndexChangePercent);

/// <param name="DepositsKnownFrom">Deposits up to this day may be missing. Null when the cash statement opens with nothing.</param>
/// <param name="DepositsKnownThrough">Deposits after this day may be missing. Null when none are confirmed.</param>
/// <param name="Records">Oldest first.</param>
/// <param name="Periods">The calendar years, quarters and months that have a summary, newest first.</param>
/// <param name="Summary">From the first to the last record, or for the requested period. Null without two records.</param>
public sealed record BalanceComparison(DateOnly? DepositsKnownFrom, DateOnly? DepositsKnownThrough,
    IReadOnlyList<BalanceRow> Records, IReadOnlyList<DayPeriod> Periods, BalanceSummary? Summary)
{
    // Records are made about once a month, so the nearest one is usually within half a month.
    private const int DaysAround = 15;

    /// <summary>Invests the first balance and every later deposit in the S&amp;P 500 and compares the result.</summary>
    /// <param name="records">Ordered by date.</param>
    /// <param name="period">Limits the summary to these days. The index then starts with the balance at their beginning.</param>
    public static BalanceComparison From(IReadOnlyList<PortfolioBalance> records, PortfolioCashStatement? cash,
        DayPeriod? period = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        // The owner records a day, not a time, so a deposit belongs to the record of its day.
        var flows = (cash?.Movements ?? []).Where(item => item.Kind is CashMovementKind.Deposit or CashMovementKind.Withdrawal)
            .Select(item => (Date: Day(item.EffectiveAtUtc), Usd: PerformanceCash.Of(item))).ToList();
        var (rows, summary) = Follow(records, flows);
        // A month without a record can still have one shortly before and after it.
        var days = new List<DateOnly>();
        if (records.Count > 1)
        {
            for (var day = new DateOnly(records[0].Date.Year, records[0].Date.Month, 1); day <= records[^1].Date; day = day.AddMonths(1)) { days.Add(day); }
        }

        return new(cash is { OpeningUsd: not 0m } ? Day(cash.OpeningAtUtc) : null,
            cash?.FlowsConfirmedThroughUtc is { } through ? Day(through) : null, rows,
            DayPeriod.Around(days).Where(item => Within(records, item).Count > 1).ToList(),
            period is null ? summary : Follow(Within(records, period), flows).Summary);
    }

    // From the record nearest to the first day to the one nearest to the last day. Both can be a little outside the period,
    // and of two equally near records the outer one counts, so that one period continues where the previous one ended.
    private static List<PortfolioBalance> Within(IReadOnlyList<PortfolioBalance> records, DayPeriod period)
    {
        int from = period.From.DayNumber, to = period.To.DayNumber;
        var near = records.Where(item => item.Date.DayNumber >= from - DaysAround && item.Date.DayNumber <= to + DaysAround).ToList();
        if (near.Count < 2) { return []; }
        var first = near.MinBy(item => Math.Abs(item.Date.DayNumber - from))!;
        var last = near.AsEnumerable().Reverse().MinBy(item => Math.Abs(item.Date.DayNumber - to))!;
        return near.Where(item => item.Date >= first.Date && item.Date <= last.Date).ToList();
    }

    private static (List<BalanceRow> Rows, BalanceSummary? Summary) Follow(IReadOnlyList<PortfolioBalance> records,
        List<(DateOnly Date, decimal Usd)> flows)
    {
        var rows = new List<BalanceRow>();
        decimal index = 0m, deposits = 0m;
        for (int i = 0; i < records.Count; i++)
        {
            var record = records[i];
            decimal added = 0m;
            if (i == 0) { index = record.BalanceUsd; }
            else
            {
                var previous = records[i - 1];
                index *= record.IndexLevel / previous.IndexLevel;
                foreach (var flow in flows.Where(item => item.Date > previous.Date && item.Date <= record.Date))
                {
                    // The level on a day between two records is unknown. A straight line between them is close enough.
                    decimal level = previous.IndexLevel + ((record.IndexLevel - previous.IndexLevel)
                        * (flow.Date.DayNumber - previous.Date.DayNumber) / (record.Date.DayNumber - previous.Date.DayNumber));
                    index += flow.Usd * (record.IndexLevel / level);
                    added += flow.Usd;
                }
            }

            deposits += added;
            rows.Add(new(record.Date, LedgerDecimal.Format(record.BalanceUsd), LedgerDecimal.Format(record.IndexLevel), Cents(added),
                Cents(index), Cents(record.BalanceUsd - Round(index))));
        }

        return (rows, records.Count > 1 ? Summarize(records[0], records[^1], Round(deposits), Round(index)) : null);
    }

    private static BalanceSummary Summarize(PortfolioBalance first, PortfolioBalance last, decimal deposits, decimal index)
    {
        decimal contributed = first.BalanceUsd + deposits, gain = last.BalanceUsd - contributed, indexGain = index - contributed;
        string? Share(decimal part) => contributed > 0m ? Cents(part / contributed * 100m) : null;
        return new(first.Date, last.Date, Cents(first.BalanceUsd), Cents(deposits), Cents(contributed), Cents(last.BalanceUsd), Cents(gain), Share(gain),
            Cents(index), Cents(indexGain), Share(indexGain), Cents(last.BalanceUsd - index),
            Cents(((last.IndexLevel / first.IndexLevel) - 1m) * 100m));
    }

    private static DateOnly Day(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Cents(decimal value) => LedgerDecimal.Format(Round(value));
}

public enum BalanceError { NotFound, Archived, InvalidInput, DateTaken }

public sealed record BalanceResult(BalanceComparison? Value, BalanceError? Error = null);

/// <summary>Every call returns the whole comparison, because one record changes all later ones.</summary>
public interface IPortfolioBalanceRepository
{
    /// <param name="period">Limits only the summary.</param>
    Task<BalanceResult> GetAsync(Guid owner, Guid portfolioId, DayPeriod? period, CancellationToken cancellationToken);
    Task<BalanceResult> AddAsync(Guid owner, PortfolioBalance balance, CancellationToken cancellationToken);
    Task<BalanceResult> UpdateAsync(Guid owner, PortfolioBalance balance, CancellationToken cancellationToken);
    Task<BalanceResult> DeleteAsync(Guid owner, Guid portfolioId, DateOnly day, CancellationToken cancellationToken);
}

public static class BalanceBuilder
{
    // The index was never this low since 2000. A smaller number is a typing mistake.
    private const decimal MinimumIndexLevel = 500m;
    private const decimal MaximumIndexLevel = 1_000_000m;
    private const decimal MaximumBalance = 1_000_000_000_000m;
    private static readonly DateOnly First = new(2000, 1, 1);

    /// <summary>Returns null when a value is not valid.</summary>
    public static PortfolioBalance? Build(Guid portfolioId, DateOnly date, string? balanceUsd, string? indexLevel, DateTimeOffset now)
    {
        // The day starts up to 14 hours earlier than in UTC.
        if (date < First || date > DateOnly.FromDateTime(now.UtcDateTime.AddHours(14))
            || !TradingValidation.TryAmount(balanceUsd, true, out decimal balance) || balance > MaximumBalance || balance != Math.Round(balance, 2)
            || !TradingValidation.TryAmount(indexLevel, false, out decimal level) || level is < MinimumIndexLevel or > MaximumIndexLevel || level != Math.Round(level, 4))
        {
            return null;
        }

        return new() { PortfolioId = portfolioId, Date = date, BalanceUsd = balance, IndexLevel = level };
    }
}