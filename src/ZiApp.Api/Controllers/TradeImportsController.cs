using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Security;
using ZiApp.Application.BrokerImports;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// Imports the stock and ETF trades of one Freedom24 "Trades" file into the owner's portfolio.
[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/portfolios/{portfolioId:guid}/trades/import")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
[ProducesResponseType(StatusCodes.Status409Conflict)]
public sealed class TradeImportsController(TradeImportService service) : ControllerBase
{
    // The public nginx site accepts 2 MB as well.
    private const int MaximumRequestBytes = 2 * 1024 * 1024;

    [HttpPost("preview")]
    [ValidateAntiforgeryHeader]
    [RequestSizeLimit(MaximumRequestBytes)]
    // The threshold keeps the upload in memory, because broker files must not reach the disk.
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumRequestBytes, MemoryBufferThreshold = MaximumRequestBytes)]
    [ProducesResponseType<TradeImportPreview>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TradeImportPreview>> Preview(Guid portfolioId, IFormFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        await using var content = file.OpenReadStream();
        return Result(await service.PreviewAsync(portfolioId, content, cancellationToken));
    }

    /// <summary>Takes the same file again with the version of its preview.</summary>
    [HttpPost]
    [ValidateAntiforgeryHeader]
    [RequestSizeLimit(MaximumRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumRequestBytes, MemoryBufferThreshold = MaximumRequestBytes)]
    [ProducesResponseType<TradeImportResult>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TradeImportResult>> Import(Guid portfolioId, IFormFile file,
        [FromForm] string version, [FromForm] bool replace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        await using var content = file.OpenReadStream();
        return Result(await service.ImportAsync(portfolioId, content, version, replace, cancellationToken));
    }

    private ActionResult Result<T>(TradeImportOutcome<T> outcome) where T : class
    {
        if (outcome.Value is not null) { return Ok(outcome.Value); }
        if (outcome.Error == TradeImportError.AccountUnavailable) { return Unauthorized(); }
        if (outcome.Error == TradeImportError.NotFound) { return NotFound(); }
        var (status, title) = outcome.Error switch
        {
            TradeImportError.UnsupportedFile => (400, "This file is not a Freedom24 Trades export in English."),
            TradeImportError.InvalidRow => (400, "One row of the file cannot be read exactly. Nothing was imported."),
            TradeImportError.NoTrades => (400, "This file has no stock or ETF trades."),
            TradeImportError.UnsupportedCurrency => (400, "Only USD instruments and portfolios are supported."),
            TradeImportError.Archived => (409, "Restore the portfolio before importing trades."),
            TradeImportError.NotReady => (409, "Assets or earlier purchases are missing. Nothing was imported."),
            TradeImportError.Changed => (409, "The portfolio or the file changed after the preview. Nothing was imported."),
            _ => throw new InvalidOperationException("The trade import returned no result."),
        };
        return Problem(statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["code"] = outcome.Error.ToString(), ["subject"] = outcome.Subject });
    }
}
