using System.Globalization;

using ZiApp.Application.Ledger;
using ZiApp.Application.Portfolios;
using ZiApp.Domain.Instruments;
using ZiApp.Domain.Portfolios;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.BrokerImports;

/// <param name="Instruments">The assets of the file and of the saved dividends.</param>
/// <param name="Trades">The current trades of the portfolio. They change its cash too.</param>
/// <param name="Statement">The latest cash statement, when there is one.</param>
public sealed record CashImportLedger(Portfolio Portfolio, IReadOnlyList<Instrument> Instruments,
    IReadOnlyList<InvestmentTransaction> Trades, PortfolioCashStatement? Statement);

public sealed record CashImportMatch(PortfolioCashMovement Current, PortfolioCashMovement File);

/// <summary>Compares the deposits, dividends and fees of a broker file with a cash statement. Saves nothing.</summary>
public sealed class CashImportPlan
{
    private readonly Guid portfolioId;
    private readonly IReadOnlyList<InvestmentTransaction> trades;
    private readonly PortfolioCashStatement? current;

    /// <summary>Every symbol of the file must belong to an asset of the ledger.</summary>
    public CashImportPlan(Freedom24Cash file, CashImportLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(ledger);
        portfolioId = ledger.Portfolio.Id;
        trades = ledger.Trades;
        current = ledger.Statement;
        var instruments = ledger.Instruments.ToDictionary(item => item.Symbol, item => item.Id, StringComparer.Ordinal);
        var rows = file.Movements.Select((item, index) => new PortfolioCashMovement
        {
            StatementId = Guid.Empty, Line = index + 1, Kind = item.Kind, AmountUsd = item.AmountUsd, DeductedUsd = item.DeductedUsd,
            EffectiveAtUtc = item.AtUtc, EffectiveAtOriginal = item.AtUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            InstrumentId = item.Symbol is null ? null : instruments[item.Symbol], BrokerOperationIds = item.Numbers,
        }).ToList();

        // A first statement starts empty, right before anything happened in the portfolio.
        var start = rows.Select(item => item.EffectiveAtUtc).Concat(trades.Select(trade => trade.ExecutedAtUtc))
            .DefaultIfEmpty(file.LastOperationAtUtc ?? DateTimeOffset.UnixEpoch).Min().AddSeconds(-1);
        var opening = current?.OpeningAtUtc ?? start;
        // The saved opening balance already contains everything up to its time.
        BeforeOpening = rows.Count(item => item.EffectiveAtUtc <= opening);
        var compared = rows.Where(item => item.EffectiveAtUtc > opening).ToList();

        var open = current?.Movements.OrderBy(item => item.EffectiveAtUtc).ThenBy(item => item.Line).ToList() ?? [];
        var matches = new Dictionary<PortfolioCashMovement, PortfolioCashMovement>();
        // Broker numbers first, for every row. Then a movement typed in by hand before its file was imported.
        foreach (Func<PortfolioCashMovement, PortfolioCashMovement, bool> rule in new Func<PortfolioCashMovement, PortfolioCashMovement, bool>[]
            { (saved, row) => saved.Kind == row.Kind && First(saved) == First(row), Typed })
        {
            foreach (var row in compared.Where(row => !matches.ContainsKey(row)))
            {
                if (open.Find(saved => rule(saved, row)) is { } found)
                {
                    matches[row] = found;
                    open.Remove(found);
                }
            }
        }

        NotInFile = open;
        foreach (var row in compared)
        {
            if (matches.GetValueOrDefault(row) is not { } saved) { Added.Add(row); }
            else if (Same(saved, row)) { Unchanged++; }
            else { Updated.Add(new(saved, row)); }
        }

        var updated = Updated.Select(match => match.Current).ToHashSet();
        var through = KnownThroughUtc = Through(file, opening);
        Merged = Statement(opening, current?.OpeningUsd ?? 0m, Later(current?.FlowsConfirmedThroughUtc, through),
            Later(current?.DividendsConfirmedThroughUtc, through), (current?.Movements ?? []).Where(item => !updated.Contains(item))
                .Concat(Updated.Select(match => match.File)).Concat(Added));
        var all = Through(file, start);
        Replacement = Statement(start, 0m, all, all, rows);
        CanImport = current is null || Added.Count + Updated.Count > 0
            || Merged.FlowsConfirmedThroughUtc != current.FlowsConfirmedThroughUtc
            || Merged.DividendsConfirmedThroughUtc != current.DividendsConfirmedThroughUtc;
        CanReplace = NotInFile.Count + BeforeOpening > 0 || current is { OpeningUsd: not 0m };
    }

