using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Accounts;
using ZiApp.Api.Security;
using ZiApp.Application.Accounts;
using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.SuperAdmin)]
[Route("api/admin/accounts")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AdminAccountsController(
    IAccountProvisioningService provisioningService,
    IAccountManagementService accounts,
    ICurrentAccount currentAccount,
    ILogger<AdminAccountsController> logger) : AccountControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AccountPage>> List(
        [FromQuery] ListAccountsRequest request,
        CancellationToken cancellationToken)
    {
        return await currentAccount.GetActiveAccountIdAsync(cancellationToken) is Guid administratorId
            ? Ok(await accounts.ListOthersAsync(administratorId, request.Page, request.PageSize, cancellationToken))
            : Unauthorized();
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AccountDetails>> Get(Guid id, CancellationToken cancellationToken)
    {
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is not Guid administratorId)
        {
            return Unauthorized();
        }

        AccountResult<AccountDetails> result = await accounts.GetOtherAsync(administratorId, id, cancellationToken);
        return result.Value is null ? Failure(result.Error) : Ok(result.Value);
    }

    [HttpPost]
    [ValidateAntiforgeryHeader]
    public async Task<ActionResult<AccountResponse>> Create(
        CreateAccountRequest request,
        CancellationToken cancellationToken)
    {
        AccountProvisioningResult result = await provisioningService.ProvisionAsync(
            new ProvisionAccountCommand(
                request.Email,
                request.DisplayName,
                request.Password,
                request.Role,
                request.PreferredLanguage),
            cancellationToken);

        if (!result.Succeeded || result.Account is null)
        {
            foreach (string error in result.Errors)
            {
                ModelState.AddModelError(nameof(request.Email), error);
            }

            return ValidationProblem(ModelState);
        }

        AccountResponse response = AccountResponse.From(result.Account);
        return Created($"/api/admin/accounts/{response.Id}", response);
    }

    [HttpPut("{id:guid}")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ActionResult<AccountDetails>> Update(
        Guid id,
        UpdateAccountRequest request,
        CancellationToken cancellationToken)
    {
        return ChangeAsync(id, $"details saved with role {request.Role}", administratorId => accounts.UpdateOtherAsync(
            administratorId, id, request.DisplayName, request.Email, request.Role, request.PreferredLanguage, cancellationToken),
            cancellationToken);
    }

    [HttpPost("{id:guid}/password")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ActionResult<AccountDetails>> ResetPassword(
        Guid id,
        ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        return ChangeAsync(id, "password reset", administratorId => accounts.ResetPasswordAsync(
            administratorId, id, request.NewPassword, cancellationToken), cancellationToken);
    }

    [HttpPost("{id:guid}/disable")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ActionResult<AccountDetails>> Disable(Guid id, CancellationToken cancellationToken)
    {
        return ChangeAsync(id, "disabled", administratorId => accounts.SetActiveAsync(
            administratorId, id, false, cancellationToken), cancellationToken);
    }

    [HttpPost("{id:guid}/enable")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ActionResult<AccountDetails>> Enable(Guid id, CancellationToken cancellationToken)
    {
        return ChangeAsync(id, "enabled", administratorId => accounts.SetActiveAsync(
            administratorId, id, true, cancellationToken), cancellationToken);
    }

    [HttpPost("{id:guid}/delete")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(
        Guid id,
        DeleteAccountRequest request,
        CancellationToken cancellationToken)
    {
        ActionResult<AccountDetails> result = await ChangeAsync(id, "deleted", administratorId => accounts.DeleteAsync(
            administratorId, id, request.ConfirmName, cancellationToken), cancellationToken);
        return result.Result is OkObjectResult ? NoContent() : result.Result!;
    }

    private async Task<ActionResult<AccountDetails>> ChangeAsync(
        Guid id,
        string change,
        Func<Guid, Task<AccountResult<AccountDetails>>> action,
        CancellationToken cancellationToken)
    {
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is not Guid administratorId)
        {
            return Unauthorized();
        }

        AccountResult<AccountDetails> result = await action(administratorId);
        if (result.Value is null)
        {
            return Failure(result.Error);
        }

        LogChange(logger, id, change, administratorId);
        return Ok(result.Value);
    }
}