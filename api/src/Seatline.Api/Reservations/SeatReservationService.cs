using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Door;

namespace Seatline.Api.Reservations;

/// <summary>
/// Seat holds and their confirmation. The guarantee that two people never get the same seat comes from
/// the unique index on (ScreeningId, SeatId), not from any pre-check: the insert either wins or fails.
/// Advisory locks (see <see cref="AdvisoryLocks"/>) only order concurrent hold changes so they never deadlock.
/// Every change is reported to <see cref="ISeatChangeNotifier"/> (public map) and <see cref="IOccupancyNotifier"/>
/// (staff counts) after its transaction commits.
/// </summary>
public sealed class SeatReservationService(
    AppDbContext db,
    TimeProvider clock,
    IOptions<HoldOptions> options,
    ISeatChangeNotifier notifier,
    IOccupancyNotifier occupancy,
    ILogger<SeatReservationService> logger)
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
        List<SeatStateChange> changes;
        List<Guid> replacedHoldIds;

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

            await LockSeatsAsync(screeningId, seatIds.Concat(mySeats).Concat(expiredSeats), ct);

            //   3. the screening row, FOR SHARE (holds never block each other on it). The status read before the
            //      transaction may be stale: a cancel takes this row FOR UPDATE before deleting holds, so either
            //      our rows commit first (and the cancel deletes them) or we wait for it and see Cancelled here.
            //      Cancel takes no advisory locks, so it never waits on 1-2 while holding the row: no cycle.
            //   4. finally the reservation rows themselves (the deletes and the insert below).
            var current = await LockScreeningForShareAsync(screeningId, ct);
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

            // Both deletes return what they actually removed: the reads above ran before the seat locks, so a
            // concurrent hold may already have cleared some of those rows (and re-taken their seats).
            var clearedExpired = new List<SeatReservation>();
            if (expiredHoldIds.Count > 0)
            {
                var holdIds = expiredHoldIds.ToArray();
                clearedExpired = await db.SeatReservations
                    .FromSql($"""
                        DELETE FROM "SeatReservations"
                        WHERE "HoldId" = ANY({holdIds}) AND "Status" = {nameof(ReservationStatus.Held)}
                            AND "ExpiresAt" <= {now}
                        RETURNING *
                        """)
                    .AsNoTracking()
                    .ToListAsync(ct);
            }

            // One hold per user and screening: the new one replaces the old one.
            var replaced = await db.SeatReservations
                .FromSql($"""
                    DELETE FROM "SeatReservations"
                    WHERE "ScreeningId" = {screeningId} AND "UserId" = {userId}
                        AND "Status" = {nameof(ReservationStatus.Held)}
                    RETURNING *
                    """)
                .AsNoTracking()
                .ToListAsync(ct);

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

            // The caller closes these holds' payment pages (OrderLifecycle), now that the change has committed.
            replacedHoldIds = [.. replaced.Select(r => r.HoldId).Distinct()];

            // What watchers must redraw, taken only from rows this transaction removed. Seats of my live hold that
            // I keep stay held, so they are left out. Expired rows are always reported: a watcher may still draw
            // them as held (it is never told about an expiry), and once deleted here the sweeper will not report
            // them either.
            var myLiveSeats = replaced.Where(r => r.ExpiresAt > now).Select(r => r.SeatId).ToHashSet();
            changes =
            [
                .. seats.Where(s => !myLiveSeats.Contains(s.Id)).Select(s => new SeatStateChange(s.Id, SeatStates.Held)),
                .. replaced.Concat(clearedExpired)
                    .Select(r => r.SeatId)
                    .Except(seatIds)
                    .Select(seatId => new SeatStateChange(seatId, SeatStates.Available)),
            ];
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

        await NotifyAsync(screeningId, changes);
        return new HoldResult.Success(new HoldDto(holdId, screeningId, seats, expiresAt, clock.GetUtcNow()), replacedHoldIds);
    }

    /// <summary>Releases one of the user's holds. False when it does not exist or belongs to someone else.</summary>
    public async Task<bool> ReleaseAsync(Guid holdId, Guid userId, CancellationToken ct)
    {
        var hold = await db.SeatReservations.AsNoTracking()
            .Where(r => r.HoldId == holdId && r.UserId == userId && r.Status == ReservationStatus.Held)
            .Select(r => new { r.ScreeningId, r.SeatId })
            .ToListAsync(ct);
        if (hold.Count == 0)
        {
            return false;
        }

        var screeningId = hold[0].ScreeningId;
        List<SeatReservation> deleted;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Same lock order as HoldOnceAsync (owner lock, then seat locks ascending, then the rows), so a release
            // racing a hold change or a confirmation of the same seats queues instead of deadlocking. A hold never
            // gains seats after it is created, so the seats read above cover every row the delete can touch.
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldOwner(userId, screeningId), ct);
            await LockSeatsAsync(screeningId, hold.Select(r => r.SeatId), ct);

            deleted = await db.SeatReservations
                .FromSql($"""
                    DELETE FROM "SeatReservations"
                    WHERE "HoldId" = {holdId} AND "UserId" = {userId} AND "Status" = {nameof(ReservationStatus.Held)}
                    RETURNING *
                    """)
                .AsNoTracking()
                .ToListAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // Expired rows included: watchers may still draw them as held (see HoldOnceAsync).
        await NotifyAsync(
            screeningId, [.. deleted.Select(r => new SeatStateChange(r.SeatId, SeatStates.Available))]);
        return deleted.Count > 0;
    }

    /// <summary>
    /// Turns a whole, unexpired hold into sold seats. All or nothing: if any seat of the hold has expired
    /// (or was swept), nothing is sold. Confirming a hold that is already sold changes nothing and says so.
    /// </summary>
    public async Task<ConfirmOutcome> ConfirmHoldAsync(Guid holdId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        var hold = await db.SeatReservations.AsNoTracking()
            .Where(r => r.HoldId == holdId)
            .Select(r => new { r.ScreeningId, r.UserId, r.SeatId })
            .ToListAsync(ct);
        if (hold.Count == 0)
        {
            return ConfirmOutcome.Gone;
        }

        var screeningId = hold[0].ScreeningId;
        List<Guid> soldSeats;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Same lock order as HoldOnceAsync: owner lock, seat locks ascending, the screening row FOR SHARE, then
            // the rows. A hold change or release of these seats can no longer interleave with the update below.
            // A cancel takes the screening row FOR UPDATE before deleting Held rows, so a confirmation racing it
            // either sells first (and the cancel refuses with 409) or waits and then sees the screening Cancelled.
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldOwner(hold[0].UserId, screeningId), ct);
            await LockSeatsAsync(screeningId, hold.Select(r => r.SeatId), ct);
            var screening = await LockScreeningForShareAsync(screeningId, ct);

            // Re-read under the locks: the hold may have been released, replaced, swept or sold meanwhile.
            var rows = await db.SeatReservations.AsNoTracking()
                .Where(r => r.HoldId == holdId)
                .Select(r => new { r.SeatId, r.Status, r.ExpiresAt })
                .ToListAsync(ct);

            var outcome =
                rows.Count == 0 ? ConfirmOutcome.Gone
                : rows.All(r => r.Status == ReservationStatus.Sold) ? ConfirmOutcome.AlreadySold
                : screening is null || screening.Status != ScreeningStatus.Scheduled || screening.StartsAt <= now
                    ? ConfirmOutcome.Closed
                : rows.Count != hold.Count || rows.Any(r => r.Status != ReservationStatus.Held || r.ExpiresAt <= now)
                    ? ConfirmOutcome.Gone
                : ConfirmOutcome.Sold;
            if (outcome != ConfirmOutcome.Sold)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return outcome;
            }

            await db.SeatReservations
                .Where(r => r.HoldId == holdId && r.Status == ReservationStatus.Held)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(r => r.Status, ReservationStatus.Sold)
                        .SetProperty(r => r.ExpiresAt, (DateTimeOffset?)null),
                    ct);
            await transaction.CommitAsync(ct);
            soldSeats = [.. rows.Select(r => r.SeatId)];
        }

        await NotifyAsync(screeningId, [.. soldSeats.Select(seatId => new SeatStateChange(seatId, SeatStates.Sold))]);
        return ConfirmOutcome.Sold;
    }

    /// <summary>
    /// Sells seats without a live hold: a payment that completed after its hold ran out. All or nothing, and only
    /// while the screening is scheduled and has not started. A seat can be taken when it is free, held by an expired
    /// hold, or held by <paramref name="userId"/> in a live hold: the payer's own hold is converted (deleted as a
    /// whole and replaced), never an obstacle. The new rows are Sold and carry <paramref name="holdId"/>, so a later
    /// <see cref="ConfirmHoldAsync"/> of that hold reports <see cref="ConfirmOutcome.AlreadySold"/>.
    /// </summary>
    public async Task<DirectSaleOutcome> SellDirectAsync(
        Guid screeningId, Guid userId, Guid holdId, IReadOnlyList<Guid> seatIds, CancellationToken ct)
    {
        if (seatIds.Count == 0 || seatIds.Distinct().Count() != seatIds.Count)
        {
            throw new ArgumentException("A direct sale needs at least one seat, each listed once.", nameof(seatIds));
        }

        var now = clock.GetUtcNow();

        // Same safety net as HoldAsync: every attempt is a fresh all-or-nothing transaction.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SellDirectOnceAsync(screeningId, userId, holdId, seatIds, now, ct);
            }
            catch (Exception e) when (attempt < MaxHoldAttempts && PostgresErrors.IsRetryableConflict(e))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<DirectSaleOutcome> SellDirectOnceAsync(
        Guid screeningId,
        Guid userId,
        Guid holdId,
        IReadOnlyList<Guid> seatIds,
        DateTimeOffset now,
        CancellationToken ct)
    {
        List<SeatStateChange> changes;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // The block-2 lock order, exactly as in HoldOnceAsync: 1. the payer's (user, screening) lock, so the
            // payer's own holds cannot change under us; 2. seat locks ascending for every seat whose row is deleted
            // or inserted; 3. the screening row FOR SHARE; 4. the rows.
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldOwner(userId, screeningId), ct);

            // The payer's holds this sale replaces: whatever is left of the paid hold, and any live hold of theirs on
            // a requested seat (converted as a whole, like a hold replacing the previous one).
            var ownHoldIds = await db.SeatReservations
                .Where(r => r.ScreeningId == screeningId
                    && r.UserId == userId
                    && r.Status == ReservationStatus.Held
                    && (r.HoldId == holdId || seatIds.Contains(r.SeatId)))
                .Select(r => r.HoldId)
                .Distinct()
                .ToListAsync(ct);

            // Other customers' expired holds on a requested seat, cleared as a whole (see HoldOnceAsync).
            var expiredHoldIds = await db.SeatReservations
                .Where(r => r.ScreeningId == screeningId
                    && r.UserId != userId
                    && seatIds.Contains(r.SeatId)
                    && r.Status == ReservationStatus.Held
                    && r.ExpiresAt <= now)
                .Select(r => r.HoldId)
                .Distinct()
                .ToListAsync(ct);

            var clearedHoldIds = ownHoldIds.Concat(expiredHoldIds).ToList();
            var clearedSeats = clearedHoldIds.Count == 0
                ? []
                : await db.SeatReservations
                    .Where(r => clearedHoldIds.Contains(r.HoldId))
                    .Select(r => r.SeatId)
                    .ToListAsync(ct);

            await LockSeatsAsync(screeningId, seatIds.Concat(clearedSeats), ct);

            var screening = await LockScreeningForShareAsync(screeningId, ct);
            if (screening is null || screening.Status != ScreeningStatus.Scheduled)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return DirectSaleOutcome.ScreeningCancelled;
            }

            if (screening.StartsAt <= now)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return DirectSaleOutcome.ScreeningStarted;
            }

            // Both deletes return what they actually removed (the reads above ran before the seat locks).
            var removed = new List<SeatReservation>();
            if (ownHoldIds.Count > 0)
            {
                var holdIds = ownHoldIds.ToArray();
                removed.AddRange(await db.SeatReservations
                    .FromSql($"""
                        DELETE FROM "SeatReservations"
                        WHERE "HoldId" = ANY({holdIds}) AND "UserId" = {userId}
                            AND "Status" = {nameof(ReservationStatus.Held)}
                        RETURNING *
                        """)
                    .AsNoTracking()
                    .ToListAsync(ct));
            }

            if (expiredHoldIds.Count > 0)
            {
                var holdIds = expiredHoldIds.ToArray();
                removed.AddRange(await db.SeatReservations
                    .FromSql($"""
                        DELETE FROM "SeatReservations"
                        WHERE "HoldId" = ANY({holdIds}) AND "Status" = {nameof(ReservationStatus.Held)}
                            AND "ExpiresAt" <= {now}
                        RETURNING *
                        """)
                    .AsNoTracking()
                    .ToListAsync(ct));
            }

            // A seat still sold, or held live by someone else, makes this insert fail on the unique index.
            db.SeatReservations.AddRange(seatIds.Select(seatId => new SeatReservation
            {
                Id = Guid.CreateVersion7(now),
                ScreeningId = screeningId,
                SeatId = seatId,
                UserId = userId,
                HoldId = holdId,
                Status = ReservationStatus.Sold,
                ExpiresAt = null,
                CreatedAt = now,
            }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            // Converted or cleared seats that were not bought are free again. Expired rows are reported too:
            // watchers may still draw them as held (see HoldOnceAsync).
            changes =
            [
                .. seatIds.Select(seatId => new SeatStateChange(seatId, SeatStates.Sold)),
                .. removed
                    .Select(r => r.SeatId)
                    .Except(seatIds)
                    .Select(seatId => new SeatStateChange(seatId, SeatStates.Available)),
            ];
        }
        catch (DbUpdateException e) when (PostgresErrors.IsUniqueViolation(e))
        {
            // Someone else holds or bought at least one seat. Undo everything, including the deletes.
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            return DirectSaleOutcome.SeatsTaken;
        }

        await NotifyAsync(screeningId, changes);
        return DirectSaleOutcome.Sold;
    }

    /// <summary>
    /// Puts seats sold to a hold back on sale (their tickets were cancelled). Deletes the hold's <c>Sold</c> rows of
    /// <paramref name="seatIds"/> only (the hold's other seats stay sold), only while the screening has not started;
    /// after that the seats stay sold. Returns true when rows were deleted, false when the screening had started or
    /// nothing was left to release (a repeat). The freed seats are reported as available after the commit.
    /// </summary>
    public async Task<bool> ReleaseSoldSeatsAsync(
        Guid screeningId, Guid holdId, IReadOnlyCollection<Guid> seatIds, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var wanted = seatIds.Distinct().ToList();
        var sold = await db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screeningId && r.HoldId == holdId && r.Status == ReservationStatus.Sold
                && wanted.Contains(r.SeatId))
            .Select(r => new { r.UserId, r.SeatId })
            .ToListAsync(ct);
        if (sold.Count == 0)
        {
            return false;
        }

        List<SeatReservation> deleted;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // The block-2 lock order, as in ReleaseAsync: owner lock, seat locks ascending, the screening row FOR
            // SHARE, then the rows. Sold rows never gain seats, so the seats read above cover every row deleted below.
            var seatArray = sold.Select(r => r.SeatId).ToArray();
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldOwner(sold[0].UserId, screeningId), ct);
            await LockSeatsAsync(screeningId, sold.Select(r => r.SeatId), ct);
            var screening = await LockScreeningForShareAsync(screeningId, ct);
            if (screening is null || screening.StartsAt <= now)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return false;
            }

            deleted = await db.SeatReservations
                .FromSql($"""
                    DELETE FROM "SeatReservations"
                    WHERE "ScreeningId" = {screeningId} AND "HoldId" = {holdId}
                        AND "Status" = {nameof(ReservationStatus.Sold)} AND "SeatId" = ANY({seatArray})
                    RETURNING *
                    """)
                .AsNoTracking()
                .ToListAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await NotifyAsync(
            screeningId, [.. deleted.Select(r => new SeatStateChange(r.SeatId, SeatStates.Available))]);
        return deleted.Count > 0;
    }

    /// <summary>Takes the (screening, seat) advisory lock of every seat, ascending by key (step 2 of the lock order).</summary>
    private async Task LockSeatsAsync(Guid screeningId, IEnumerable<Guid> seatIds, CancellationToken ct)
    {
        var keys = seatIds.Select(seatId => AdvisoryLocks.Seat(screeningId, seatId)).Distinct().Order();
        foreach (var key in keys)
        {
            await AdvisoryLocks.AcquireAsync(db, key, ct);
        }
    }

    /// <summary>Reads the screening row FOR SHARE (step 3 of the lock order). Null when it does not exist.</summary>
    private async Task<Screening?> LockScreeningForShareAsync(Guid screeningId, CancellationToken ct) =>
        (await db.Screenings
            .FromSql($"""SELECT * FROM "Screenings" WHERE "Id" = {screeningId} FOR SHARE""")
            .AsNoTracking()
            .ToListAsync(ct))
        .SingleOrDefault();

    /// <summary>
    /// Reports committed seat changes. Never fails the caller: the change already happened, and a watcher that
    /// misses a message catches up when it re-fetches the map. Not cancelled with the request for the same reason.
    /// </summary>
    private async Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes)
    {
        if (changes.Count == 0)
        {
            return;
        }

        try
        {
            await notifier.NotifyAsync(screeningId, changes, CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogWarning(
                e, "Notifying {Count} seat changes of screening {ScreeningId} failed.", changes.Count, screeningId);
        }

        try
        {
            await occupancy.NotifyAsync(screeningId, CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Notifying the occupancy of screening {ScreeningId} failed.", screeningId);
        }
    }

    /// <summary>Every seat of the screening with its state. Null when the screening does not exist.</summary>
    public async Task<SeatMapDto?> GetSeatMapAsync(Guid screeningId, Guid? userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        var hall = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == screeningId)
            .Join(db.Auditoriums, s => s.AuditoriumId, a => a.Id, (s, a) => new { a.Id, a.Lines, a.Columns })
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

            return new SeatStateDto(
                seat.Id, seat.Row, seat.Number, seat.Line, seat.Column, seat.Kind.ToString(), state, heldByMe);
        }).ToList();

        return new SeatMapDto(screeningId, hall.Id, hall.Lines, hall.Columns, states);
    }
}
