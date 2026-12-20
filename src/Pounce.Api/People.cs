using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;

namespace Pounce.Api;

internal static class People
{
    /// <summary>Adds them the first time they save something. Everyone is emailed until they choose otherwise.</summary>
    /// <returns>Their own ID, which everything they own is stored under.</returns>
    public static async Task<Guid> AddAsync(PounceContext database, string loginId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var added = await database.Database.ExecuteSqlAsync(
            $"INSERT INTO pounce.\"user\" (id, login_id) VALUES ({Guid.CreateVersion7()}, {loginId}) ON CONFLICT (login_id) DO NOTHING", cancellationToken);
        var owner = await database.Users.Where(u => u.LoginId == loginId).Select(u => u.Id).SingleAsync(cancellationToken);
        if (added == 1)
        {
            database.NotificationDestinations.Add(new NotificationDestination { OwnerId = owner, Type = ChannelType.Email, Name = "Email", IsDefault = true, CreatedAt = now });
            await database.SaveChangesAsync(cancellationToken);
        }
        return owner;
    }
}
