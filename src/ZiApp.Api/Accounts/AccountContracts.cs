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

    /// <summary>The language after a sign-in. Without it the saved one stays.</summary>
    [EnumDataType(typeof(SupportedLanguage))]
    public SupportedLanguage? PreferredLanguage { get; init; }

    /// <summary>Required only when the email changes.</summary>
    [StringLength(256)]
    public string? CurrentPassword { get; init; }
}

/// <summary>Replaces all personal settings. A missing setting follows the device or the app.</summary>
public sealed class PersonalizationRequest
{
    /// <summary>Without it the app is light or dark like the device.</summary>
    [EnumDataType(typeof(ColorMode))]
    public ColorMode? Mode { get; init; }

    /// <summary>A color theme of the web app, such as blue.</summary>
    [StringLength(Personalization.ThemeMaximumLength, MinimumLength = 1)]
    [RegularExpression("[a-z]+")]
    public string? Theme { get; init; }

    /// <summary>The person's own color, in degrees on the color wheel.</summary>
    [Range(0, Personalization.MaximumHue)]
    public int? Hue { get; init; }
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

    /// <summary>The language after a sign-in. Without it the saved one stays.</summary>
    [EnumDataType(typeof(SupportedLanguage))]
    public SupportedLanguage? PreferredLanguage { get; init; }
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
    bool IsActive,
    Personalization Personalization)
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
            account.IsActive,
            account.Personalization ?? new(null, null, null));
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
            account.IsActive,
            new(null, null, null));
    }
}