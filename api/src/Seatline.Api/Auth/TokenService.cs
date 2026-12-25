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
    /// <summary>How long after a renewal the same token may repeat it, in case the answer never arrived.</summary>
    private static readonly TimeSpan RenewalGrace = TimeSpan.FromSeconds(60);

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
    /// Exchanges a refresh token for a new pair (rotation). A token that was already rotated is accepted again for
    /// <see cref="RenewalGrace"/> while its replacement has not been used, because the answer that carried it may have
    /// been lost; the new pair then supersedes that replacement, so one usable token is left. Presenting it at any
    /// other time, or one revoked in any other way, is treated as theft: every active refresh token of that user is
    /// revoked. A demo account of a public demo is the exception: its sessions belong to different visitors, so only
    /// the reused token is refused.
    /// </summary>
    public async Task<AuthResponse?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await LockAsync(refreshToken, ct) is not var (user, stored))
        {
            return null;
        }

        // Read after the wait for the lock, so it is never earlier than what the other renewal wrote.
        var now = clock.GetUtcNow();
        var mayRenew = !(user.LockoutEnd > now) && user.DeactivatedAt is null;
        var (use, usable) = await ClassifyAsync(stored, now, ct);
        if (use is TokenUse.SignedOut or TokenUse.Reused || (use is TokenUse.Repeat && !mayRenew))
        {
            await CloseReusedAsync(user, now, ct);
            await transaction.CommitAsync(ct);
            return null;
        }

        if (!mayRenew || (use is TokenUse.First && stored.ExpiresAt <= now))
        {
            return null;
        }

        var (newToken, newEntity) = NewRefreshToken(user.Id, now);
        db.RefreshTokens.Add(newEntity);

        // The presented token or, in a repeated renewal, its replacement. The presented one then keeps the time of its
        // first renewal: repeating it does not extend the grace.
        usable!.RevokedAt = now;
        usable.ReplacedByTokenHash = newEntity.TokenHash;
        stored.ReplacedByTokenHash = newEntity.TokenHash;
        await db.SaveChangesAsync(ct);
        await RecordLastSeenAsync(user.Id, now, ct);

        // The roles match the session version: whoever changes them also closes the sessions, which waits for the lock.
        var roles = await userManager.GetRolesAsync(user);
        await transaction.CommitAsync(ct);
        return BuildResponse(user, roles, now, newToken, newEntity.ExpiresAt);
    }

    /// <summary>
    /// Revokes a single refresh token (logout). If it could still repeat its renewal, the replacement is revoked too:
    /// the device that signs out may never have received it. A rotated token past that point counts as theft, as in
    /// <see cref="RefreshAsync"/>: somebody else may hold the session that replaced it. Unknown tokens and those already
    /// signed out are ignored.
    /// </summary>
    public async Task RevokeAsync(string refreshToken, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await LockAsync(refreshToken, ct) is not var (user, stored))
        {
            return;
        }

        var now = clock.GetUtcNow();
        var (use, usable) = await ClassifyAsync(stored, now, ct);
        if (use is TokenUse.Reused)
        {
            await CloseReusedAsync(user, now, ct);
        }
        else if (usable is not null)
        {
            usable.RevokedAt = now;
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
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

    /// <summary>
    /// Locks the account of a refresh token and reads both as they are once the lock is held; null when either is gone.
    /// Must run inside a transaction. The lock is on the user row, not the token's, because
    /// <see cref="CloseSessionsAsync"/> also starts there: a renewal then either ends before the closing, which deletes
    /// the token it created, or waits for it and finds its own token deleted. Every revocation or deletion of the tokens
    /// of an account happens under that one lock, so two of them cannot deadlock either. NO KEY UPDATE lets rows that
    /// reference the user, like orders, be inserted meanwhile.
    /// </summary>
    private async Task<(AppUser User, RefreshToken Token)?> LockAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var userId = await db.RefreshTokens
            .Where(t => t.TokenHash == hash)
            .Select(t => (Guid?)t.UserId)
            .SingleOrDefaultAsync(ct);
        if (userId is null)
        {
            return null;
        }

        // Not tracked: an instance loaded earlier in the request would come back with its old values.
        var user = (await db.Users
                .FromSql($"""SELECT * FROM "AspNetUsers" WHERE "Id" = {userId} FOR NO KEY UPDATE""")
                .AsNoTracking()
                .ToListAsync(ct))
            .SingleOrDefault();
        var token = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        return user is null || token is null ? null : (user, token);
    }

    /// <summary>What presenting a refresh token means, whether to renew or to sign out.</summary>
    private enum TokenUse
    {
        /// <summary>It has not been revoked; it may have expired.</summary>
        First,

        /// <summary>It was rotated within <see cref="RenewalGrace"/> and its replacement has not been used.</summary>
        Repeat,

        /// <summary>It, or the replacement it could still ask for again, was revoked without being rotated.</summary>
        SignedOut,

        /// <summary>It was rotated too long ago, or its replacement has been used.</summary>
        Reused,
    }

    /// <summary>
    /// Classifies a locked token. <c>Usable</c> is the unrevoked token of its session: itself or, for a repeat, its
    /// replacement.
    /// </summary>
    private async Task<(TokenUse Use, RefreshToken? Usable)> ClassifyAsync(
        RefreshToken token, DateTimeOffset now, CancellationToken ct)
    {
        if (token.RevokedAt is null)
        {
            return (TokenUse.First, token);
        }

        if (token.ReplacedByTokenHash is not { } hash)
        {
            return (TokenUse.SignedOut, null);
        }

        if (now - token.RevokedAt > RenewalGrace)
        {
            return (TokenUse.Reused, null);
        }

        var replacement = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (replacement?.IsActive(now) == true)
        {
            return (TokenUse.Repeat, replacement);
        }

        return (replacement is { RevokedAt: not null, ReplacedByTokenHash: null }
            ? TokenUse.SignedOut
            : TokenUse.Reused, null);
    }

    /// <summary>The answer to theft: revokes every refresh token of the person, unless visitors share the account.</summary>
    private async Task CloseReusedAsync(AppUser user, DateTimeOffset now, CancellationToken ct)
    {
        if (!privacy.IsSharedAccount(user.Email))
        {
            await RevokeAllAsync(user.Id, now, ct);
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
