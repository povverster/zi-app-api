using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Security;
using ZiApp.Application.Reports;
using ZiApp.Application.Security;
using ZiApp.Application.Trading;

namespace ZiApp.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/tax-settings/{year:int}")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
public sealed class TaxSettingsController(TaxSettingsService service) : ControllerBase
{
    [HttpPost]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType<TaxSettingsDetails>(StatusCodes.Status201Created)]
    public async Task<ActionResult<TaxSettingsDetails>> Save(int year, SaveTaxSettingsInput input, CancellationToken ct)
    {
        var result = await service.SaveAsync(year, input, ct);
        return result.Value is null ? Failure(result.Error)
            : StatusCode(StatusCodes.Status201Created, result.Value);
    }

    [HttpGet]
    [ProducesResponseType<TaxSettingsDetails>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TaxSettingsDetails>> Get(int year, CancellationToken ct)
    {
        var result = await service.LatestAsync(year, ct);
        return result.Value is null ? Failure(result.Error) : Ok(result.Value);
    }

    [HttpGet("history")]
    [ProducesResponseType<TradingPage<TaxSettingsDetails>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TradingPage<TaxSettingsDetails>>> History(int year, CancellationToken ct,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var result = await service.HistoryAsync(year, page, pageSize, ct);
        return result.Value is null ? Failure(result.Error) : Ok(result.Value);
    }

    private ActionResult Failure(ReportError? error) => error switch
    {
        ReportError.AccountUnavailable => Unauthorized(),
        ReportError.NotFound => NotFound(),
        ReportError.InvalidInput => Problem(statusCode: 400, title: "Invalid year, percentage or pagination.",
            extensions: new Dictionary<string, object?> { ["code"] = error.ToString() }),
        _ => throw new InvalidOperationException("The tax settings operation returned no result.")
    };
}
