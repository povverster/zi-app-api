using System.ComponentModel.DataAnnotations;

using ZiApp.Application.Accounts;
using ZiApp.Domain.Accounts;

namespace ZiApp.Api.Accounts;

public sealed class LoginRequest
{
    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; init; } = string.Empty;

    [Required]
    [StringLength(256)]
    public string Password { get; init; } = string.Empty;
}

public sealed class CreateAccountRequest
{
    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; init; } = string.Empty;

    [Required]
    [StringLength(200)]
    public string DisplayName { get; init; } = string.Empty;

    [Required]
    [StringLength(256, MinimumLength = 12)]
    public string Password { get; init; } = string.Empty;

    public AccountRole Role { get; init; }

    public SupportedLanguage PreferredLanguage { get; init; }
}

public sealed class UpdateOwnAccountRequest
{
    [Required]
    [StringLength(200)]
    public string DisplayName { get; init; } = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; init; } = string.Empty;

    /// <summary>Required only when the email changes.</summary>
    [StringLength(256)]
    public string? CurrentPassword { get; init; }
}

public sealed class ChangePasswordRequest
{
    [Required]
    [StringLength(256)]
    public string CurrentPassword { get; init; } = string.Empty;

    [Required]
    [StringLength(256)]
    public string NewPassword { get; init; } = string.Empty;
}

public sealed class ListAccountsRequest
{
    [Range(1, 1_000_000)]
    public int Page { get; init; } = 1;

    [Range(1, 100)]
    public int PageSize { get; init; } = 20;
}

public sealed class UpdateAccountRequest
{
    [Required]
    [StringLength(200)]
    public string DisplayName { get; init; } = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; init; } = string.Empty;

    public AccountRole Role { get; init; }
}

public sealed class ResetPasswordRequest
{
    [Required]
    [StringLength(256)]
    public string NewPassword { get; init; } = string.Empty;
}

public sealed class DeleteAccountRequest
{
    /// <summary>The account's current name, typed by the administrator to confirm the deletion.</summary>
    [Required]
    [StringLength(200)]
    public string ConfirmName { get; init; } = string.Empty;
}

public sealed record CsrfTokenResponse(string Token);

public sealed record AccountResponse(
    Guid Id,
    string Email,
    string DisplayName,
    AccountRole Role,
    SupportedLanguage PreferredLanguage,
    bool IsActive)
{
    public static AccountResponse From(UserAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);

        return new AccountResponse(
            account.Id,
            account.Email,
            account.DisplayName,
            account.Role,
            account.PreferredLanguage,
            account.IsActive);
    }

    public static AccountResponse From(AccountDetails account)
    {
        ArgumentNullException.ThrowIfNull(account);

        return new AccountResponse(
            account.Id,
            account.Email,
            account.DisplayName,
            account.Role,
            account.PreferredLanguage,
            account.IsActive);
    }

    public static AccountResponse From(ProvisionedAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);

        return new AccountResponse(
            account.Id,
            account.Email,
            account.DisplayName,
            account.Role,
            account.PreferredLanguage,
            account.IsActive);
    }
}