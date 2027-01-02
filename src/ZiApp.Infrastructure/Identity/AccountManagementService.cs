using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

using Npgsql;

using ZiApp.Application.Accounts;
using ZiApp.Domain.Accounts;
using ZiApp.Domain.Portfolios;
using ZiApp.Infrastructure.Persistence;

namespace ZiApp.Infrastructure.Identity;

public sealed class AccountManagementService(
    ApplicationDbContext dbContext,
    UserManager<ApplicationUser> userManager) : IAccountManagementService
{
    // Account changes run one at a time. An administrator cannot change their own role or status, and
    // is checked again under this lock, so the one making a change always remains a super administrator.
    private const long WriteLockKey = 0x5A494143434F554E;

    public Task<AccountResult<UserAccount>> UpdateOwnAsync(
        Guid accountId,
        string displayName,
        string email,
        SupportedLanguage? preferredLanguage,
        string? currentPassword,
        CancellationToken cancellationToken = default)
    {
        return ChangeOwnAsync(accountId, async user =>
        {
            if (!AreValidDetails(displayName, email))
            {
                return AccountError.InvalidDetails;
            }

            bool emailChanges = email.Trim() != user.Account.Email;
            if (emailChanges
                && await CheckPasswordAsync(user, currentPassword ?? string.Empty) is AccountError passwordError)
            {
                return passwordError;
            }

            return await UpdateDetailsAsync(
                user, displayName, email, user.Account.Role, preferredLanguage, cancellationToken);
        }, cancellationToken);
    }

    public Task<AccountResult<UserAccount>> ChangeOwnPasswordAsync(
        Guid accountId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        return ChangeOwnAsync(accountId, async user =>
            await CheckPasswordAsync(user, currentPassword) ?? await SetPasswordAsync(user, newPassword),
            cancellationToken);
    }

    public Task<AccountResult<UserAccount>> PersonalizeOwnAsync(
        Guid accountId,
        Personalization personalization,
        CancellationToken cancellationToken = default)
    {
        return ChangeOwnAsync(accountId, async user =>
        {
            user.Account.Personalize(personalization);
            await dbContext.SaveChangesAsync(cancellationToken);
            return null;
        }, cancellationToken);
    }

    public async Task<AccountPage> ListOthersAsync(
        Guid administratorId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        IQueryable<UserAccount> query = dbContext.UserAccounts
            .AsNoTracking()
            .Where(account => account.Id != administratorId);
        int totalCount = await query.CountAsync(cancellationToken);
        List<UserAccount> accounts = await query
            .OrderBy(account => account.CreatedAtUtc)
            .ThenBy(account => account.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new AccountPage([.. accounts.Select(Details)], page, pageSize, totalCount);
    }

    public async Task<AccountResult<AccountDetails>> GetOtherAsync(
        Guid administratorId,
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        if (accountId == administratorId)
        {
            return new(null, AccountError.OwnAccount);
        }

        UserAccount? account = await dbContext.UserAccounts
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == accountId, cancellationToken);
        return account is null ? new(null, AccountError.NotFound) : new(Details(account));
    }

    public Task<AccountResult<AccountDetails>> UpdateOtherAsync(
        Guid administratorId,
        Guid accountId,
        string displayName,
        string email,
        AccountRole role,
        SupportedLanguage? preferredLanguage,
        CancellationToken cancellationToken = default)
    {
        return ChangeOtherAsync(administratorId, accountId, async user =>
            AreValidDetails(displayName, email) && Enum.IsDefined(role)
                ? await UpdateDetailsAsync(user, displayName, email, role, preferredLanguage, cancellationToken)
                : AccountError.InvalidDetails,
            cancellationToken);
    }

    public Task<AccountResult<AccountDetails>> ResetPasswordAsync(
        Guid administratorId,
        Guid accountId,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        return ChangeOtherAsync(administratorId, accountId, async user =>
        {
            if (await SetPasswordAsync(user, newPassword) is AccountError error)
            {
                return error;
            }

            // A person who locked themselves out can use the new password at once.
            ThrowIfFailed(await userManager.SetLockoutEndDateAsync(user, null));
            ThrowIfFailed(await userManager.ResetAccessFailedCountAsync(user));
            return null;
        }, cancellationToken);
    }

    public Task<AccountResult<AccountDetails>> SetActiveAsync(
        Guid administratorId,
        Guid accountId,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        return ChangeOtherAsync(administratorId, accountId, async user =>
        {
            if (user.Account.IsActive != isActive)
            {
                if (isActive)
                {
                    user.Account.Activate();
                }
                else
                {
                    user.Account.Deactivate();
                }

                ThrowIfFailed(await userManager.UpdateSecurityStampAsync(user));
            }

            return null;
        }, cancellationToken);
    }

    public Task<AccountResult<AccountDetails>> DeleteAsync(
        Guid administratorId,
        Guid accountId,
        string confirmName,
        CancellationToken cancellationToken = default)
    {
        return ChangeOtherAsync(administratorId, accountId, async user =>
        {
            if (!string.Equals(
                SingleSpaced(confirmName), SingleSpaced(user.Account.DisplayName), StringComparison.Ordinal))
            {
                return AccountError.NameMismatch;
            }

            await DeleteWithRecordsAsync(accountId, cancellationToken);
            return null;
        }, cancellationToken);
    }

    private async Task DeleteWithRecordsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        // Same lock order as the ledger writers: ledger, portfolios, account. Then nothing can be
        // added for this account while its records are being removed.
        await LedgerWriteLock.ExclusiveAsync(dbContext, cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT id FROM portfolios WHERE owner_account_id = {accountId} ORDER BY id FOR UPDATE", cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT id FROM user_accounts WHERE id = {accountId} FOR UPDATE", cancellationToken);

        // Every link to an account or portfolio is restricted. A table missing here makes the
        // database refuse the whole deletion instead of leaving part of it behind.
        await dbContext.ConfiguredTaxReports
            .Where(report => report.Settings.OwnerAccountId == accountId
                || report.SourceReport.Portfolio.OwnerAccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.TaxCalculationRuns
            .Where(run => run.Portfolio.OwnerAccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.TaxSettingsRevisions
            .Where(settings => settings.OwnerAccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.AnnualPreparationDrafts
            .Where(draft => draft.OwnerAccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken);

        IQueryable<Guid> portfolios = dbContext.Portfolios
            .Where(portfolio => portfolio.OwnerAccountId == accountId)
            .Select(portfolio => portfolio.Id);
        IQueryable<Guid> statements = dbContext.Set<PortfolioCashStatement>()
            .Where(statement => portfolios.Contains(statement.PortfolioId))
            .Select(statement => statement.Id);
        IQueryable<Guid> trades = dbContext.InvestmentTransactions
            .Where(trade => portfolios.Contains(trade.PortfolioId))
            .Select(trade => trade.Id);
        await dbContext.Set<PortfolioCashMovement>()
            .Where(movement => statements.Contains(movement.StatementId))
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.Set<PortfolioCashStatement>()
            .Where(statement => portfolios.Contains(statement.PortfolioId))
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.Set<PortfolioBalance>()
            .Where(balance => portfolios.Contains(balance.PortfolioId))
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.TradeCorrections
            .Where(correction => trades.Contains(correction.OriginalTradeId))
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.InvestmentTransactions
            .Where(trade => portfolios.Contains(trade.PortfolioId))
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.Portfolios
            .Where(portfolio => portfolio.OwnerAccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken);

        // Splits belong to the shared catalog and other people's results depend on them.
        await dbContext.StockSplits
            .Where(split => split.RecordedByAccountId == accountId)
            .ExecuteUpdateAsync(
                set => set.SetProperty(split => split.RecordedByAccountId, (Guid?)null), cancellationToken);

        await dbContext.Users
            .Where(login => login.AccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.UserAccounts
            .Where(account => account.Id == accountId)
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>A page shows repeated spaces as one, so a person can only type them that way.</summary>
    private static string SingleSpaced(string name)
    {
        return string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private Task<AccountResult<UserAccount>> ChangeOwnAsync(
        Guid accountId,
        Func<ApplicationUser, Task<AccountError?>> change,
        CancellationToken cancellationToken)
    {
        return RunAsync(async () =>
        {
            ApplicationUser? user = await FindAsync(accountId, cancellationToken);
            return user is { Account.IsActive: true }
                ? await ApplyAsync(user, change, account => account)
                : new(null, AccountError.AccountUnavailable);
        }, cancellationToken);
    }

    private Task<AccountResult<AccountDetails>> ChangeOtherAsync(
        Guid administratorId,
        Guid accountId,
        Func<ApplicationUser, Task<AccountError?>> change,
        CancellationToken cancellationToken)
    {
        return RunAsync(async () =>
        {
            bool isAdministrator = await dbContext.UserAccounts.AnyAsync(
                account => account.Id == administratorId
                    && account.IsActive
                    && account.Role == AccountRole.SuperAdmin,
                cancellationToken);
            if (!isAdministrator)
            {
                return new(null, AccountError.AccountUnavailable);
            }

            if (accountId == administratorId)
            {
                return new(null, AccountError.OwnAccount);
            }

            ApplicationUser? user = await FindAsync(accountId, cancellationToken);
            return user is null ? new(null, AccountError.NotFound) : await ApplyAsync(user, change, Details);
        }, cancellationToken);
    }

    private async Task<AccountResult<T>> RunAsync<T>(
        Func<Task<AccountResult<T>>> action,
        CancellationToken cancellationToken)
        where T : class
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({WriteLockKey})", cancellationToken);
        // Read the current rows after waiting for the lock, not what an earlier check loaded.
        dbContext.ChangeTracker.Clear();

        try
        {
            AccountResult<T> result = await action();
            // Also after a refusal: a wrong current password must count towards the lockout.
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "ux_user_accounts_normalized_email" or "ux_auth_users_normalized_user_name",
            })
        {
            // Account creation does not take the lock, so the database has the last word on a new email.
            await transaction.RollbackAsync(CancellationToken.None);
            dbContext.ChangeTracker.Clear();
            return new(null, AccountError.EmailTaken);
        }
    }

    private static async Task<AccountResult<T>> ApplyAsync<T>(
        ApplicationUser user,
        Func<ApplicationUser, Task<AccountError?>> change,
        Func<UserAccount, T> read)
        where T : class
    {
        AccountError? error = await change(user);
        return error is null ? new(read(user.Account)) : new(null, error);
    }

    private Task<ApplicationUser?> FindAsync(Guid accountId, CancellationToken cancellationToken)
    {
        return dbContext.Users
            .Include(user => user.Account)
            .SingleOrDefaultAsync(user => user.AccountId == accountId, cancellationToken);
    }

    private async Task<AccountError?> UpdateDetailsAsync(
        ApplicationUser user,
        string displayName,
        string email,
        AccountRole role,
        SupportedLanguage? preferredLanguage,
        CancellationToken cancellationToken)
    {
        email = email.Trim();
        AccountRole previousRole = user.Account.Role;
        bool emailChanges = email != user.Account.Email;

        if (emailChanges)
        {
            string normalizedEmail = userManager.NormalizeEmail(email)!;
            if (await dbContext.Users.AnyAsync(
                other => other.Id != user.Id
                    && (other.NormalizedEmail == normalizedEmail
                        || other.Account.NormalizedEmail == normalizedEmail),
                cancellationToken))
            {
                return AccountError.EmailTaken;
            }

            (string? previousEmail, string? previousUserName) = (user.Email, user.UserName);
            user.Email = user.UserName = email;
            foreach (IUserValidator<ApplicationUser> validator in userManager.UserValidators)
            {
                if (!(await validator.ValidateAsync(userManager, user)).Succeeded)
                {
                    (user.Email, user.UserName) = (previousEmail, previousUserName);
                    return AccountError.InvalidDetails;
                }
            }
        }

        user.Account.UpdateProfile(displayName, email);
        user.Account.ChangeRole(role);
        user.Account.ChangeLanguage(preferredLanguage ?? user.Account.PreferredLanguage);
        await dbContext.SaveChangesAsync(cancellationToken);

        if (role != previousRole)
        {
            ThrowIfFailed(await userManager.RemoveFromRoleAsync(user, previousRole.ToString()));
            ThrowIfFailed(await userManager.AddToRoleAsync(user, role.ToString()));
        }

        if (emailChanges || role != previousRole)
        {
            ThrowIfFailed(await userManager.UpdateSecurityStampAsync(user));
        }

        return null;
    }

    private async Task<AccountError?> CheckPasswordAsync(ApplicationUser user, string password)
    {
        if (await userManager.IsLockedOutAsync(user))
        {
            return AccountError.TooManyAttempts;
        }

        if (await userManager.CheckPasswordAsync(user, password))
        {
            ThrowIfFailed(await userManager.ResetAccessFailedCountAsync(user));
            return null;
        }

        ThrowIfFailed(await userManager.AccessFailedAsync(user));
        return await userManager.IsLockedOutAsync(user)
            ? AccountError.TooManyAttempts
            : AccountError.WrongPassword;
    }

    private async Task<AccountError?> SetPasswordAsync(ApplicationUser user, string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length > 256)
        {
            return AccountError.InvalidPassword;
        }

        foreach (IPasswordValidator<ApplicationUser> validator in userManager.PasswordValidators)
        {
            if (!(await validator.ValidateAsync(userManager, user, password)).Succeeded)
            {
                return AccountError.InvalidPassword;
            }
        }

        // Also replaces the security stamp, which ends the account's sessions.
        string token = await userManager.GeneratePasswordResetTokenAsync(user);
        ThrowIfFailed(await userManager.ResetPasswordAsync(user, token, password));
        return null;
    }

    private static bool AreValidDetails(string displayName, string email)
    {
        return !string.IsNullOrWhiteSpace(displayName)
            && displayName.Trim().Length <= 200
            && !string.IsNullOrWhiteSpace(email)
            && email.Trim().Length <= 256;
    }

    private static void ThrowIfFailed(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"The account could not be saved: {string.Join(", ", result.Errors.Select(error => error.Code))}.");
        }
    }

    private static AccountDetails Details(UserAccount account)
    {
        return new AccountDetails(
            account.Id,
            account.Email,
            account.DisplayName,
            account.Role,
            account.PreferredLanguage,
            account.IsActive,
            account.CreatedAtUtc);
    }
}