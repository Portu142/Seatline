using Microsoft.EntityFrameworkCore;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Demo;

namespace Seatline.Api.Users;

/// <summary>The box office's list of accounts.</summary>
public sealed class UserQueries(AppDbContext db, StaffAccounts accounts, DemoPrivacy privacy)
{
    public const int PageSize = 50;

    /// <summary>
    /// Admins first, then validators, then customers, each by display name and id. <paramref name="search"/> matches
    /// any part of the name or email, ignoring case; <paramref name="role"/> is the account's effective role. In a public
    /// demo an address that is not shown whole is only found by typing all of it.
    /// </summary>
    public async Task<AdminUserPageDto> PageAsync(
        Guid actorId, string? search, string? role, int page, CancellationToken ct)
    {
        var users = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            var pattern = $"%{text}%";
            if (privacy.Public)
            {
                // Matching part of a hidden address would let it be guessed letter by letter.
                var whole = search.Trim().ToUpperInvariant();
                var demoAccounts = DatabaseInitializer.DemoAccounts.Select(a => a.Email.ToUpperInvariant()).ToList();
                users = users.Where(u =>
                    EF.Functions.ILike(u.DisplayName, pattern, @"\")
                    || u.NormalizedEmail == whole
                    || ((demoAccounts.Contains(u.NormalizedEmail!)
                            || EF.Functions.ILike(u.Email!, "%" + DemoPrivacy.SeededDomain))
                        && EF.Functions.ILike(u.Email!, pattern, @"\")));
            }
            else
            {
                users = users.Where(u =>
                    EF.Functions.ILike(u.DisplayName, pattern, @"\") || EF.Functions.ILike(u.Email!, pattern, @"\"));
            }
        }

        var admins = HoldersOf(Roles.Admin);
        var validators = HoldersOf(Roles.Validator);
        // The rank is the role's position in StaffAccounts.RolesByRank.
        var ranked = users.Select(u => new
        {
            User = u,
            Rank = admins.Contains(u.Id) ? 0 : validators.Contains(u.Id) ? 1 : 2,
        });
        if (role is not null)
        {
            var rank = StaffAccounts.RolesByRank.IndexOf(role);
            ranked = ranked.Where(x => x.Rank == rank);
        }

        var total = await ranked.CountAsync(ct);
        var rows = await ranked
            .OrderBy(x => x.Rank).ThenBy(x => x.User.DisplayName).ThenBy(x => x.User.Id)
            // A page number too high to multiply is just past the end.
            .Skip((int)Math.Min((page - 1L) * PageSize, int.MaxValue))
            .Take(PageSize)
            .Select(x => x.User)
            .ToListAsync(ct);
        var ids = rows.Select(u => u.Id).ToList();
        var roles = (await db.UserRoles
                .Where(ur => ids.Contains(ur.UserId))
                .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, Name = r.Name! })
                .ToListAsync(ct))
            .ToLookup(x => x.UserId, x => x.Name);

        return new AdminUserPageDto(
            [.. rows.Select(u => accounts.ToDto(actorId, u, roles[u.Id]))], total, page, PageSize);
    }

    private IQueryable<Guid> HoldersOf(string role) => db.UserRoles
        .Where(ur => db.Roles.Any(r => r.Id == ur.RoleId && r.Name == role))
        .Select(ur => ur.UserId);
}
