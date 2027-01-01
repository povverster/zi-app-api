using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Security;
using ZiApp.Application.BrokerImports;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// Imports deposits, dividends and broker fees of one Freedom24 "cash flow" file into the owner's cash statement.
[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/portfolios/{portfolioId:guid}/performance/cash/import")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
[ProducesResponseType(StatusCodes.Status409Conflict)]
public sealed class CashImportsController(CashImportService service) : ControllerBase
{
    // The public nginx site accepts 2 MB for both files together.
    private const int MaximumRequestBytes = 2 * 1024 * 1024;

    [HttpPost("preview")]
    [ValidateAntiforgeryHeader]
    [RequestSizeLimit(MaximumRequestBytes)]
    // The threshold keeps the uploads in memory, because broker files must not reach the disk.
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumRequestBytes, MemoryBufferThreshold = MaximumRequestBytes)]
    [ProducesResponseType<CashImportPreview>(StatusCodes.Status200OK)]
    public async Task<ActionResult<CashImportPreview>> Preview(
        Guid portfolioId, IFormFile file, IFormFile trades, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(trades);
        await using var cashContent = file.OpenReadStream();
        await using var tradesContent = trades.OpenReadStream();
        return Result(await service.PreviewAsync(portfolioId, cashContent, tradesContent, cancellationToken));
    }

    /// <summary>Takes the same files again with the version of their preview.</summary>
    [HttpPost]
    [ValidateAntiforgeryHeader]
    [RequestSizeLimit(MaximumRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumRequestBytes, MemoryBufferThreshold = MaximumRequestBytes)]
    [ProducesResponseType<CashImportResult>(StatusCodes.Status200OK)]
    public async Task<ActionResult<CashImportResult>> Import(Guid portfolioId, IFormFile file, IFormFile trades,
        [FromForm] string version, [FromForm] bool replace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(trades);
        await using var cashContent = file.OpenReadStream();
        await using var tradesContent = trades.OpenReadStream();
        return Result(await service.ImportAsync(portfolioId, cashContent, tradesContent, version, replace, cancellationToken));
    }

    private ActionResult Result<T>(CashImportOutcome<T> outcome) where T : class
    {
        if (outcome.Value is not null) { return Ok(outcome.Value); }
        if (outcome.Error == CashImportError.AccountUnavailable) { return Unauthorized(); }
        if (outcome.Error == CashImportError.NotFound) { return NotFound(); }
        var (status, title) = outcome.Error switch
        {
            CashImportError.UnsupportedFile => (400, "The first file is not a Freedom24 cash flow export in English."),
            CashImportError.InvalidRow => (400, "One row of the cash flow file cannot be read exactly. Nothing was imported."),
            CashImportError.UnsupportedTradesFile => (400, "The second file is not a Freedom24 Trades export in English."),
            CashImportError.InvalidTradesRow => (400, "One row of the Trades file cannot be read exactly. Nothing was imported."),
            CashImportError.UnfundedConversion => (400, "A currency exchange sells more euros than the cash flow file contains."),
            CashImportError.NoOperations => (400, "The cash flow file has no deposits, dividends or fees."),
            CashImportError.UnsupportedCurrency => (400, "Only USD instruments and portfolios are supported."),
            CashImportError.Archived => (409, "Restore the portfolio before importing cash operations."),
            CashImportError.NotReady => (409, "Assets are missing or an operation is not supported. Nothing was imported."),
            CashImportError.Changed => (409, "The portfolio or the files changed after the preview. Nothing was imported."),
            _ => throw new InvalidOperationException("The cash import returned no result."),
        };
        return Problem(statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["code"] = outcome.Error.ToString(), ["subject"] = outcome.Subject });
    }
}