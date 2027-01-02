using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Application.Portfolios;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// The value of one portfolio or of all of them at daily closing prices. Nothing is changed here.
[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/portfolios")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
[ProducesResponseType(StatusCodes.Status409Conflict)]
public sealed class PortfolioValueController(PortfolioValueService service) : LedgerControllerBase
{
    /// <summary>All portfolios together, without archived ones. Both days or none. They limit only the chart and its summary.</summary>
    [HttpGet("value")]
    public Task<ActionResult<PortfolioValue>> GetAll([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken) =>
        ReadAsync(null, from, to, cancellationToken);

    /// <summary>One portfolio. Both days or none. They limit only the chart and its summary.</summary>
    [HttpGet("{portfolioId:guid}/value")]
    public Task<ActionResult<PortfolioValue>> Get(Guid portfolioId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        CancellationToken cancellationToken) => ReadAsync(portfolioId, from, to, cancellationToken);

    private async Task<ActionResult<PortfolioValue>> ReadAsync(Guid? portfolioId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        if (!DayPeriod.TryRead(from, to, out var period)) { return this.InvalidPeriod(); }
        var result = await service.GetAsync(portfolioId, period, cancellationToken);
        return result.Value is null ? Failure(result.Error) : Ok(result.Value);
    }
}
