using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;

namespace Seatline.Api.Reservations;

/// <summary>
/// Seat holds and their confirmation. The guarantee that two people never get the same seat comes from
/// the unique index on (ScreeningId, SeatId), not from any pre-check: the insert either wins or fails.
/// </summary>
public sealed class SeatReservationService(AppDbContext db, TimeProvider clock, IOptions<HoldOptions> options)
{
    private readonly HoldOptions _options = options.Value;

    /// <summary>
    /// Holds every requested seat or none. A new hold replaces the caller's previous hold on the same screening.
    /// </summary>
    public async Task<HoldResult> HoldAsync(
        Guid screeningId, Guid userId, IReadOnlyList<Guid> seatIds, CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        if (seatIds.Count < 1 || seatIds.Count > _options.MaxSeats)
        {
            return new HoldResult.Invalid($"Choose between 1 and {_options.MaxSeats} seats.");
        }

        if (seatIds.Distinct().Count() != seatIds.Count)
        {
            return new HoldResult.Invalid("Each seat can only be chosen once.");
        }

        var screening = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == screeningId)
            .Select(s => new { s.AuditoriumId, s.Status, s.StartsAt })
            .FirstOrDefaultAsync(ct);
        if (screening is null)
        {
            return new HoldResult.NotFound();
        }

        var seats = await db.Seats.AsNoTracking()
            .Where(s => s.AuditoriumId == screening.AuditoriumId && seatIds.Contains(s.Id))
            .OrderBy(s => s.Row).ThenBy(s => s.Number)
            .Select(s => new SeatRefDto(s.Id, s.Row, s.Number))
            .ToListAsync(ct);
        if (seats.Count != seatIds.Count)
        {
            return new HoldResult.Invalid("Some of the chosen seats do not exist in this auditorium.");
        }

        if (screening.Status == ScreeningStatus.Cancelled)
        {
            return new HoldResult.Closed("This screening is cancelled.");
        }

        if (screening.StartsAt <= now)
        {
            return new HoldResult.Closed("This screening has already started.");
        }

        var holdId = Guid.CreateVersion7(now);
        var expiresAt = now.AddMinutes(_options.DurationMinutes);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Expired holds still occupy the unique index until the sweeper runs, so clear the ones in the way.
            await db.SeatReservations
                .Where(r => r.ScreeningId == screeningId
                    && seatIds.Contains(r.SeatId)
                    && r.Status == ReservationStatus.Held
                    && r.ExpiresAt <= now)
                .ExecuteDeleteAsync(ct);

            // One hold per user and screening: the new one replaces the old one.
            await db.SeatReservations
                .Where(r => r.ScreeningId == screeningId && r.UserId == userId && r.Status == ReservationStatus.Held)
                .ExecuteDeleteAsync(ct);

            // EF sends the inserts ordered by primary key. Ids that sort like the seats (Row, Number) make every
            // concurrent hold take the unique-index entries in the same order, so contenders queue up and get a
            // unique violation instead of deadlocking each other.
            var ids = seats.Select(_ => Guid.CreateVersion7(now)).Order().ToList();
            db.SeatReservations.AddRange(seats.Select((seat, i) => new SeatReservation
            {
                Id = ids[i],
                ScreeningId = screeningId,
                SeatId = seat.Id,
                UserId = userId,
                HoldId = holdId,
                Status = ReservationStatus.Held,
                ExpiresAt = expiresAt,
                CreatedAt = now,
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (PostgresErrors.IsUniqueViolation(e))
        {
            // Someone else holds or bought at least one seat. Undo everything, including the deletes,
            // so the caller keeps their previous hold.
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();

            var taken = await db.SeatReservations.AsNoTracking()
                .Where(r => r.ScreeningId == screeningId
                    && seatIds.Contains(r.SeatId)
                    && (r.Status == ReservationStatus.Sold || (r.ExpiresAt > now && r.UserId != userId)))
                .OrderBy(r => r.Seat.Row).ThenBy(r => r.Seat.Number)
                .Select(r => new SeatRefDto(r.SeatId, r.Seat.Row, r.Seat.Number))
                .ToListAsync(ct);
            return new HoldResult.Conflict(taken);
        }

        return new HoldResult.Success(new HoldDto(holdId, screeningId, seats, expiresAt));
    }

    /// <summary>Releases one of the user's holds. False when it does not exist or belongs to someone else.</summary>
    public async Task<bool> ReleaseAsync(Guid holdId, Guid userId, CancellationToken ct)
    {
        var deleted = await db.SeatReservations
            .Where(r => r.HoldId == holdId && r.UserId == userId && r.Status == ReservationStatus.Held)
            .ExecuteDeleteAsync(ct);
        return deleted > 0;
    }

    /// <summary>
    /// Turns a whole, unexpired hold into sold seats. All or nothing: if any seat of the hold has expired
    /// (or was swept), nothing is sold.
    /// </summary>
    public async Task<bool> ConfirmHoldAsync(Guid holdId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var count = await db.SeatReservations.CountAsync(r => r.HoldId == holdId, ct);
        var updated = await db.SeatReservations
            .Where(r => r.HoldId == holdId && r.Status == ReservationStatus.Held && r.ExpiresAt > now)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Status, ReservationStatus.Sold)
                    .SetProperty(r => r.ExpiresAt, (DateTimeOffset?)null),
                ct);

        if (count > 0 && updated == count)
        {
            await transaction.CommitAsync(ct);
            return true;
        }

        await transaction.RollbackAsync(CancellationToken.None);
        return false;
    }

    /// <summary>Every seat of the screening with its state. Null when the screening does not exist.</summary>
    public async Task<SeatMapDto?> GetSeatMapAsync(Guid screeningId, Guid? userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        var hall = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == screeningId)
            .Join(db.Auditoriums, s => s.AuditoriumId, a => a.Id, (s, a) => new { a.Id, a.Rows, a.SeatsPerRow })
            .FirstOrDefaultAsync(ct);
        if (hall is null)
        {
            return null;
        }

        var seats = await db.Seats.AsNoTracking()
            .Where(s => s.AuditoriumId == hall.Id)
            .OrderBy(s => s.Row).ThenBy(s => s.Number)
            .ToListAsync(ct);

        var reservations = await db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screeningId && (r.Status == ReservationStatus.Sold || r.ExpiresAt > now))
            .Select(r => new { r.SeatId, r.Status, r.UserId })
            .ToDictionaryAsync(r => r.SeatId, ct);

        var states = seats.Select(seat =>
        {
            var state = SeatStates.Available;
            var heldByMe = false;
            if (reservations.TryGetValue(seat.Id, out var reservation))
            {
                state = reservation.Status == ReservationStatus.Sold ? SeatStates.Sold : SeatStates.Held;
                heldByMe = state == SeatStates.Held && userId is not null && reservation.UserId == userId;
            }

            return new SeatStateDto(seat.Id, seat.Row, seat.Number, seat.Kind.ToString(), state, heldByMe);
        }).ToList();

        return new SeatMapDto(screeningId, hall.Id, hall.Rows, hall.SeatsPerRow, states);
    }
}
