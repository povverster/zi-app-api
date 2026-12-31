using System.Security.Cryptography;
using System.Text.Json;

using ZiApp.Application.Security;
using ZiApp.Application.Trading;
using ZiApp.Domain.Transactions;

namespace ZiApp.Application.BrokerImports;

/// <param name="Id">Null for a trade that is not in the portfolio yet.</param>
public sealed record TradeImportRow(Guid? Id, string Symbol, TradeSide Side, DateTimeOffset ExecutedAtUtc,
    string Quantity, string UnitPriceUsd, string FeeUsd, string? BrokerTransactionId);

public sealed record TradeImportChange(TradeImportRow Current, TradeImportRow File);

/// <param name="Version">Identifies this exact comparison. An import accepts nothing the owner has not seen.</param>
/// <param name="MissingAssets">Symbols an administrator must add first. Until then nothing is compared.</param>
/// <param name="Updated">Broker trades whose data differs from the portfolio.</param>
/// <param name="KeptCorrections">Trades the owner corrected. Only a replacement overwrites them.</param>
/// <param name="NotInFile">Trades that a replacement deletes.</param>
/// <param name="Oversold">Symbols that stop adding and updating.</param>
/// <param name="OversoldAfterReplacement">Symbols that stop a replacement.</param>
public sealed record TradeImportPreview(string Version, DateTimeOffset? FirstTradeAtUtc, DateTimeOffset? LastTradeAtUtc,
    int CurrencyExchanges, IReadOnlyList<string> MissingAssets, IReadOnlyList<string> UnsupportedTickers,
    IReadOnlyList<TradeImportRow> Added, IReadOnlyList<TradeImportChange> Updated, IReadOnlyList<TradeImportChange> KeptCorrections,
    int Unchanged, IReadOnlyList<TradeImportRow> NotInFile, IReadOnlyList<string> Oversold, IReadOnlyList<string> OversoldAfterReplacement);

public sealed record TradeImportResult(int Added, int Updated, int Deleted);

public enum TradeImportError
{
    AccountUnavailable, NotFound, Archived, UnsupportedCurrency, UnsupportedFile, InvalidRow, NoTrades, NotReady, Changed,
}

/// <param name="Subject">The worksheet row the error is about, when there is one.</param>
public sealed record TradeImportOutcome<T>(T? Value, TradeImportError? Error = null, string? Subject = null) where T : class;

public sealed class TradeImportService(ICurrentAccount currentAccount, IBrokerImportRepository repository, TimeProvider clock)
{
    // A name rather than a sentence, because the correction history shows it in every language.
    private const string Reason = "Freedom24 import";

    /// <summary>Compares the file with the portfolio. Saves nothing.</summary>
    public Task<TradeImportOutcome<TradeImportPreview>> PreviewAsync(Guid portfolioId, Stream file, CancellationToken cancellationToken) =>
        RunAsync<TradeImportPreview>(portfolioId, file, (_, preview, _) => (new(preview), null), cancellationToken);

    /// <summary>Saves the previewed changes together, or none of them.</summary>
    /// <param name="replace">Also deletes the trades that are not in the file and overwrites the owner's corrections.</param>
    public Task<TradeImportOutcome<TradeImportResult>> ImportAsync(
        Guid portfolioId, Stream file, string version, bool replace, CancellationToken cancellationToken) =>
        RunAsync<TradeImportResult>(portfolioId, file, (ownerId, preview, plan) =>
        {
            if (preview.Version != version) { return (new(null, TradeImportError.Changed), null); }
            if (plan is null || (replace ? preview.OversoldAfterReplacement : preview.Oversold).Count > 0)
            {
                return (new(null, TradeImportError.NotReady), null);
            }

            var updated = replace ? [.. plan.Updated, .. plan.KeptCorrections] : plan.Updated;
            var deleted = replace ? plan.NotInFile : [];
            var now = clock.GetUtcNow();
            return (new(new TradeImportResult(plan.Added.Count, updated.Count, deleted.Count)),
                new(plan.Added, updated.Select(match => new TradeMutation(match.Replacement, match.Current, new TradeCorrection(
                    Guid.CreateVersion7(), match.Current.Id, match.Replacement.Id, ownerId, Reason, now))).ToList(), deleted));
        }, cancellationToken);

