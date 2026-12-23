using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Seatline.Api.Data;
using Seatline.Api.Demo;

namespace Seatline.Api.Auth;

public sealed class TokenService(
    AppDbContext db,
    UserManager<AppUser> userManager,
    IOptions<JwtOptions> jwtOptions,
    DemoPrivacy privacy,
    TimeProvider clock)
{
    private readonly JwtOptions _jwt = jwtOptions.Value;

    /// <summary>Issues a fresh access token + refresh token pair for the user.</summary>
    public async Task<AuthResponse> IssueAsync(AppUser user, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var roles = await userManager.GetRolesAsync(user);

        var (refreshToken, refreshEntity) = NewRefreshToken(user.Id, now);
        db.RefreshTokens.Add(refreshEntity);
        await db.SaveChangesAsync(ct);
        await RecordLastSeenAsync(user.Id, now, ct);

        return BuildResponse(user, roles, now, refreshToken, refreshEntity.ExpiresAt);
    }

    /// <summary>
    /// Exchanges a refresh token for a new pair (rotation). Presenting a token that was already
    /// rotated is treated as theft: every active refresh token of that user is revoked. A demo account of a public demo
    /// is the exception: its sessions belong to different visitors, so only the reused token is refused.
    /// </summary>
    public async Task<AuthResponse?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = Hash(refreshToken);

        var stored = await db.RefreshTokens
            .Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (stored is null)
        {
            return null;
        }

        if (stored.RevokedAt is not null)
        {
            if (!privacy.IsSharedAccount(stored.User.Email))
            {
                await RevokeAllAsync(stored.UserId, now, ct);
            }

            return null;
        }

        if (stored.ExpiresAt <= now || stored.User.LockoutEnd > now || stored.User.DeactivatedAt is not null)
        {
            return null;
        }

        var (newToken, newEntity) = NewRefreshToken(stored.UserId, now);
        stored.RevokedAt = now;
        stored.ReplacedByTokenHash = newEntity.TokenHash;
        db.RefreshTokens.Add(newEntity);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The sessions were closed, and this token deleted, while it was being rotated.
            return null;
        }

        await RecordLastSeenAsync(stored.UserId, now, ct);

        // stored.User was loaded before the roles: a change in between yields a rejected token, never an old role
        // with the new session version.
        var roles = await userManager.GetRolesAsync(stored.User);
        return BuildResponse(stored.User, roles, now, newToken, newEntity.ExpiresAt);
    }

    /// <summary>Revokes a single refresh token (logout). Unknown tokens are ignored.</summary>
    public async Task RevokeAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var stored = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is { RevokedAt: null })
        {
            stored.RevokedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Ends every session of the account at once: raises the session version, so issued access tokens stop working,
    /// and deletes its refresh tokens. They are not marked revoked, because an old device presenting a revoked token
    /// would count as theft and end the person's next session too. Joins the caller's transaction, if there is one.
    /// </summary>
    public async Task CloseSessionsAsync(Guid userId, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;

        // A new concurrency stamp makes a write of an already loaded user fail instead of restoring the old version.
        var stamp = Guid.NewGuid().ToString();
        await db.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(u => u.SessionVersion, u => u.SessionVersion + 1)
                    .SetProperty(u => u.ConcurrencyStamp, stamp),
                ct);
        await db.RefreshTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);

        // ExecuteUpdate bypasses the change tracker: bring a tracked user up to date so the caller can still save it.
        if (db.Users.Local.FindEntry(userId) is { } tracked)
        {
            var version = await db.Users.Where(u => u.Id == userId).Select(u => u.SessionVersion).SingleAsync(ct);
            Refresh(tracked.Property(u => u.SessionVersion), version);
            Refresh(tracked.Property(u => u.ConcurrencyStamp), stamp);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        static void Refresh<T>(PropertyEntry<AppUser, T> property, T value)
        {
            property.OriginalValue = value;
            property.CurrentValue = value;
        }
    }

    private Task RecordLastSeenAsync(Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.LastSeenAt, now), ct);

    private async Task RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken ct) =>
        await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);

    private AuthResponse BuildResponse(
        AppUser user, IList<string> roles, DateTimeOffset now, string refreshToken, DateTimeOffset refreshExpiresAt)
    {
        var accessExpiresAt = now.AddMinutes(_jwt.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new(JwtRegisteredClaimNames.Name, user.DisplayName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(AuthConstants.SessionVersionClaim,
                user.SessionVersion.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer32),
        };
        claims.AddRange(roles.Select(role => new Claim(AuthConstants.RoleClaim, role)));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = accessExpiresAt.UtcDateTime,
            SigningCredentials = new SigningCredentials(SigningKey(_jwt), SecurityAlgorithms.HmacSha256),
        };

        var accessToken = new JsonWebTokenHandler().CreateToken(descriptor);

        return new AuthResponse(
            accessToken,
            accessExpiresAt,
            refreshToken,
            refreshExpiresAt,
            new UserDto(user.Id, user.Email ?? string.Empty, user.DisplayName, [.. roles.Order()]));
    }

    private (string Token, RefreshToken Entity) NewRefreshToken(Guid userId, DateTimeOffset now)
    {
        var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));
        var entity = new RefreshToken
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            TokenHash = Hash(token),
            CreatedAt = now,
            ExpiresAt = now.AddDays(_jwt.RefreshTokenDays),
        };
        return (token, entity);
    }

    internal static SymmetricSecurityKey SigningKey(JwtOptions options) =>
        new(Encoding.UTF8.GetBytes(options.SigningKey));

    private static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
