using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;

namespace Seatline.Api.Controllers;

/// <summary>Box office screening scheduling.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/screenings")]
public sealed class AdminScreeningsController(
    AppDbContext db,
    TimeProvider clock,
    IOptions<ScreeningOptions> options,
    ISeatChangeNotifier notifier,
    IOccupancyNotifier occupancy,
    OrderLifecycle orders,
    ILogger<AdminScreeningsController> logger) : ControllerBase
{
    private readonly ScreeningOptions _options = options.Value;
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    /// <summary>Screenings (including cancelled) starting on the given calendar day in the cinema time zone.</summary>
    [HttpGet]
    [ProducesResponseType<AdminScreeningDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AdminScreeningDto>>> List(DateOnly? date, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (from, to) = CinemaDays.Range(date ?? CinemaDays.Today(now, _zone), _zone);
        var spanish = RequestLanguage.IsSpanish(Request);

        return await db.Screenings.AsNoTracking()
            .Where(s => s.StartsAt >= from && s.StartsAt < to)
            .OrderBy(s => s.StartsAt)
            .Select(s => new AdminScreeningDto(
                s.Id,
                s.MovieId,
                spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title,
                s.AuditoriumId,
                s.StartsAt,
                s.EndsAt,
                s.Price,
                s.Status.ToString(),
                db.SeatReservations.Count(r =>
                    r.ScreeningId == s.Id && r.Status == ReservationStatus.Held && r.ExpiresAt > now),
                db.SeatReservations.Count(r => r.ScreeningId == s.Id && r.Status == ReservationStatus.Sold)))
            .ToListAsync(ct);
    }

    [HttpPost]
    [ProducesResponseType<ScreeningDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ScreeningDto>> Create(CreateScreeningRequest request, CancellationToken ct)
    {
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.MovieId, ct);
        var hall = await db.Auditoriums.AsNoTracking().FirstOrDefaultAsync(a => a.Id == request.AuditoriumId, ct);
        if (movie is null)
        {
            ModelState.AddModelError(nameof(CreateScreeningRequest.MovieId), "Movie does not exist.");
        }

        if (hall is null)
        {
            ModelState.AddModelError(nameof(CreateScreeningRequest.AuditoriumId), "Auditorium does not exist.");
        }

        var startsAt = request.StartsAt.ToUniversalTime();
        if (startsAt <= clock.GetUtcNow())
        {
            ModelState.AddModelError(nameof(CreateScreeningRequest.StartsAt), "StartsAt must be in the future.");
        }

        if (movie is null || hall is null || !ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var endsAt = startsAt.AddMinutes(movie.DurationMinutes + _options.CleaningMinutes);

        // Serialize creations per auditorium: concurrent inserts that conflict on the GiST exclusion constraint can
        // deadlock each other, so take the hall's lock first and let the pre-check below give the friendly 409.
        // The constraint stays the backstop.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.AuditoriumSchedule(hall.Id), ct);

        var clash = await db.Screenings.AsNoTracking()
            .Where(s => s.AuditoriumId == hall.Id
                && s.Status == ScreeningStatus.Scheduled
                && s.StartsAt < endsAt
                && s.EndsAt > startsAt)
            .OrderBy(s => s.StartsAt)
            .Select(s => new { s.StartsAt, s.EndsAt, s.Movie.Title })
            .FirstOrDefaultAsync(ct);
        if (clash is not null)
        {
            return Overlap(
                $"{hall.Name} is busy from {Local(clash.StartsAt):HH:mm} to {Local(clash.EndsAt):HH:mm} with {clash.Title}.");
        }

        var screening = new Screening
        {
            Id = Guid.NewGuid(),
            MovieId = movie.Id,
            AuditoriumId = hall.Id,
            StartsAt = startsAt,
            EndsAt = endsAt,
            Price = request.Price,
            Status = ScreeningStatus.Scheduled,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Screenings.Add(screening);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (PostgresErrors.IsExclusionViolation(e))
        {
            // Backstop: another writer took the slot without the auditorium lock.
            return Overlap($"{hall.Name} is already booked for that time.");
        }
        catch (Exception e) when (PostgresErrors.IsRetryableConflict(e))
        {
            // Safety net: a deadlock or serialization failure against such a writer is a conflict, not a 500.
            return Overlap($"{hall.Name} is already booked for that time.");
        }

        return CreatedAtAction(
            nameof(ScreeningsController.Get), "Screenings", new { id = screening.Id }, ToDto(screening, movie.TitleIn(Spanish)));
    }

    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<ScreeningDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ScreeningDto>> Cancel(Guid id, CancellationToken ct)
    {
        var screening = await db.Screenings.Include(s => s.Movie).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (screening is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.");
        }

        if (screening.Status != ScreeningStatus.Cancelled)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // Lock the screening row before touching any seat. A hold takes this row FOR SHARE (after its advisory
            // locks) and re-checks the status, so a hold either commits before we get the lock (and its rows are
            // deleted below) or waits for us and then sees Cancelled. Cancel takes no advisory locks, so this
            // ordering cannot form a cycle with holds (see SeatReservationService).
            await db.Database.ExecuteSqlAsync(
                $"""SELECT 1 FROM "Screenings" WHERE "Id" = {id} FOR UPDATE""", ct);
            await db.Entry(screening).ReloadAsync(ct);
            if (screening.Status == ScreeningStatus.Cancelled)
            {
                // Cancelled by a concurrent request while we waited for the lock.
                await transaction.CommitAsync(ct);
                return ToDto(screening, screening.Movie.TitleIn(Spanish));
            }

            // Drop the holds first (only Held rows, so a sale can never be deleted here), then refuse if anything
            // was sold. Checking after the delete also catches a confirmation that committed in between:
            // the DELETE waits for it and then skips its now-Sold rows.
            var freed = await db.SeatReservations
                .FromSql($"""
                    DELETE FROM "SeatReservations"
                    WHERE "ScreeningId" = {id} AND "Status" = {nameof(ReservationStatus.Held)}
                    RETURNING *
                    """)
                .AsNoTracking()
                .ToListAsync(ct);
            if (await db.SeatReservations.AnyAsync(r => r.ScreeningId == id && r.Status == ReservationStatus.Sold, ct))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Screening has sold seats.",
                    detail: "Seats for this screening have already been sold, so it cannot be cancelled.");
            }

            screening.Status = ScreeningStatus.Cancelled;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            // Only after the commit, and never under the screening lock: tell watchers the seats are free and close
            // the screening's payment pages (a payment that completes anyway is refunded as "screening cancelled").
            // Staff watching its occupancy refetch (its holds are gone and it left the door's list).
            // Best effort and not tied to the request: the sweeper closes any page missed here.
            await NotifyFreedAsync(id, [.. freed.Select(r => r.SeatId).Distinct()]);
            await NotifyOccupancyAsync(id);
            await orders.ExpirePendingForScreeningAsync(id, CancellationToken.None);
        }

        return ToDto(screening, screening.Movie.TitleIn(Spanish));
    }

    private async Task NotifyFreedAsync(Guid screeningId, IReadOnlyList<Guid> seatIds)
    {
        if (seatIds.Count == 0)
        {
            return;
        }

        try
        {
            await notifier.NotifyAsync(
                screeningId,
                [.. seatIds.Select(seatId => new SeatStateChange(seatId, SeatStates.Available))],
                CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Notifying the seats freed by cancelling screening {ScreeningId} failed.", screeningId);
        }
    }

    private async Task NotifyOccupancyAsync(Guid screeningId)
    {
        try
        {
            await occupancy.NotifyAsync(screeningId, CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Notifying the occupancy of cancelled screening {ScreeningId} failed.", screeningId);
        }
    }

    private ObjectResult Overlap(string detail) =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: "Screening overlaps another one.", detail: detail);

    private bool Spanish => RequestLanguage.IsSpanish(Request);

    private DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, _zone);

    private static ScreeningDto ToDto(Screening s, string movieTitle) =>
        new(s.Id, s.MovieId, movieTitle, s.AuditoriumId, s.StartsAt, s.EndsAt, s.Price, s.Status.ToString());
}
