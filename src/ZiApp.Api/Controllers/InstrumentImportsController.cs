using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Security;
using ZiApp.Application.BrokerImports;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// Adds, renames and deletes catalog stocks and ETFs from broker files. It never reads or saves anyone's operations.
[ApiController]
[Authorize(Policy = AuthorizationPolicies.SuperAdmin)]
[Route("api/instruments/import")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class InstrumentImportsController(AssetImportService service) : ControllerBase
{
    // The public nginx site accepts 2 MB as well.
    private const int MaximumRequestBytes = 2 * 1024 * 1024;

    [HttpPost("preview")]
    [ValidateAntiforgeryHeader]
    [RequestSizeLimit(MaximumRequestBytes)]
    // The threshold keeps uploads in memory: broker files hold names and account numbers and must not reach the disk.
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumRequestBytes, MemoryBufferThreshold = MaximumRequestBytes)]
    [ProducesResponseType<AssetImportPreview>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AssetImportPreview>> Preview(List<IFormFile> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        var streams = new List<BrokerFile>();
        try
        {
            foreach (var file in files) { streams.Add(new(file.FileName, file.OpenReadStream())); }
            var result = await service.PreviewAsync(streams, cancellationToken);
            return result.Value is null ? Failure(result.Error, result.Subject) : Ok(result.Value);
        }
        finally
        {
            foreach (var stream in streams) { await stream.Content.DisposeAsync(); }
        }
    }

    [HttpPost]
    [ValidateAntiforgeryHeader]
    [RequestSizeLimit(512 * 1024)]
    [ProducesResponseType<AssetImportResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AssetImportResult>> Add(AssetImportInput input, CancellationToken cancellationToken)
    {
        var result = await service.AddAsync(input, cancellationToken);
        return result.Value is null ? Failure(result.Error, result.Subject) : Ok(result.Value);
    }

    /// <summary>Lists the catalog for administrators. Regular users must not learn what others hold.</summary>
    [HttpGet("/api/instruments/usage")]
    public async Task<ActionResult<IReadOnlyList<AssetUsage>>> Usage(CancellationToken cancellationToken)
    {
        var result = await service.ListUsageAsync(cancellationToken);
        return result.Value is null ? Failure(result.Error, result.Subject) : Ok(result.Value);
    }

    /// <summary>Deletes all of these assets, or none when any trade or dividend uses one of them.</summary>
    [HttpPost("/api/instruments/delete")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType<AssetImportResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ActionResult<AssetImportResult>> Delete(DeleteAssetsInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Add(new([], Delete: input.Ids), cancellationToken);
    }

    private ActionResult Failure(AssetImportError? error, string? subject)
    {
        if (error == AssetImportError.AccountUnavailable) { return Unauthorized(); }
        var (status, title) = error switch
        {
            AssetImportError.UnsupportedFile => (400, "This file is not a Freedom24 Trades or cash flow export in English."),
            AssetImportError.InvalidInput => (400, "Invalid input. Check the files, names and ISINs."),
            AssetImportError.Duplicate => (409, "An asset with the same symbol or ISIN already exists. Nothing was changed."),
            AssetImportError.InUse => (409, "Assets that trades or dividends use cannot be deleted. Nothing was changed."),
            AssetImportError.Changed => (409, "The catalog changed after the preview. Nothing was changed."),
            _ => throw new InvalidOperationException("The asset import returned no result."),
        };
        return Problem(statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["code"] = error.ToString(), ["subject"] = subject });
    }
}
