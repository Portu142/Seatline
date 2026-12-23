using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Data;
using Seatline.Api.Reservations;

namespace Seatline.Api.Catalog;

public enum HallRefusal
{
    NotFound,
    NameTaken,

    /// <summary>It has or had screenings, whose orders and tickets point at its seats.</summary>
    HasScreenings,
    HasUpcomingScreenings,
    LastActive,
    TooMany,
}

/// <summary>The hall after a change (as it was, for a deletion), or why nothing changed.</summary>
public sealed record HallResult(HallDto? Hall = null, HallRefusal? Refusal = null)
{
    public static implicit operator HallResult(HallRefusal refusal) => new(Refusal: refusal);
}

/// <summary>
/// The halls as the box office sees them, and every change it makes to them. Each change is one transaction, with its
/// activity entry, and decides under its locks. Names and plans arrive checked and normalized.
/// </summary>
/// <remarks>
/// Lock order: 1. <see cref="AdvisoryLocks.HallChanges"/>, 2. the hall's <see cref="AdvisoryLocks.AuditoriumSchedule"/>,
/// 3. its row, FOR UPDATE. No cycle with the others: whoever creates or edits a screening takes 2 and then rows, never
/// 1; adding the demo halls, the reset of the public demo and the check of its mark take 1 before any row or table.
/// </remarks>
public sealed class HallChanges(AppDbContext db, TimeProvider clock)
{
    public const int MaxHalls = 20;

    /// <summary>The unique index on <c>lower("Name")</c>; it is written in SQL in its migration.</summary>
    public const string NameIndex = "IX_Auditoriums_Name_Lower";

    /// <summary>Every hall, in the natural order of their names.</summary>
    public async Task<IReadOnlyList<HallDto>> ListAsync(CancellationToken ct) =>
        [.. (await ReadAsync(db.Auditoriums, ct)).OrderBy(h => h.Name, HallNames.NaturalOrder)];

    public async Task<HallDto?> FindAsync(Guid id, CancellationToken ct) =>
        (await ReadAsync(db.Auditoriums.Where(a => a.Id == id), ct)).SingleOrDefault();

    /// <summary>
    /// The name with each accent joined to its letter (NFC), so "Café" is one name however it was typed. PostgreSQL does
    /// it: the API runs with <c>InvariantGlobalization</c>, where <see cref="string.Normalize()"/> changes nothing.
    /// </summary>
    public async Task<string> ComposeAsync(string name, CancellationToken ct)
    {
        // What PostgreSQL cannot read stays as it is, to be refused; so does what is too long even once joined, as no
        // letter comes apart into more than four.
        if (Ascii.IsValid(name) || name.Contains('\0') || !HallNames.IsWellFormed(name)
            || name.Length > 4 * HallNames.MaxLength)
        {
            return name;
        }

        return await db.Database.SqlQuery<string>($"""SELECT normalize({name}, NFC) AS "Value" """).SingleAsync(ct);
    }

