using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Data;

namespace Seatline.Api.Auth;

/// <summary>Checks on every authenticated request that the access token's session has not been closed.</summary>
public static class SessionValidator
{
    public static async Task<bool> IsCurrentAsync(AppDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!user.TryGetUserId(out var userId)
            || !int.TryParse(
                user.FindFirstValue(AuthConstants.SessionVersionClaim), CultureInfo.InvariantCulture, out var version))
        {
            return false;
        }

        return await db.Users.AnyAsync(
            u => u.Id == userId && u.SessionVersion == version && u.DeactivatedAt == null, ct);
    }
}
