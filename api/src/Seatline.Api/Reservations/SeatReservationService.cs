using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;

namespace Seatline.Api.Reservations;

/// <summary>
/// Seat holds and their confirmation. The guarantee that two people never get the same seat comes from
/// the unique index on (ScreeningId, SeatId), not from any pre-check: the insert either wins or fails.
/// Advisory locks (see <see cref="AdvisoryLocks"/>) only order concurrent hold changes so they never deadlock.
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

        // The locks below should make deadlocks impossible; the retry is only a safety net (it never turns into
        // a double booking: every attempt is a fresh, all-or-nothing transaction checked by the unique index).
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await HoldOnceAsync(screeningId, userId, seatIds, seats, now, ct);
            }
            catch (Exception e) when (attempt < MaxHoldAttempts && PostgresErrors.IsRetryableConflict(e))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private const int MaxHoldAttempts = 3;

    private async Task<HoldResult> HoldOnceAsync(
        Guid screeningId,
        Guid userId,
        IReadOnlyList<Guid> seatIds,
        IReadOnlyList<SeatRefDto> seats,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var holdId = Guid.CreateVersion7(now);
        var expiresAt = now.AddMinutes(_options.DurationMinutes);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Lock order (always the same, so lock waits can never form a cycle):
            //   1. the caller's (user, screening) lock: one hold change per user at a time, so concurrent
            //      requests from the same user cannot create two holds;
            //   2. a (screening, seat) lock for every seat this transaction will delete or insert, ascending by key.
            // Deleting a row makes other inserts of that seat wait on us, just like inserting it does, so the
            // seats of the caller's current hold and of the expired holds we clear are locked too.
            // The unique index on (ScreeningId, SeatId) remains the actual guarantee; the locks only make
            // contenders queue instead of deadlocking.
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldOwner(userId, screeningId), ct);

            var mySeats = await db.SeatReservations
                .Where(r => r.ScreeningId == screeningId && r.UserId == userId && r.Status == ReservationStatus.Held)
                .Select(r => r.SeatId)
                .ToListAsync(ct);

            // Expired holds still occupy the unique index until the sweeper runs. Clear every expired hold that
            // touches a requested seat as a whole: deleting only some of its rows would let a confirmation that
            // raced the expiry sell the rest of it.
            var expiredHoldIds = await db.SeatReservations
                .Where(r => r.ScreeningId == screeningId
                    && seatIds.Contains(r.SeatId)
                    && r.Status == ReservationStatus.Held
                    && r.ExpiresAt <= now)
                .Select(r => r.HoldId)
                .Distinct()
                .ToListAsync(ct);
            var expiredSeats = expiredHoldIds.Count == 0
                ? []
                : await db.SeatReservations
                    .Where(r => expiredHoldIds.Contains(r.HoldId))
                    .Select(r => r.SeatId)
                    .ToListAsync(ct);

            var seatLocks = seatIds.Concat(mySeats).Concat(expiredSeats)
                .Select(seatId => AdvisoryLocks.Seat(screeningId, seatId))
                .Distinct()
                .Order();
            foreach (var key in seatLocks)
            {
                await AdvisoryLocks.AcquireAsync(db, key, ct);
            }

            //   3. the screening row, FOR SHARE (holds never block each other on it). The status read before the
            //      transaction may be stale: a cancel takes this row FOR UPDATE before deleting holds, so either
            //      our rows commit first (and the cancel deletes them) or we wait for it and see Cancelled here.
            //      Cancel takes no advisory locks, so it never waits on 1-2 while holding the row: no cycle.
            //   4. finally the reservation rows themselves (the deletes and the insert below).
            var current = (await db.Screenings
                    .FromSql($"""SELECT * FROM "Screenings" WHERE "Id" = {screeningId} FOR SHARE""")
                    .AsNoTracking()
                    .ToListAsync(ct))
                .SingleOrDefault();
            if (current is null || current.Status != ScreeningStatus.Scheduled)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return new HoldResult.Closed("This screening is cancelled.");
            }

            if (current.StartsAt <= now)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return new HoldResult.Closed("This screening has already started.");
            }

            if (expiredHoldIds.Count > 0)
            {
                await db.SeatReservations
                    .Where(r => expiredHoldIds.Contains(r.HoldId)
                        && r.Status == ReservationStatus.Held
                        && r.ExpiresAt <= now)
                    .ExecuteDeleteAsync(ct);
            }

            // One hold per user and screening: the new one replaces the old one.
            await db.SeatReservations
                .Where(r => r.ScreeningId == screeningId && r.UserId == userId && r.Status == ReservationStatus.Held)
                .ExecuteDeleteAsync(ct);

            db.SeatReservations.AddRange(seats.Select(seat => new SeatReservation
            {
                Id = Guid.CreateVersion7(now),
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
        // Only a still-Scheduled screening can sell seats. A cancel deletes Held rows while holding the screening
        // row FOR UPDATE, so a confirmation racing it either sells first (and the cancel refuses with 409) or
        // finds its rows gone or the screening Cancelled, and sells nothing.
        var updated = await db.SeatReservations
            .Where(r => r.HoldId == holdId
                && r.Status == ReservationStatus.Held
                && r.ExpiresAt > now
                && db.Screenings.Any(s => s.Id == r.ScreeningId && s.Status == ScreeningStatus.Scheduled))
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
