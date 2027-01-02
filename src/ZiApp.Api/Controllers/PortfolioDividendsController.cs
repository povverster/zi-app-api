using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Security;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// The dividends of the latest cash statement with their totals. Nothing is changed here.
[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/portfolios/{portfolioId:guid}/dividends")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
public sealed class PortfolioDividendsController(ICurrentAccount account, IPortfolioCashRepository repository) : ControllerBase
{
    /// <summary>Both days or none. They limit all amounts, by the broker's calendar.</summary>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DividendOverview>> Get(Guid portfolioId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        CancellationToken cancellationToken)
    {
        if (!DayPeriod.TryRead(from, to, out var period)) { return this.InvalidPeriod(); }
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not { } owner) { return Unauthorized(); }
        return await repository.GetDividendsAsync(owner, portfolioId, period, cancellationToken) is { } dividends ? Ok(dividends) : NotFound();
    }
}
