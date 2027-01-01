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
    /// <param name="year">Limits the total, the assets and the payments to one year.</param>
    [HttpGet]
    public async Task<ActionResult<DividendOverview>> Get(Guid portfolioId, [FromQuery] int? year, CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not { } owner) { return Unauthorized(); }
        return await repository.GetDividendsAsync(owner, portfolioId, year, cancellationToken) is { } dividends ? Ok(dividends) : NotFound();
    }
}
