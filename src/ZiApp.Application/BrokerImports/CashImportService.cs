using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using ZiApp.Application.Ledger;
using ZiApp.Application.Security;
using ZiApp.Domain.Portfolios;

namespace ZiApp.Application.BrokerImports;

public sealed record CashImportRow(CashMovementKind Kind, string? Symbol, DateTimeOffset EffectiveAtUtc,
    string AmountUsd, string DeductedUsd, string? BrokerOperationIds);

public sealed record CashImportChange(CashImportRow Current, CashImportRow File);

/// <summary>Sums of the whole file in USD.</summary>
/// <param name="Deposits">What reached the account, after the deposit fees.</param>
/// <param name="Dividends">What reached the account, after the withheld tax.</param>
public sealed record CashImportTotals(string Deposits, string DepositFees, string Dividends, string WithheldTax, string OtherFees);

/// <param name="OpeningUsd">The balance right before the first movement.</param>
/// <param name="CashUsd">The cash that remains after every movement and trade. The owner compares it with the broker.</param>
/// <param name="NegativeOn">The first day that ends below zero, which means that something is missing.</param>
public sealed record CashImportBalance(DateTimeOffset OpeningAtUtc, string OpeningUsd, string CashUsd, DateOnly? NegativeOn);

/// <param name="Version">Identifies this exact comparison. An import accepts nothing the owner has not seen.</param>
/// <param name="KnownThroughUtc">An import confirms deposits and dividends up to here.</param>
/// <param name="MissingAssets">Symbols an administrator must add first. Until then nothing is compared.</param>
/// <param name="UnsupportedOperations">Kinds of operations the import does not know. Until then nothing is compared.</param>
/// <param name="UnconvertedEur">Deposited euros that were not sold for dollars yet. They are not imported.</param>
/// <param name="BeforeOpening">Movements that the saved opening balance already contains.</param>
/// <param name="NotInFile">Movements that a replacement deletes.</param>
/// <param name="CanImport">False when the import would change nothing.</param>
/// <param name="CanReplace">False when a replacement would give the same result as the import.</param>
public sealed record CashImportPreview(string Version, DateTimeOffset? LastOperationAtUtc, DateTimeOffset? KnownThroughUtc,
    IReadOnlyList<string> MissingAssets, IReadOnlyList<string> UnsupportedTickers, IReadOnlyList<string> UnsupportedOperations,
    CashImportTotals Totals, string UnconvertedEur,
    int BeforeOpening, IReadOnlyList<CashImportRow> Added, IReadOnlyList<CashImportChange> Updated, int Unchanged,
    IReadOnlyList<CashImportRow> NotInFile, CashImportBalance? Balance, CashImportBalance? BalanceAfterReplacement,
    bool CanImport, bool CanReplace);

public sealed record CashImportResult(int Added, int Updated, int Deleted, string CashUsd);

public enum CashImportError
{
    AccountUnavailable, NotFound, Archived, UnsupportedCurrency, UnsupportedFile, InvalidRow, UnsupportedTradesFile, InvalidTradesRow,
    UnfundedConversion, NoOperations, NotReady, Changed,
}

/// <param name="Subject">The worksheet row or the operation the error is about, when there is one.</param>
public sealed record CashImportOutcome<T>(T? Value, CashImportError? Error = null, string? Subject = null) where T : class;

public sealed class CashImportService(ICurrentAccount currentAccount, IBrokerImportRepository repository, TimeProvider clock)
{
    /// <summary>Compares the files with the portfolio. Saves nothing.</summary>
    public Task<CashImportOutcome<CashImportPreview>> PreviewAsync(
        Guid portfolioId, Stream file, Stream trades, CancellationToken cancellationToken) =>
        RunAsync<CashImportPreview>(portfolioId, file, trades, (preview, _) => (new(preview), null), cancellationToken);

    /// <summary>Saves the previewed changes as the next revision of the cash statement.</summary>
    /// <param name="replace">Also deletes everything that is not in the file and starts from an opening balance of zero.</param>
    public Task<CashImportOutcome<CashImportResult>> ImportAsync(
        Guid portfolioId, Stream file, Stream trades, string version, bool replace, CancellationToken cancellationToken) =>
        RunAsync<CashImportResult>(portfolioId, file, trades, (preview, plan) =>
        {
            if (preview.Version != version) { return (new(null, CashImportError.Changed), null); }
            if (plan is null) { return (new(null, CashImportError.NotReady), null); }
            return replace
                ? (new(new CashImportResult(plan.Added.Count + plan.BeforeOpening, plan.Updated.Count, plan.NotInFile.Count,
                    preview.BalanceAfterReplacement!.CashUsd)), plan.CanReplace || plan.CanImport ? plan.Replacement : null)
                : (new(new CashImportResult(plan.Added.Count, plan.Updated.Count, 0, preview.Balance!.CashUsd)),
                    plan.CanImport ? plan.Merged : null);
        }, cancellationToken);

