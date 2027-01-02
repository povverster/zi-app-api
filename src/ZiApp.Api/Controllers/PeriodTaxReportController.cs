using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Security;
using ZiApp.Application.Reports;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// Sales, dividends and their tax for any dates. Nothing is stored, so the same dates give new figures after a correction.
[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/tax-report")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
[ProducesResponseType(StatusCodes.Status409Conflict)]
public sealed class PeriodTaxReportController(PeriodTaxReportService service) : ControllerBase
{
    /// <summary>The years to choose from, newest first. Never an empty list.</summary>
    [HttpGet("years")]
    public async Task<ActionResult<IReadOnlyList<int>>> Years(CancellationToken cancellationToken) =>
        await service.YearsAsync(cancellationToken) is { } years ? Ok(years) : Unauthorized();

    /// <param name="from">The first date, in the broker's calendar.</param>
    /// <param name="to">The last date. It can be later than today, up to the end of this year.</param>
    /// <param name="portfolioId">Leave it out for all portfolios, also archived ones.</param>
    [HttpGet]
    public async Task<ActionResult<PeriodTaxResult>> Get([FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] Guid? portfolioId,
        CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(portfolioId, from, to, cancellationToken);
        if (result.Value is not null) { return Ok(result.Value); }
        if (result.Error == ReportError.AccountUnavailable) { return Unauthorized(); }
        if (result.Error == ReportError.NotFound) { return NotFound(); }
        var (status, title) = result.Error switch
        {
            ReportError.InvalidInput => (400, "Choose dates from 2000 to the end of this year."),
            ReportError.UnsupportedCurrency => (400, "Only USD instruments and portfolios are supported."),
            ReportError.TooLarge => (409, "A portfolio has more trades or splits than a report supports."),
            ReportError.InvalidLedger => (409, "The trades cannot be calculated safely."),
            _ => throw new InvalidOperationException("The report operation returned no result.")
        };
        return Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = result.Error.ToString() });
    }
}
