using System.Collections.Immutable;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Demo;
using Seatline.Api.Reservations;

namespace Seatline.Api.Users;

public enum StaffRefusal
{
    /// <summary>The actor stopped being an active admin after their request was authenticated.</summary>
    NotAdmin,
    NotFound,
    OwnAccount,
    DemoAccount,
    EmailTaken,
}

/// <summary>The account after a change, or why nothing changed.</summary>
public sealed record StaffResult(
    AdminUserDto? User = null, StaffRefusal? Refusal = null, IReadOnlyList<IdentityError>? Errors = null);

/// <summary>
/// Every change the box office makes to accounts. Each runs in one transaction under
/// <see cref="AdvisoryLocks.StaffChanges"/> and rereads the actor inside it. Because nobody can change their own
/// account, at least one active admin always remains.
/// </summary>
public sealed class StaffAccounts(
    AppDbContext db,
    UserManager<AppUser> userManager,
    TokenService tokens,
    IConfiguration configuration,
    DemoPrivacy privacy,
    TimeProvider clock)
{
    /// <summary>Highest first. An account with several roles counts as the first of them listed here.</summary>
    public static readonly ImmutableArray<string> RolesByRank = [Roles.Admin, Roles.Validator, Roles.Customer];

    /// <summary>The account as the box office sees it; with no role at all it is a customer.</summary>
    public AdminUserDto ToDto(Guid actorId, AppUser user, IEnumerable<string> roles) => new(
        user.Id,
        user.DisplayName,
        privacy.Show(user.Email) ?? string.Empty,
        RolesByRank.FirstOrDefault(roles.Contains) ?? Roles.Customer,
        user.DeactivatedAt is null,
        user.CreatedAt,
        user.LastSeenAt,
        LockFor(actorId, user));

    /// <summary>Why the actor may not change the account: <c>self</c>, <c>demo</c> or null when they may.</summary>
    public string? LockFor(Guid actorId, AppUser user)
    {
        if (user.Id == actorId)
        {
            return "self";
        }

        var demo = configuration.GetValue<bool>($"{SeedOptions.SectionName}:{nameof(SeedOptions.DemoUsers)}")
            && DatabaseInitializer.DemoAccounts.Any(a => userManager.NormalizeEmail(a.Email) == user.NormalizedEmail);
        return demo ? "demo" : null;
    }

    public Task<StaffResult> CreateAsync(Guid actorId, CreateStaffRequest request, CancellationToken ct) =>
        RunAsync(
            actorId,
            async actor =>
            {
                // A demo address is taken even while its account is missing.
                if (privacy.Public && DemoPrivacy.IsDemoAccount(request.Email))
                {
                    return new StaffResult(Refusal: StaffRefusal.EmailTaken);
                }

                var user = new AppUser
                {
                    UserName = request.Email,
                    Email = request.Email,
                    DisplayName = request.DisplayName.Trim(),
                    CreatedAt = clock.GetUtcNow(),
                };

                IdentityResult result;
                try
                {
                    result = await userManager.CreateAsync(user, request.Password);
                }
                catch (DbUpdateException e) when (PostgresErrors.IsUniqueViolation(e))
                {
                    // A registration, which does not take the lock, got the email first.
                    return new StaffResult(Refusal: StaffRefusal.EmailTaken);
                }

                if (result.Succeeded)
                {
                    result = await userManager.AddToRoleAsync(user, request.Role);
                }

                if (!result.Succeeded)
                {
                    return result.Errors.Any(e => e.Code is "DuplicateUserName" or "DuplicateEmail")
                        ? new StaffResult(Refusal: StaffRefusal.EmailTaken)
                        : new StaffResult(Errors: [.. result.Errors]);
                }

                ActivityLog.Add(
                    db, actor, ActivityActions.UserCreated, user.Id, user.DisplayName,
                    new { role = request.Role }, user.CreatedAt);
                return new StaffResult(ToDto(actorId, user, [request.Role]));
            },
            ct);

    public Task<StaffResult> ChangeRoleAsync(Guid actorId, Guid userId, string role, CancellationToken ct) =>
        ChangeAsync(
            actorId,
            userId,
            async (actor, user, roles) =>
            {
                // Joined, so an account with none or several never looks like it already has the requested role.
                var current = string.Join(", ", roles.Order());
                if (current == role)
                {
                    return roles;
                }

                var roleId = await db.Roles.Where(r => r.Name == role).Select(r => r.Id).SingleAsync(ct);
                // Rows are written directly: an Identity save would fail if a sign-in touched the account meanwhile.
                await db.UserRoles.Where(ur => ur.UserId == userId).ExecuteDeleteAsync(ct);
                db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = userId, RoleId = roleId });
                await tokens.CloseSessionsAsync(userId, ct);
                ActivityLog.Add(
                    db, actor, ActivityActions.UserRoleChanged, userId, user.DisplayName,
                    new { from = current, to = role }, clock.GetUtcNow());
                return [role];
            },
            ct);

    public Task<StaffResult> SetActiveAsync(Guid actorId, Guid userId, bool active, CancellationToken ct) =>
        ChangeAsync(
            actorId,
            userId,
            async (actor, user, roles) =>
            {
                if ((user.DeactivatedAt is null) == active)
                {
                    return roles;
                }

                var now = clock.GetUtcNow();
                user.DeactivatedAt = active ? null : now;
                await db.Users.Where(u => u.Id == userId)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeactivatedAt, user.DeactivatedAt), ct);
                // Also on reactivation: a sign-in in flight during the deactivation may have left a refresh token.
                await tokens.CloseSessionsAsync(userId, ct);
                ActivityLog.Add(
                    db, actor,
                    active ? ActivityActions.UserActivated : ActivityActions.UserDeactivated,
                    userId, user.DisplayName, null, now);
                return roles;
            },
            ct);

    /// <summary>Loads the account, applies the locks and runs a change that returns the account's roles after it.</summary>
    private Task<StaffResult> ChangeAsync(
        Guid actorId,
        Guid userId,
        Func<ActivityActor, AppUser, IReadOnlyList<string>, Task<IReadOnlyList<string>>> change,
        CancellationToken ct) =>
        RunAsync(
            actorId,
            async actor =>
            {
                var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct);
                if (user is null)
                {
                    return new StaffResult(Refusal: StaffRefusal.NotFound);
                }

                if (LockFor(actorId, user) is { } locked)
                {
                    return new StaffResult(
                        Refusal: locked == "self" ? StaffRefusal.OwnAccount : StaffRefusal.DemoAccount);
                }

                var roles = await db.UserRoles
                    .Where(ur => ur.UserId == userId)
                    .Join(db.Roles, ur => ur.RoleId, r => r.Id, (_, r) => r.Name!)
                    .ToListAsync(ct);
                var after = await change(actor, user, roles);
                return new StaffResult(ToDto(actorId, user, after));
            },
            ct);

    /// <summary>Commits only a successful change; anything refused is rolled back.</summary>
    private async Task<StaffResult> RunAsync(
        Guid actorId, Func<ActivityActor, Task<StaffResult>> change, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.StaffChanges(), ct);

        var actorName = await db.Users
            .Where(u => u.Id == actorId && u.DeactivatedAt == null && db.UserRoles.Any(
                ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == Roles.Admin)))
            .Select(u => u.DisplayName)
            .SingleOrDefaultAsync(ct);
        if (actorName is null)
        {
            return new StaffResult(Refusal: StaffRefusal.NotAdmin);
        }

        var result = await change(new ActivityActor(actorId, actorName));
        if (result.User is not null)
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        return result;
    }
}
