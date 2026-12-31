using ZiApp.Application.Security;
using ZiApp.Application.Trading;
using ZiApp.Domain.Instruments;

namespace ZiApp.Application.BrokerImports;

public sealed record BrokerFile(string Name, Stream Content);

/// <param name="Name">The name in the catalog.</param>
/// <param name="FileName">The newest name in the files.</param>
public sealed record AssetRename(Guid Id, string Symbol, string Name, string FileName);

/// <param name="IsUsed">Someone's trades or dividends use the asset, so it cannot be deleted.</param>
/// <param name="Splits">Recorded splits that would be deleted with it.</param>
public sealed record AssetUsage(Guid Id, string Symbol, string Name, bool IsUsed, int Splits);

/// <param name="Renamed">Existing assets whose name differs from the files.</param>
/// <param name="NotInFiles">Every other asset of the catalog. A replacement deletes them, unless one is in use.</param>
public sealed record AssetImportPreview(IReadOnlyList<BrokerAsset> Missing, IReadOnlyList<InstrumentDetails> Existing,
    IReadOnlyList<string> UnsupportedTickers, IReadOnlyList<AssetRename> Renamed, IReadOnlyList<AssetUsage> NotInFiles);

public sealed record AssetNameInput(Guid Id, string Name);

public sealed record DeleteAssetsInput(IReadOnlyList<Guid> Ids);

/// <param name="Delete">Exactly the assets the administrator confirmed.</param>
public sealed record AssetImportInput(IReadOnlyList<InstrumentInput> Instruments,
    IReadOnlyList<AssetNameInput>? Names = null, IReadOnlyList<Guid>? Delete = null);

public sealed record AssetImportResult(IReadOnlyList<InstrumentDetails> Added, int Renamed, int Deleted);

public enum AssetImportError { AccountUnavailable, InvalidInput, UnsupportedFile, Duplicate, InUse, Changed }

/// <param name="Subject">The file name or symbols the error is about, when there are any.</param>
public sealed record AssetImportOutcome<T>(T? Value, AssetImportError? Error = null, string? Subject = null) where T : class;

// Called only through the SuperAdmin-authorized catalog endpoints.
public sealed class AssetImportService(
    ICurrentAccount currentAccount, ITradingRepository repository, IBrokerImportRepository imports)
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

        var existing = await repository.FindInstrumentsBySymbolAsync(assets.Keys.ToArray(), cancellationToken);
        var known = existing.Select(item => item.Symbol).ToHashSet(StringComparer.Ordinal);
        var renamed = existing.Select(item => new AssetRename(item.Id, item.Symbol, item.Name,
                Instrument.NormalizeName(assets[item.Symbol]) ?? item.Name))
            .Where(item => item.FileName != item.Name).ToList();
        return new(new(assets.Where(item => !known.Contains(item.Key)).Select(item => new BrokerAsset(item.Key, item.Value)).ToList(),
            existing.Select(InstrumentDetails.From).ToList(), unsupported.ToList(), renamed,
            await imports.ListAssetUsageAsync(assets.Keys.ToArray(), cancellationToken)));
    }

    /// <summary>Returns the whole catalog and which assets can be deleted.</summary>
    public async Task<AssetImportOutcome<IReadOnlyList<AssetUsage>>> ListUsageAsync(CancellationToken cancellationToken) =>
        await currentAccount.GetActiveAccountIdAsync(cancellationToken) is null ? new(null, AssetImportError.AccountUnavailable)
            : new(await imports.ListAssetUsageAsync([], cancellationToken));

    /// <summary>Adds, renames and deletes everything the administrator confirmed, or changes nothing.</summary>
    public async Task<AssetImportOutcome<AssetImportResult>> AddAsync(AssetImportInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is null)
        {
            return new(null, AssetImportError.AccountUnavailable);
        }

        var renames = input.Names ?? [];
        var deleted = input.Delete ?? [];
        if (input.Instruments is null || input.Instruments.Count > MaximumAssets
            || input.Instruments.Count + renames.Count + deleted.Count == 0
            || renames.Any(item => item is null || Instrument.NormalizeName(item.Name) is null)
            || renames.Select(item => item.Id).Concat(deleted).Distinct().Count() != renames.Count + deleted.Count)
        {
            return new(null, AssetImportError.InvalidInput);
        }

        var instruments = new List<Instrument>();
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        var isins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in input.Instruments)
        {
            if (InstrumentService.Build(item) is not { } instrument)
            {
                return new(null, AssetImportError.InvalidInput, item?.Symbol);
            }

            if (!symbols.Add(instrument.Symbol) || instrument.Isin is { } isin && !isins.Add(isin))
            {
                return new(null, AssetImportError.Duplicate, instrument.Symbol);
            }

            instruments.Add(instrument);
        }

        return await imports.ImportAssetsAsync(
            new(instruments, renames.ToDictionary(item => item.Id, item => item.Name), deleted), cancellationToken);
    }
}