    private async Task<TradeImportOutcome<T>> RunAsync<T>(Guid portfolioId, Stream file,
        Func<Guid, TradeImportPreview, TradeImportPlan?, (TradeImportOutcome<T> Outcome, TradeImportChanges? Changes)> decide,
        CancellationToken cancellationToken) where T : class
    {
        ArgumentNullException.ThrowIfNull(file);
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is not { } ownerId)
        {
            return new(null, TradeImportError.AccountUnavailable);
        }

        if (Freedom24Trades.TryRead(file) is not { } export) { return new(null, TradeImportError.UnsupportedFile); }
        if (export.InvalidRow is { } row)
        {
            return new(null, TradeImportError.InvalidRow, row.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // Without this, an empty file would delete every trade in a replacement.
        if (export.Trades.Count == 0 && export.UnsupportedTickers.Count == 0) { return new(null, TradeImportError.NoTrades); }

        TradeImportOutcome<T>? outcome = null;
        string[] symbols = export.Trades.Select(trade => trade.Symbol).Distinct(StringComparer.Ordinal).ToArray();
        var saved = await repository.ImportTradesAsync(ownerId, portfolioId, symbols, ledger =>
        {
            if (ledger.Portfolio.IsArchived) { outcome = new(null, TradeImportError.Archived); return null; }
            if (ledger.Portfolio.BaseCurrencyCode != "USD"
                || ledger.Instruments.Any(item => symbols.Contains(item.Symbol) && item.CurrencyCode != "USD"))
            {
                outcome = new(null, TradeImportError.UnsupportedCurrency);
                return null;
            }

            var missing = symbols.Except(ledger.Instruments.Select(item => item.Symbol)).Order(StringComparer.Ordinal).ToList();
            var plan = missing.Count + export.UnsupportedTickers.Count > 0 ? null
                : new TradeImportPlan(export.Trades, ledger, clock.GetUtcNow());
            (outcome, var changes) = decide(ownerId, Describe(export, ledger, missing, plan), plan);
            return changes;
        }, cancellationToken);
        return saved switch
        {
            TradeImportSave.NotFound => new(null, TradeImportError.NotFound),
            TradeImportSave.Conflict => new(null, TradeImportError.Changed),
            _ => outcome!,
        };
    }

    private static TradeImportPreview Describe(Freedom24Trades export, TradeImportLedger ledger, List<string> missing, TradeImportPlan? plan)
    {
        var names = ledger.Instruments.ToDictionary(item => item.Id, item => item.Symbol);
        TradeImportRow Row(InvestmentTransaction trade, bool saved)
        {
            var details = TradeDetails.From(trade);
            return new(saved ? details.Id : null, names[trade.InstrumentId], details.Side, details.ExecutedAtUtc,
                details.Quantity, details.UnitPriceUsd, details.FeeUsd, details.BrokerTransactionId);
        }

        List<TradeImportChange> Changes(IEnumerable<TradeImportMatch>? matches) =>
            matches?.Select(match => new TradeImportChange(Row(match.Current, true), Row(match.Replacement, false))).ToList() ?? [];
        List<string> Symbols(bool replace) => plan?.Oversold(replace).Select(id => names[id]).Order(StringComparer.Ordinal).ToList() ?? [];
        var preview = new TradeImportPreview("", export.Trades is [var first, ..] ? first.ExecutedAtUtc : null,
            export.Trades is [.., var last] ? last.ExecutedAtUtc : null, export.CurrencyExchanges, missing, export.UnsupportedTickers,
            plan?.Added.Select(trade => Row(trade, false)).ToList() ?? [], Changes(plan?.Updated), Changes(plan?.KeptCorrections),
            plan?.Unchanged ?? 0, plan?.NotInFile.Select(trade => Row(trade, true)).ToList() ?? [], Symbols(false), Symbols(true));
        return preview with { Version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(preview))) };
    }
}