    /// <summary>The file has every deposit and dividend up to here. Null when it ends before the opening balance.</summary>
    public DateTimeOffset? KnownThroughUtc { get; }

    public List<PortfolioCashMovement> Added { get; } = [];

    /// <summary>The broker data differs from the statement, or a movement typed in by hand gets its broker numbers.</summary>
    public List<CashImportMatch> Updated { get; } = [];

    public int Unchanged { get; }

    public IReadOnlyList<PortfolioCashMovement> NotInFile { get; }

    /// <summary>File rows that the saved opening balance already contains. Only a replacement adds them.</summary>
    public int BeforeOpening { get; }

    /// <summary>The next statement, which keeps the opening balance and everything that is not in the file.</summary>
    public PortfolioCashStatement Merged { get; }

    /// <summary>The next statement with the file only. It opens with zero.</summary>
    public PortfolioCashStatement Replacement { get; }

    public bool CanImport { get; }

    public bool CanReplace { get; }

    /// <summary>Returns the cash after everything in a statement and the trades, and the first day that ends below zero.</summary>
    public (decimal CashUsd, DateOnly? NegativeOn) Balance(PortfolioCashStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        decimal cash = statement.OpeningUsd;
        DateOnly? negative = null;
        var changes = statement.Movements.Select(item => (At: item.EffectiveAtUtc, Usd: PerformanceCash.Of(item)))
            .Concat(trades.Where(trade => trade.ExecutedAtUtc > statement.OpeningAtUtc)
                .Select(trade => (At: trade.ExecutedAtUtc, Usd: PerformanceCash.Of(trade))));
        foreach (var day in changes.GroupBy(item => DateOnly.FromDateTime(item.At.UtcDateTime)).OrderBy(group => group.Key))
        {
            cash += day.Sum(item => item.Usd);
            if (cash < 0m) { negative ??= day.Key; }
        }

        return (cash, negative);
    }

    private static string First(PortfolioCashMovement movement) => movement.BrokerOperationIds?.Split(' ')[0] ?? "";

    private static bool Typed(PortfolioCashMovement saved, PortfolioCashMovement row) => saved.BrokerOperationIds is null
        && saved.Kind == row.Kind && saved.AmountUsd == row.AmountUsd && (saved.InstrumentId is null || saved.InstrumentId == row.InstrumentId)
        && saved.EffectiveAtUtc.UtcDateTime.Date == row.EffectiveAtUtc.UtcDateTime.Date;

    private static bool Same(PortfolioCashMovement saved, PortfolioCashMovement row) =>
        CashMovementDetails.From(saved) with { EffectiveAtOriginal = "" } == CashMovementDetails.From(row) with { EffectiveAtOriginal = "" };

    // More can still happen on the day of the export, so only the days before it are complete.
    // A file that does not say when it was created is complete up to its last operation.
    private static DateTimeOffset? Through(Freedom24Cash file, DateTimeOffset openingAt)
    {
        var last = file.LastOperationAtUtc;
        if (file.ExportedAtUtc is { } exported && !(exported < last)
            && new DateTimeOffset(exported.UtcDateTime.Date, TimeSpan.Zero).AddSeconds(-1) is var wholeDays && wholeDays > openingAt)
        {
            return wholeDays;
        }

        return last > openingAt ? last : null;
    }

    private static DateTimeOffset? Later(DateTimeOffset? saved, DateTimeOffset? file) => saved >= file ? saved : file ?? saved;

    private PortfolioCashStatement Statement(DateTimeOffset openingAt, decimal openingUsd, DateTimeOffset? flows,
        DateTimeOffset? dividends, IEnumerable<PortfolioCashMovement> movements)
    {
        var statement = new PortfolioCashStatement
        {
            PortfolioId = portfolioId, Revision = (current?.Revision ?? 0) + 1, OpeningAtUtc = openingAt, OpeningUsd = openingUsd,
            FlowsConfirmedThroughUtc = flows, DividendsConfirmedThroughUtc = dividends,
        };
        statement.Movements.AddRange(movements.OrderBy(item => item.EffectiveAtUtc).Select((item, index) => new PortfolioCashMovement
        {
            StatementId = statement.Id, Line = index + 1, Kind = item.Kind, AmountUsd = item.AmountUsd, DeductedUsd = item.DeductedUsd,
            EffectiveAtOriginal = item.EffectiveAtOriginal, EffectiveAtUtc = item.EffectiveAtUtc,
            InstrumentId = item.InstrumentId, BrokerOperationIds = item.BrokerOperationIds,
        }));
        return statement;
    }
}