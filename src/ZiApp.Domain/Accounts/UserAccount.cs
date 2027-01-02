using ZiApp.Domain.Common;

namespace ZiApp.Domain.Accounts;

public enum AccountRole
{
    User = 1,
    SuperAdmin = 2,
}

public enum SupportedLanguage
{
    English = 1,
    Ukrainian = 2,
    Russian = 3,
}

public sealed class UserAccount
{
    private UserAccount()
    {
    }

    public UserAccount(
        Guid id,
        string email,
        string displayName,
        AccountRole role,
        SupportedLanguage preferredLanguage,
        DateTimeOffset createdAtUtc)
    {
        Id = DomainGuard.RequiredId(id, nameof(id));
        UpdateProfile(displayName, email);
        Role = DomainGuard.DefinedEnum(role, nameof(role));
        PreferredLanguage = DomainGuard.DefinedEnum(preferredLanguage, nameof(preferredLanguage));
        CreatedAtUtc = createdAtUtc;
        IsActive = true;
    }

    public Guid Id { get; private set; }

    public string Email { get; private set; } = null!;

    public string NormalizedEmail { get; private set; } = null!;

    public string DisplayName { get; private set; } = null!;

    public AccountRole Role { get; private set; }

    public SupportedLanguage PreferredLanguage { get; private set; }

    /// <summary>Null until the person changes a setting for the first time.</summary>
    public Personalization? Personalization { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public void UpdateProfile(string displayName, string email)
    {
        string newDisplayName = DomainGuard.RequiredText(displayName, 200, nameof(displayName));
        Email = DomainGuard.RequiredText(email, 320, nameof(email));
        NormalizedEmail = Email.ToUpperInvariant();
        DisplayName = newDisplayName;
    }

    public void Personalize(Personalization personalization)
    {
        ArgumentNullException.ThrowIfNull(personalization);
        Personalization = personalization;
    }

    public void ChangeRole(AccountRole role)
    {
        Role = DomainGuard.DefinedEnum(role, nameof(role));
    }

    public void ChangeLanguage(SupportedLanguage preferredLanguage)
    {
        PreferredLanguage = DomainGuard.DefinedEnum(preferredLanguage, nameof(preferredLanguage));
    }

    public void Activate()
    {
        IsActive = true;
    }

    public void Deactivate()
    {
        IsActive = false;
    }
}