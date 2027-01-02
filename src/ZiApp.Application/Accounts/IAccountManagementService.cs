using ZiApp.Domain.Accounts;

namespace ZiApp.Application.Accounts;

public sealed record AccountDetails(
    Guid Id,
    string Email,
    string DisplayName,
    AccountRole Role,
    SupportedLanguage PreferredLanguage,
    bool IsActive,
    DateTimeOffset CreatedAtUtc);

public sealed record AccountPage(
    IReadOnlyList<AccountDetails> Items,
    int Page,
    int PageSize,
    int TotalCount);

public enum AccountError
{
    AccountUnavailable,
    NotFound,
    OwnAccount,
    EmailTaken,
    InvalidDetails,
    InvalidPassword,
    WrongPassword,
    TooManyAttempts,
    NameMismatch,
}

public sealed record AccountResult<T>(T? Value, AccountError? Error = null)
    where T : class;

/// <summary>
/// Changes to existing accounts. The first argument is always the domain account of the signed-in person.
/// Changing an email, password or role, or disabling or deleting an account, ends that account's sessions.
/// </summary>
public interface IAccountManagementService
{
    /// <summary>The current password is needed only when the email changes. Without a language it stays the same.</summary>
    Task<AccountResult<UserAccount>> UpdateOwnAsync(
        Guid accountId,
        string displayName,
        string email,
        SupportedLanguage? preferredLanguage,
        string? currentPassword,
        CancellationToken cancellationToken = default);

    Task<AccountResult<UserAccount>> ChangeOwnPasswordAsync(
        Guid accountId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);

    /// <summary>Replaces all personal settings. Administrators never see them in other accounts.</summary>
    Task<AccountResult<UserAccount>> PersonalizeOwnAsync(
        Guid accountId,
        Personalization personalization,
        CancellationToken cancellationToken = default);

    /// <summary>Lists every account except the administrator's own. Never includes portfolio data.</summary>
    Task<AccountPage> ListOthersAsync(
        Guid administratorId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<AccountResult<AccountDetails>> GetOtherAsync(
        Guid administratorId,
        Guid accountId,
        CancellationToken cancellationToken = default);

    /// <summary>Without a language it stays the same.</summary>
    Task<AccountResult<AccountDetails>> UpdateOtherAsync(
        Guid administratorId,
        Guid accountId,
        string displayName,
        string email,
        AccountRole role,
        SupportedLanguage? preferredLanguage,
        CancellationToken cancellationToken = default);

    Task<AccountResult<AccountDetails>> ResetPasswordAsync(
        Guid administratorId,
        Guid accountId,
        string newPassword,
        CancellationToken cancellationToken = default);

    Task<AccountResult<AccountDetails>> SetActiveAsync(
        Guid administratorId,
        Guid accountId,
        bool isActive,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Permanently deletes the account and everything it owns. The typed name must match the account.
    /// Stocks, exchange rates and splits are shared by everyone and stay.
    /// </summary>
    Task<AccountResult<AccountDetails>> DeleteAsync(
        Guid administratorId,
        Guid accountId,
        string confirmName,
        CancellationToken cancellationToken = default);
}