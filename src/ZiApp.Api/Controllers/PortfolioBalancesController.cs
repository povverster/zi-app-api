using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Security;
using ZiApp.Application.Portfolios;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

// Account balances that the owner records by hand, compared with the same money in the S&P 500.
[ApiController]
[Authorize(Policy = AuthorizationPolicies.User)]
[Route("api/portfolios/{portfolioId:guid}/balances")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(StatusCodes.Status404NotFound)]
public sealed class PortfolioBalancesController(ICurrentAccount account, IPortfolioBalanceRepository repository, TimeProvider clock) : ControllerBase
{
    /// <summary>Both days or none. They limit only the summary.</summary>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<BalanceComparison>> List(Guid portfolioId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        CancellationToken cancellationToken)
    {
        if (from.HasValue != to.HasValue || from > to)
        {
            return Problem(statusCode: 400, title: "Supply both days of the period, the first one not after the last one.",
                extensions: new Dictionary<string, object?> { ["code"] = "InvalidPeriod" });
        }

        var period = from is { } first && to is { } last ? new DayPeriod(first, last) : null;
        return await RunAsync(owner => repository.GetAsync(owner, portfolioId, period, cancellationToken), cancellationToken);
    }

    /// <summary>Adds the record of a day that has none yet.</summary>
    [HttpPost]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BalanceComparison>> Add(Guid portfolioId, NewBalanceInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return BalanceBuilder.Build(portfolioId, input.Date, input.BalanceUsd, input.IndexLevel, clock.GetUtcNow()) is { } balance
            ? await RunAsync(owner => repository.AddAsync(owner, balance, cancellationToken), cancellationToken)
            : Failure(BalanceError.InvalidInput);
    }

    [HttpPut("{date}")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BalanceComparison>> Update(Guid portfolioId, DateOnly date, BalanceInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return BalanceBuilder.Build(portfolioId, date, input.BalanceUsd, input.IndexLevel, clock.GetUtcNow()) is { } balance
            ? await RunAsync(owner => repository.UpdateAsync(owner, balance, cancellationToken), cancellationToken)
            : Failure(BalanceError.InvalidInput);
    }

    [HttpPost("{date}/delete")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BalanceComparison>> Delete(Guid portfolioId, DateOnly date, CancellationToken cancellationToken) =>
        await RunAsync(owner => repository.DeleteAsync(owner, portfolioId, date, cancellationToken), cancellationToken);

    private async Task<ActionResult<BalanceComparison>> RunAsync(Func<Guid, Task<BalanceResult>> run, CancellationToken cancellationToken)
    {
        if (await account.GetActiveAccountIdAsync(cancellationToken) is not { } owner) { return Unauthorized(); }
        var result = await run(owner);
        return result.Value is null ? Failure(result.Error) : Ok(result.Value);
    }

    private ActionResult Failure(BalanceError? error)
    {
        if (error == BalanceError.NotFound) { return NotFound(); }
        var (status, title) = error switch
        {
            BalanceError.InvalidInput => (400, "Supply a day up to today, a balance in whole cents and an index level of at least 500."),
            BalanceError.Archived => (409, "Restore this portfolio before changing its balances."),
            BalanceError.DateTaken => (409, "This day already has a record."),
            _ => throw new InvalidOperationException("Unknown balance result."),
        };
        return Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = error.ToString() });
    }
}