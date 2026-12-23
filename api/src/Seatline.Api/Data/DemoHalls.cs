using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Reservations;

namespace Seatline.Api.Data;

/// <summary>A hall of the demo cinema as it is first created.</summary>
public sealed record DemoHall(Guid Id, string Name, HallPlan Plan, IReadOnlyList<Seat> Seats)
{
    /// <summary>A new row with its seats, ready to insert.</summary>
    public Auditorium ToAuditorium() => new()
    {
        Id = Id,
        Name = Name,
        Lines = Plan.Lines,
        Columns = Plan.Columns,
        Capacity = Plan.Capacity,
        Active = true,
        Seats = [.. Seats.Select(s => new Seat
        {
            Id = s.Id,
            AuditoriumId = s.AuditoriumId,
            Row = s.Row,
            Number = s.Number,
            Line = s.Line,
            Column = s.Column,
            Kind = s.Kind,
        })],
    };
}

/// <summary>
/// The three halls of the demo cinema. Hall 1 is the one the migrations create (<see cref="HallLayout"/>); the demo
/// catalogue adds the other two, and a reset of the public demo puts back all three. Hall and seat ids are fixed.
/// </summary>
public static class DemoHalls
{
    /// <summary>Hall 1, Hall 2 and Hall 3, in that order.</summary>
    public static readonly IReadOnlyList<DemoHall> All =
    [
        new(HallLayout.AuditoriumId, HallLayout.Name, HallLayout.Plan, HallLayout.Seats()),
        Create(
            2,
            "____SSSSSSSS____",
            "SSS_SSSSSSSS_SSS",
            "SSS_SSSSSSSS_SSS",
            "SSS_SSSSSSSS_SSS",
            "________________",
            "SSS_SSSSSSSS_SSS",
            "SSS_SSSSSSSS_SSS",
            "SSS_SSSSSSSS_SSS",
            "AA__SSSSSSSS__AA"),
        Create(
            3,
            "__SSSSS__",
            "_SSSSSSS_",
            "SSSSSSSSS",
            "SSSSSSSSS",
            "SSSSSSSSS",
            "AA_SSS_AA"),
    ];

    /// <summary>The ids of <see cref="All"/>, in the same order.</summary>
    public static readonly IReadOnlyList<Guid> Ids = [.. All.Select(h => h.Id)];

    /// <summary>
    /// Adds halls 2 and 3 to a database with a single hall, so one that was deleted from a cinema with more does not
    /// come back. A hall whose name another one has taken is left out. It counts under
    /// <see cref="AdvisoryLocks.HallChanges"/>, so a hall being created meanwhile is seen. Returns how many it added.
    /// </summary>
    /// <remarks>
    /// Their creation is logged here only when the activity log is already in use. While it is empty
    /// <see cref="DemoActivitySeeder"/> still has to run: it logs them itself, and takes any entry as "already seeded".
    /// </remarks>
    public static async Task<int> EnsureAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HallChanges(), ct);
        var present = await db.Auditoriums.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct);
        if (present.Count != 1)
        {
            return 0;
        }

        var name = HallNames.Normalize(present[0].Name);
        var added = All.Skip(1)
            .Where(h => h.Id != present[0].Id && !string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        db.Auditoriums.AddRange(added.Select(h => h.ToAuditorium()));
        if (await db.ActivityEntries.AnyAsync(ct) && await DemoActivitySeeder.AdminAsync(db, ct) is { } admin)
        {
            foreach (var hall in added)
            {
                DemoActivitySeeder.AddHallCreated(db, admin, hall.Id, hall.Name, hall.Plan.Capacity, now);
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return added.Count;
    }

    /// <summary>Whether the database holds Hall 1 as the migrations create it and no other hall: nobody's work.</summary>
    public static async Task<bool> IsOnlyUntouchedHallOneAsync(AppDbContext db, CancellationToken ct)
    {
        var halls = await db.Auditoriums.AsNoTracking().ToListAsync(ct);
        var first = All[0];
        if (halls is not [{ Active: true } hall]
            || (hall.Id, hall.Name, hall.Lines, hall.Columns, hall.Capacity)
                != (first.Id, first.Name, first.Plan.Lines, first.Plan.Columns, first.Plan.Capacity))
        {
            return false;
        }

        var seats = await db.Seats.AsNoTracking()
            .Select(s => new { s.Id, s.Row, s.Number, s.Line, s.Column, s.Kind })
            .ToListAsync(ct);
        return seats.Count == first.Seats.Count
            && seats.ToHashSet().SetEquals(first.Seats.Select(s => new { s.Id, s.Row, s.Number, s.Line, s.Column, s.Kind }));
    }

    private static DemoHall Create(int number, params string[] lines)
    {
        if (!HallPlan.TryParse(lines, out var plan, out var error))
        {
            throw new InvalidOperationException(error);
        }

        var id = Guid.Parse($"5ea7a000-0000-0000-0000-{number:D12}");
        return new DemoHall(id, $"Hall {number}", plan,
        [
            .. plan.Seats.Select(seat => new Seat
            {
                // As HallLayout.SeatId, with the hall in the fourth group.
                Id = Guid.Parse($"5ea70000-0000-0000-{number:D4}-{seat.Row[0] - 'A' + 1:D6}{seat.Number:D6}"),
                AuditoriumId = id,
                Row = seat.Row,
                Number = seat.Number,
                Line = seat.Line,
                Column = seat.Column,
                Kind = seat.Kind,
            }),
        ]);
    }
}
