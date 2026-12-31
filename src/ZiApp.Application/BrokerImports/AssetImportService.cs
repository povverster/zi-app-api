using ZiApp.Application.Security;
using ZiApp.Application.Trading;
using ZiApp.Domain.Instruments;

namespace ZiApp.Application.BrokerImports;

public sealed record BrokerFile(string Name, Stream Content);

public sealed record AssetImportPreview(IReadOnlyList<BrokerAsset> Missing,
    IReadOnlyList<InstrumentDetails> Existing, IReadOnlyList<string> UnsupportedTickers);

public sealed record AssetImportInput(IReadOnlyList<InstrumentInput> Instruments);

public sealed record AssetImportResult(IReadOnlyList<InstrumentDetails> Added);

public enum AssetImportError { AccountUnavailable, InvalidInput, UnsupportedFile, Duplicate }

/// <param name="Subject">The file name or symbol the error is about, when there is one.</param>
public sealed record AssetImportOutcome<T>(T? Value, AssetImportError? Error = null, string? Subject = null) where T : class;

// Called only through the SuperAdmin-authorized catalog endpoints.
public sealed class AssetImportService(ICurrentAccount currentAccount, ITradingRepository repository)
{
    public const int MaximumFiles = 10;
    public const int MaximumAssets = 500;

    /// <summary>Compares the assets named in the files with the catalog. Saves nothing.</summary>
    public async Task<AssetImportOutcome<AssetImportPreview>> PreviewAsync(
        IReadOnlyList<BrokerFile> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is null)
        {
            return new(null, AssetImportError.AccountUnavailable);
        }

        if (files.Count is 0 or > MaximumFiles) { return new(null, AssetImportError.InvalidInput); }

        var assets = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (Freedom24Export.TryRead(file.Content) is not { } export)
            {
                return new(null, AssetImportError.UnsupportedFile, file.Name);
            }

            foreach (var asset in export.Assets)
            {
                if (assets.GetValueOrDefault(asset.Symbol) is null) { assets[asset.Symbol] = asset.Name; }
            }

            unsupported.UnionWith(export.UnsupportedTickers);
        }

        // The broker does not name the exchange, so a symbol on any exchange counts as already present.
        var existing = await repository.FindInstrumentsBySymbolAsync(assets.Keys.ToArray(), cancellationToken);
        var known = existing.Select(item => item.Symbol).ToHashSet(StringComparer.Ordinal);
        return new(new(assets.Where(item => !known.Contains(item.Key)).Select(item => new BrokerAsset(item.Key, item.Value)).ToList(),
            existing.Select(InstrumentDetails.From).ToList(), unsupported.ToList()));
    }

    /// <summary>Adds every asset the administrator completed, or none of them.</summary>
    public async Task<AssetImportOutcome<AssetImportResult>> AddAsync(AssetImportInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is null)
        {
            return new(null, AssetImportError.AccountUnavailable);
        }

        if (input.Instruments is null || input.Instruments.Count is 0 or > MaximumAssets)
        {
            return new(null, AssetImportError.InvalidInput);
        }

        var instruments = new List<Instrument>();
        var listings = new HashSet<(string Symbol, string ExchangeCode)>();
        var isins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in input.Instruments)
        {
            if (InstrumentService.Build(item) is not { } instrument)
            {
                return new(null, AssetImportError.InvalidInput, item?.Symbol);
            }

            if (!listings.Add((instrument.Symbol, instrument.ExchangeCode)) || instrument.Isin is { } isin && !isins.Add(isin))
            {
                return new(null, AssetImportError.Duplicate, instrument.Symbol);
            }

            instruments.Add(instrument);
        }

        return await repository.AddInstrumentsAsync(instruments, cancellationToken)
            ? new(new AssetImportResult(instruments.Select(InstrumentDetails.From).ToList()))
            : new(null, AssetImportError.Duplicate);
    }
}
