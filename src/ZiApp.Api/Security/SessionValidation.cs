using System.Security.Claims;

using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using ZiApp.Infrastructure.Persistence;

namespace ZiApp.Api.Security;

/// <summary>
/// Checks the session on every request, so a password, email or role change, or disabling the account,
/// ends its other sessions at once. Identity's own validator would accept them for up to 30 minutes.
/// </summary>
public static class SessionValidation
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Health checks need no account and must answer when the database is down.
        if (context.HttpContext.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        IServiceProvider services = context.HttpContext.RequestServices;
        ClaimsIdentityOptions claims = services.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity;
        string? securityStamp = context.Principal?.FindFirstValue(claims.SecurityStampClaimType);

        if (!Guid.TryParse(context.Principal?.FindFirstValue(claims.UserIdClaimType), out Guid userId)
            || securityStamp is null
            || !await services.GetRequiredService<ApplicationDbContext>().Users.AnyAsync(
                user => user.Id == userId && user.SecurityStamp == securityStamp && user.Account.IsActive,
                context.HttpContext.RequestAborted))
        {
            // The cookie stays in the browser. Deleting it here could remove a newer one that
            // a password change issued while this request was on its way.
            context.RejectPrincipal();
        }
    }
}