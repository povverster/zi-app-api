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

/// <param name="ContributedUsd">The first balance and the deposits after it. Both percentages are shares of it.</param>
/// <param name="IndexChangePercent">How much the index itself changed, without any deposits.</param>
public sealed record BalanceSummary(string StartUsd, string DepositsUsd, string ContributedUsd, string BalanceUsd, string GainUsd,
    string? GainPercent, string IndexBalanceUsd, string IndexGainUsd, string? IndexGainPercent, string DifferenceUsd, string IndexChangePercent);

/// <param name="DepositsKnownFrom">Deposits up to this day may be missing. Null when the cash statement opens with nothing.</param>
/// <param name="DepositsKnownThrough">Deposits after this day may be missing. Null when none are confirmed.</param>
/// <param name="Records">Oldest first.</param>
/// <param name="Summary">From the first to the last record. Null until there are two.</param>
public sealed record BalanceComparison(DateOnly? DepositsKnownFrom, DateOnly? DepositsKnownThrough,
    IReadOnlyList<BalanceRow> Records, BalanceSummary? Summary)
{
    /// <summary>Invests the first balance and every later deposit in the S&amp;P 500 and compares the result.</summary>
    /// <param name="records">Ordered by date.</param>
    public static BalanceComparison From(IReadOnlyList<PortfolioBalance> records, PortfolioCashStatement? cash)
    {
        ArgumentNullException.ThrowIfNull(records);
        // The owner records a day, not a time, so a deposit belongs to the record of its day.
        var flows = (cash?.Movements ?? []).Where(item => item.Kind is CashMovementKind.Deposit or CashMovementKind.Withdrawal)
            .Select(item => (Date: Day(item.EffectiveAtUtc), Usd: PerformanceCash.Of(item))).ToList();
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

        return new(cash is { OpeningUsd: not 0m } ? Day(cash.OpeningAtUtc) : null,
            cash?.FlowsConfirmedThroughUtc is { } through ? Day(through) : null,
            rows, records.Count > 1 ? Summarize(records[0], records[^1], Round(deposits), Round(index)) : null);
    }

    private static BalanceSummary Summarize(PortfolioBalance first, PortfolioBalance last, decimal deposits, decimal index)
    {
        decimal contributed = first.BalanceUsd + deposits, gain = last.BalanceUsd - contributed, indexGain = index - contributed;
        string? Share(decimal part) => contributed > 0m ? Cents(part / contributed * 100m) : null;
        return new(Cents(first.BalanceUsd), Cents(deposits), Cents(contributed), Cents(last.BalanceUsd), Cents(gain), Share(gain),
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
    Task<BalanceResult> GetAsync(Guid owner, Guid portfolioId, CancellationToken cancellationToken);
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