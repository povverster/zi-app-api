using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Application.MarketData;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// Shows administrators how the price source answers. Names no account or portfolio.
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

    /// <summary>Every traded asset and the S&amp;P 500 with the newest price and how the last update ended.</summary>
    [HttpGet("state")]
    public async Task<ActionResult<MarketPriceState>> GetState(CancellationToken cancellationToken) =>
        Ok(await service.GetStateAsync(cancellationToken));

    /// <summary>The answers of the last 90 days, the newest first.</summary>
    [HttpGet("answers")]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MarketPriceAnswers>> ListAnswers([FromQuery] MarketPriceAnswerQuery query, CancellationToken cancellationToken) =>
        await service.ListAnswersAsync(query, cancellationToken) is { } answers ? Ok(answers) : BadRequest();
}