    private async Task<CashImportOutcome<T>> RunAsync<T>(Guid portfolioId, Stream file, Stream trades,
        Func<CashImportPreview, CashImportPlan?, (CashImportOutcome<T> Outcome, PortfolioCashStatement? Statement)> decide,
        CancellationToken cancellationToken) where T : class
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(trades);
        static CashImportOutcome<T> Failed(CashImportError error, int? row = null) => new(null, error, row?.ToString(CultureInfo.InvariantCulture));
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is not { } ownerId)
        {
            return Failed(CashImportError.AccountUnavailable);
        }

        if (Freedom24Trades.TryRead(trades) is not { } tradesExport) { return Failed(CashImportError.UnsupportedTradesFile); }
        if ((tradesExport.InvalidRow ?? tradesExport.OtherExchangeRow) is { } tradesRow)
        {
            return Failed(CashImportError.InvalidTradesRow, tradesRow);
        }

        if (Freedom24Cash.TryRead(file, tradesExport) is not { } export) { return Failed(CashImportError.UnsupportedFile); }
        if (export.InvalidRow is { } row) { return Failed(CashImportError.InvalidRow, row); }
        // A file from the future has a wrong time. The broker's clock can be a little ahead.
        if (export.ExportedAtUtc > clock.GetUtcNow().AddHours(1)) { export = export with { ExportedAtUtc = null }; }
        if (export.UnfundedConversion is { } sale) { return new(null, CashImportError.UnfundedConversion, sale); }
        bool supported = export.UnsupportedOperations.Count + export.UnsupportedTickers.Count == 0;
        // Without this, an empty file would delete every movement in a replacement.
        if (supported && export.Movements.Count == 0) { return Failed(CashImportError.NoOperations); }

        CashImportOutcome<T>? outcome = null;
        string[] symbols = export.Movements.Select(item => item.Symbol).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        bool found = await repository.ImportCashAsync(ownerId, portfolioId, symbols, ledger =>
        {
            if (ledger.Portfolio.IsArchived) { outcome = Failed(CashImportError.Archived); return null; }
            if (ledger.Portfolio.BaseCurrencyCode != "USD"
                || ledger.Instruments.Any(item => symbols.Contains(item.Symbol) && item.CurrencyCode != "USD"))
            {
                outcome = Failed(CashImportError.UnsupportedCurrency);
                return null;
            }

            var missing = symbols.Except(ledger.Instruments.Select(item => item.Symbol)).Order(StringComparer.Ordinal).ToList();
            var plan = supported && missing.Count == 0 ? new CashImportPlan(export, ledger) : null;
            (outcome, var statement) = decide(Describe(export, ledger, missing, plan), plan);
            return statement;
        }, cancellationToken);
        return found ? outcome! : Failed(CashImportError.NotFound);
    }

    private static CashImportPreview Describe(Freedom24Cash export, CashImportLedger ledger, List<string> missing, CashImportPlan? plan)
    {
        var names = ledger.Instruments.ToDictionary(item => item.Id, item => item.Symbol);
        CashImportRow Row(PortfolioCashMovement item) => new(item.Kind, item.InstrumentId is { } id ? names[id] : null, item.EffectiveAtUtc,
            LedgerDecimal.Format(item.AmountUsd), LedgerDecimal.Format(item.DeductedUsd), item.BrokerOperationIds);
        CashImportBalance? Balance(PortfolioCashStatement? statement)
        {
            if (plan is null || statement is null) { return null; }
            var (cash, negative) = plan.Balance(statement);
            return new(statement.OpeningAtUtc, LedgerDecimal.Format(statement.OpeningUsd), LedgerDecimal.Format(cash), negative);
        }

        string Sum(CashMovementKind kind, Func<BrokerCashMovement, decimal> value) =>
            LedgerDecimal.Format(export.Movements.Where(item => item.Kind == kind).Sum(value));
        var totals = new CashImportTotals(Sum(CashMovementKind.Deposit, item => item.AmountUsd), Sum(CashMovementKind.Deposit, item => item.DeductedUsd),
            Sum(CashMovementKind.NetDividend, item => item.AmountUsd), Sum(CashMovementKind.NetDividend, item => item.DeductedUsd),
            Sum(CashMovementKind.Fee, item => item.AmountUsd));
        var preview = new CashImportPreview("", export.LastOperationAtUtc, plan?.KnownThroughUtc, missing,
            export.UnsupportedTickers, export.UnsupportedOperations, totals, LedgerDecimal.Format(export.UnconvertedEur),
            plan?.BeforeOpening ?? 0, plan?.Added.Select(Row).ToList() ?? [],
            plan?.Updated.Select(match => new CashImportChange(Row(match.Current), Row(match.File))).ToList() ?? [], plan?.Unchanged ?? 0,
            plan?.NotInFile.Select(Row).ToList() ?? [], Balance(plan?.Merged), Balance(plan?.Replacement),
            plan?.CanImport ?? false, plan?.CanReplace ?? false);
        // The revision also covers changes that this comparison does not show.
        return preview with
        {
            Version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { Preview = preview, ledger.Statement?.Revision }))),
        };
    }
}