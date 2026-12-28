using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Security;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/portfolios/{portfolioId:guid}/performance/cash")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
public sealed class PortfolioCashController(ICurrentAccount account, IPortfolioCashRepository repository) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<CashStatementDetails>> Get(Guid portfolioId, [FromQuery] int? revision, CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not Guid owner) { return Unauthorized(); }
        return ResponseFor(await repository.GetAsync(owner, portfolioId, revision, cancellationToken));
    }

    [HttpPut]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CashStatementDetails>> Save(Guid portfolioId, CashStatementInput input, CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not Guid owner) { return Unauthorized(); }
        return ResponseFor(await repository.SaveAsync(owner, portfolioId, input, cancellationToken));
    }

    private ActionResult<CashStatementDetails> ResponseFor(CashResult result) => result.Error switch
    {
        null => Ok(result.Value),
        CashError.NotFound => NotFound(),
        CashError.Archived => Problem(statusCode: 409, title: "Restore this portfolio before editing its cash statement."),
        CashError.StaleRevision => Problem(statusCode: 409, title: "Read the latest cash statement before saving changes."),
        CashError.InvalidInput => Problem(statusCode: 400, title: "Invalid opening balance, coverage or cash movement."),
        _ => throw new InvalidOperationException("Unknown cash statement result."),
    };
}
