using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Application.MarketData;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// Tells administrators that the daily prices could not be loaded.
[ApiController]
[Authorize(Policy = AuthorizationPolicies.SuperAdmin)]
[Route("api/market-prices")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class MarketPricesController(MarketPriceService service) : ControllerBase
{
    /// <summary>Empty when every traded asset and the S&amp;P 500 have current prices.</summary>
    [HttpGet("problems")]
    public async Task<ActionResult<IReadOnlyList<MarketPriceProblem>>> GetProblems(CancellationToken cancellationToken) =>
        Ok(await service.FindProblemsAsync(cancellationToken));
}
