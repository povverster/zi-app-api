using Microsoft.EntityFrameworkCore;

using ZiApp.Infrastructure.Persistence;

namespace ZiApp.IntegrationTests;

internal static class OlderDatabase
{
    /// <summary>Adds an account to a database that does not have the newest columns yet. The model of today cannot do that.</summary>
    public static async Task<Guid> AddOwnerAsync(ApplicationDbContext db)
    {
        Guid id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO user_accounts (id, email, normalized_email, display_name, role, preferred_language, created_at_utc, is_active)
            VALUES ({id}, 'owner@example.test', 'OWNER@EXAMPLE.TEST', 'Owner', 'User', 'English', {DateTimeOffset.UtcNow}, true);
            """);
        return id;
    }
}