    public Task<HallResult> CreateAsync(ClaimsPrincipal user, string name, HallPlan plan, CancellationToken ct) =>
        RunAsync(
            async () =>
            {
                if (await db.Auditoriums.CountAsync(ct) >= MaxHalls)
                {
                    return HallRefusal.TooMany;
                }

                var hall = new Auditorium
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    Lines = plan.Lines,
                    Columns = plan.Columns,
                    Capacity = plan.Capacity,
                };
                if (await IsNameTakenAsync(name, hall.Id, ct))
                {
                    return HallRefusal.NameTaken;
                }

                hall.Seats = SeatsOf(hall.Id, plan);
                db.Auditoriums.Add(hall);
                return await LoggedAsync(
                    user,
                    ActivityActions.HallCreated,
                    new HallDto(hall.Id, name, plan.ToLines(), plan.Capacity, hall.Active, 0, false),
                    ct);
            },
            ct);

    /// <summary>Saves the name and the plan, both or neither. Without changes it writes nothing.</summary>
    public Task<HallResult> UpdateAsync(ClaimsPrincipal user, Guid id, string name, HallPlan plan, CancellationToken ct) =>
        ChangeAsync(
            id,
            async hall =>
            {
                var newName = name != hall.Name;
                var newPlan = !plan.ToLines().SequenceEqual(hall.Plan);
                if (!newName && !newPlan)
                {
                    return new HallResult(hall);
                }

                if (newPlan && hall.PlanLocked)
                {
                    return HallRefusal.HasScreenings;
                }

                if (newName && hall.UpcomingScreenings > 0)
                {
                    return HallRefusal.HasUpcomingScreenings;
                }

                if (newName && await IsNameTakenAsync(name, id, ct))
                {
                    return HallRefusal.NameTaken;
                }

                await db.Auditoriums.Where(a => a.Id == id).ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.Name, name)
                        .SetProperty(a => a.Lines, plan.Lines)
                        .SetProperty(a => a.Columns, plan.Columns)
                        .SetProperty(a => a.Capacity, plan.Capacity),
                    ct);
                if (newPlan)
                {
                    // With no screening ever, nothing points at the old seats.
                    await db.Seats.Where(s => s.AuditoriumId == id).ExecuteDeleteAsync(ct);
                    db.Seats.AddRange(SeatsOf(id, plan));
                }

                return await LoggedAsync(
                    user,
                    ActivityActions.HallUpdated,
                    hall with { Name = name, Plan = plan.ToLines(), Capacity = plan.Capacity },
                    ct,
                    before: hall,
                    planChanged: newPlan);
            },
            ct);

    /// <summary>Opens or closes the hall to new screenings; those already scheduled go on.</summary>
    public Task<HallResult> SetActiveAsync(ClaimsPrincipal user, Guid id, bool active, CancellationToken ct) =>
        ChangeAsync(
            id,
            async hall =>
            {
                if (hall.Active == active)
                {
                    return new HallResult(hall);
                }

                if (!active && await IsLastActiveAsync(hall, ct))
                {
                    return HallRefusal.LastActive;
                }

                await db.Auditoriums.Where(a => a.Id == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.Active, active), ct);
                return await LoggedAsync(
                    user,
                    active ? ActivityActions.HallActivated : ActivityActions.HallDeactivated,
                    hall with { Active = active },
                    ct);
            },
            ct);

    public Task<HallResult> DeleteAsync(ClaimsPrincipal user, Guid id, CancellationToken ct) =>
        ChangeAsync(
            id,
            async hall =>
            {
                if (hall.PlanLocked)
                {
                    return HallRefusal.HasScreenings;
                }

                if (await IsLastActiveAsync(hall, ct))
                {
                    return HallRefusal.LastActive;
                }

                await db.Auditoriums.Where(a => a.Id == id).ExecuteDeleteAsync(ct); // its seats go with it
                return await LoggedAsync(user, ActivityActions.HallDeleted, hall, ct);
            },
            ct);

    /// <summary>Runs a change on a hall that exists, as it is once nobody else can change it or schedule in it.</summary>
    private Task<HallResult> ChangeAsync(Guid id, Func<HallDto, Task<HallResult>> change, CancellationToken ct) =>
        RunAsync(
            async () =>
            {
                await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.AuditoriumSchedule(id), ct);

                // The demo seeder adds screenings without that lock. Adding one holds the hall's row for its foreign
                // key, so this waits for it to commit and keeps the next one out until this change does.
                await db.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Auditoriums" WHERE "Id" = {id} FOR UPDATE""", ct);
                return await FindAsync(id, ct) is { } hall ? await change(hall) : HallRefusal.NotFound;
            },
            ct);

    /// <summary>Commits only a change that was made; anything refused is rolled back.</summary>
    private async Task<HallResult> RunAsync(Func<Task<HallResult>> change, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HallChanges(), ct);
        try
        {
            var result = await change();
            if (result.Refusal is null)
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            return result;
        }
        catch (Exception e) when (PostgresErrors.IsUniqueViolationOf(e, NameIndex))
        {
            // Backstop: a writer that does not take the lock got the name first.
            return HallRefusal.NameTaken;
        }
        catch (Exception e) when (PostgresErrors.IsForeignKeyViolation(e))
        {
            // Backstop: something points at the hall or its seats although it has no screening.
            return HallRefusal.HasScreenings;
        }
    }

    /// <summary>PostgreSQL compares, with the expression of the index: .NET may lower a letter in another way.</summary>
    private Task<bool> IsNameTakenAsync(string name, Guid exceptId, CancellationToken ct) => db.Auditoriums
        .FromSql($"""SELECT * FROM "Auditoriums" WHERE lower("Name") = lower({name})""")
        .AnyAsync(a => a.Id != exceptId, ct);

    private async Task<bool> IsLastActiveAsync(HallDto hall, CancellationToken ct) =>
        hall.Active && !await db.Auditoriums.AnyAsync(a => a.Active && a.Id != hall.Id, ct);

    private async Task<HallResult> LoggedAsync(
        ClaimsPrincipal user,
        string action,
        HallDto hall,
        CancellationToken ct,
        HallDto? before = null,
        bool planChanged = false)
    {
        var data = new Dictionary<string, object> { ["capacity"] = hall.Capacity };
        if (before is not null && before.Name != hall.Name)
        {
            data["fromName"] = before.Name;
        }

        if (planChanged)
        {
            data["planChanged"] = true;
        }

        if (before is not null && before.Capacity != hall.Capacity)
        {
            data["fromCapacity"] = before.Capacity;
        }

        var actor = await ActivityLog.ActorAsync(db, user, ct);
        ActivityLog.Add(db, actor, action, hall.Id, hall.Name, data, clock.GetUtcNow());
        return new HallResult(hall);
    }

    private async Task<List<HallDto>> ReadAsync(IQueryable<Auditorium> halls, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var rows = await halls.AsNoTracking()
            .Select(a => new
            {
                Hall = a,
                a.Seats,
                Upcoming = db.Screenings.Count(
                    s => s.AuditoriumId == a.Id && s.Status == ScreeningStatus.Scheduled && s.EndsAt > now),
                Locked = db.Screenings.Any(s => s.AuditoriumId == a.Id),
            })
            .ToListAsync(ct);
        return
        [
            .. rows.Select(r => new HallDto(
                r.Hall.Id,
                r.Hall.Name,
                HallPlan.FromSeats(r.Hall.Lines, r.Hall.Columns, r.Seats).ToLines(),
                r.Hall.Capacity,
                r.Hall.Active,
                r.Upcoming,
                r.Locked)),
        ];
    }

    private static List<Seat> SeatsOf(Guid hallId, HallPlan plan) =>
    [
        .. plan.Seats.Select(s => new Seat
        {
            Id = Guid.NewGuid(),
            AuditoriumId = hallId,
            Row = s.Row,
            Number = s.Number,
            Line = s.Line,
            Column = s.Column,
            Kind = s.Kind,
        }),
    ];
}
