namespace Seatline.Api.Data;

/// <summary>
/// A long-lived token used to obtain new access tokens. Only a SHA-256 hash is stored,
/// so a database leak does not leak usable tokens. Every refresh revokes the presented token
/// and issues a new one (rotation). The revoked one can only repeat that refresh, within a
/// minute and while its replacement is unused, in case the answer was lost.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public AppUser User { get; set; } = null!;

    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>The latest token issued in exchange for this one; null when it was revoked without a refresh.</summary>
    public string? ReplacedByTokenHash { get; set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
}
