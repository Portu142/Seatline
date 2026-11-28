using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Seatline.Api.Auth;

public static class ClaimsPrincipalExtensions
{
    /// <summary>Reads the user id from the <c>sub</c> claim (inbound claim mapping is off).</summary>
    public static bool TryGetUserId(this ClaimsPrincipal principal, out Guid userId) =>
        Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out userId);

    /// <summary>The signed-in user's id. Only call it behind <c>[Authorize]</c>.</summary>
    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        principal.TryGetUserId(out var userId)
            ? userId
            : throw new InvalidOperationException("The current user has no valid 'sub' claim.");
}
