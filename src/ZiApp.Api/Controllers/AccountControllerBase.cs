using Microsoft.AspNetCore.Mvc;

using ZiApp.Application.Accounts;

namespace ZiApp.Api.Controllers;

public abstract partial class AccountControllerBase : ControllerBase
{
    protected ActionResult Failure(AccountError? error)
    {
        if (error == AccountError.AccountUnavailable) { return Unauthorized(); }
        if (error == AccountError.NotFound) { return NotFound(); }
        var (status, title) = error switch
        {
            AccountError.OwnAccount => (409, "Use your own account page to change your own account."),
            AccountError.EmailTaken => (409, "Another account already uses this email address."),
            AccountError.InvalidDetails => (400, "The name, email address or role is invalid."),
            AccountError.InvalidPassword => (400, "The new password does not follow the password rules."),
            // Not 401: the session is still valid, only the typed password is wrong.
            AccountError.WrongPassword => (400, "The current password is not correct."),
            AccountError.TooManyAttempts => (429, "Too many wrong passwords. Wait 15 minutes and try again."),
            AccountError.NameMismatch => (400, "The typed name does not match the account name."),
            _ => throw new InvalidOperationException("The account operation returned no result."),
        };
        return Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = error.ToString() });
    }

    /// <summary>Records IDs only. Names, email addresses and passwords stay out of the logs.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: {Change} by account {ActorId}.")]
    protected static partial void LogChange(ILogger logger, Guid accountId, string change, Guid actorId);
}