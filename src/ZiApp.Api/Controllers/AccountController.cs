using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Api.Accounts;
using ZiApp.Api.Security;
using ZiApp.Application.Accounts;
using ZiApp.Application.Security;
using ZiApp.Domain.Accounts;
using ZiApp.Infrastructure.Identity;

namespace ZiApp.Api.Controllers;

/// <summary>The signed-in person's own account, for both roles. GET /api/auth/me reads it.</summary>
[ApiController]
[Authorize]
[Route("api/account")]
public sealed class AccountController(
    IAccountManagementService accounts,
    ICurrentAccount currentAccount,
    SignInManager<ApplicationUser> signInManager,
    ILogger<AccountController> logger) : AccountControllerBase
{
    [HttpPut]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AccountResponse>> Update(
        UpdateOwnAccountRequest request,
        CancellationToken cancellationToken)
    {
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is not Guid accountId)
        {
            return Unauthorized();
        }

        return await FinishAsync(
            await accounts.UpdateOwnAsync(
                accountId, request.DisplayName, request.Email, request.PreferredLanguage, request.CurrentPassword,
                cancellationToken),
            "details changed");
    }

    [HttpPost("password")]
    [ValidateAntiforgeryHeader]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AccountResponse>> ChangePassword(
        ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is not Guid accountId)
        {
            return Unauthorized();
        }

        return await FinishAsync(
            await accounts.ChangeOwnPasswordAsync(
                accountId, request.CurrentPassword, request.NewPassword, cancellationToken),
            "password changed");
    }

    [HttpPut("personalization")]
    [ValidateAntiforgeryHeader]
    public async Task<ActionResult<AccountResponse>> Personalize(
        PersonalizationRequest request,
        CancellationToken cancellationToken)
    {
        if (await currentAccount.GetActiveAccountIdAsync(cancellationToken) is not Guid accountId)
        {
            return Unauthorized();
        }

        AccountResult<UserAccount> result = await accounts.PersonalizeOwnAsync(
            accountId, new Personalization(request.Mode, request.Theme, request.Hue), cancellationToken);
        return result.Value is null ? Failure(result.Error) : Ok(AccountResponse.From(result.Value));
    }

    private async Task<ActionResult<AccountResponse>> FinishAsync(
        AccountResult<UserAccount> result,
        string change)
    {
        if (result.Value is null)
        {
            return Failure(result.Error);
        }

        // An email or password change ends every session. Keep this browser signed in.
        if (await signInManager.UserManager.GetUserAsync(User) is ApplicationUser user)
        {
            await signInManager.RefreshSignInAsync(user);
        }

        LogChange(logger, result.Value.Id, change, result.Value.Id);
        return Ok(AccountResponse.From(result.Value));
    }
}