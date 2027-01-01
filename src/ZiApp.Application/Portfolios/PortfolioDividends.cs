using ZiApp.Application.Ledger;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Application.Portfolios;

public sealed record DividendAssetName(string Symbol, string Name);

/// <param name="ReceivedUsd">What the account received, after the withheld tax.</param>
/// <param name="WithheldUsd">The withheld tax less tax that was paid back.</param>
public sealed record DividendTotal(string ReceivedUsd, string WithheldUsd);

public sealed record DividendYear(int Year, string ReceivedUsd, string WithheldUsd);

/// <param name="Symbol">Null for dividends entered by hand without an asset.</param>
public sealed record DividendAsset(string? Symbol, string? Name, string ReceivedUsd, string WithheldUsd);

/// <param name="ReceivedUsd">Negative when the broker cancelled the dividend.</param>
/// <param name="WithheldUsd">Negative when tax was paid back.</param>
public sealed record DividendPayment(DateOnly Date, string? Symbol, string ReceivedUsd, string WithheldUsd);

/// <param name="KnownFrom">Dividends up to this day may be missing. Null when the cash statement opens with nothing.</param>
/// <param name="KnownThrough">Dividends after this day may be missing. Null when none are confirmed.</param>
/// <param name="Years">Newest first.</param>
/// <param name="Assets">The largest received amount first.</param>
/// <param name="Payments">Newest first.</param>
public sealed record DividendOverview(DateOnly? KnownFrom, DateOnly? KnownThrough, DividendTotal Total,
    IReadOnlyList<DividendYear> Years, IReadOnlyList<DividendAsset> Assets, IReadOnlyList<DividendPayment> Payments)
{
    public static DividendOverview From(PortfolioCashStatement? cash, IReadOnlyDictionary<Guid, DividendAssetName> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var movements = (cash?.Movements ?? []).Where(item => item.Kind == CashMovementKind.NetDividend)
            .OrderByDescending(item => item.EffectiveAtUtc).ThenByDescending(item => item.Line).ToList();
        var total = Sum(movements);
        return new(cash is { OpeningUsd: not 0m } ? Day(cash.OpeningAtUtc) : null,
            cash?.DividendsConfirmedThroughUtc is { } through ? Day(through) : null,
            new(Text(total.Received), Text(total.Withheld)),
            movements.GroupBy(item => Day(item.EffectiveAtUtc).Year).Select(group => (group.Key, Sum: Sum(group)))
                .Select(year => new DividendYear(year.Key, Text(year.Sum.Received), Text(year.Sum.Withheld))).ToList(),
            movements.GroupBy(item => item.InstrumentId).Select(group => (Asset: Name(group.Key), Sum: Sum(group)))
                .OrderByDescending(asset => asset.Sum.Received).ThenBy(asset => asset.Asset?.Symbol, StringComparer.Ordinal)
                .Select(asset => new DividendAsset(asset.Asset?.Symbol, asset.Asset?.Name, Text(asset.Sum.Received), Text(asset.Sum.Withheld))).ToList(),
            movements.Select(item => new DividendPayment(Day(item.EffectiveAtUtc), Name(item.InstrumentId)?.Symbol,
                Text(item.AmountUsd), Text(item.DeductedUsd))).ToList());

        DividendAssetName? Name(Guid? id) => id is { } known ? names[known] : null;
    }

    private static (decimal Received, decimal Withheld) Sum(IEnumerable<PortfolioCashMovement> movements) =>
        movements.Aggregate((Received: 0m, Withheld: 0m), (sum, item) => (sum.Received + item.AmountUsd, sum.Withheld + item.DeductedUsd));

    private static DateOnly Day(DateTimeOffset instant) => DateOnly.FromDateTime(instant.UtcDateTime);

    private static string Text(decimal value) => LedgerDecimal.Format(value);
}
