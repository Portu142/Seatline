using Microsoft.AspNetCore.Identity;

namespace Seatline.Api.Data;

public class AppUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Travels in the access token; raising it rejects every token issued before.</summary>
    public int SessionVersion { get; set; }

    /// <summary>Set while the account is turned off: it cannot sign in, refresh or use a token.</summary>
    public DateTimeOffset? DeactivatedAt { get; set; }

    /// <summary>Last sign-in, registration or token refresh.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }

    public ICollection<RefreshToken> RefreshTokens { get; } = [];
}
