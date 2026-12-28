using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Application.Ledger;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/portfolios/{portfolioId:guid}/performance")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
[ProducesResponseType(StatusCodes.Status409Conflict)]
public sealed class PerformanceController(PerformanceService service) : LedgerControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PerformanceSeries>> Get(Guid portfolioId, [FromQuery] DateOnly from,
        [FromQuery] DateOnly to, CancellationToken cancellationToken)
    {
        if (!UsEquityCalendar.Supports(from, to))
        {
            return Problem(statusCode: 400, title: "Supply an ordered date range within the 2022-2028 US session calendar.");
        }

        var result = await service.GetAsync(portfolioId, from, to, cancellationToken);
        return result.Value is null ? Failure(result.Error) : Ok(result.Value);
    }
}
