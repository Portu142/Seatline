using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Controllers;

/// <summary>Box office screening scheduling.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/screenings")]
public sealed class AdminScreeningsController(
    AppDbContext db,
    TimeProvider clock,
    IOptions<ScreeningOptions> options,
    IOptions<CancellationOptions> cancellation,
    ISeatChangeNotifier notifier,
    IOccupancyNotifier occupancy,
    OrderLifecycle orders,
    ScreeningReschedule reschedule,
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    ILogger<AdminScreeningsController> logger) : ControllerBase
{
    private readonly ScreeningOptions _options = options.Value;
    private readonly TimeSpan _window = cancellation.Value.Window;
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    /// <summary>Screenings (including cancelled) starting on the given calendar day in the cinema time zone.</summary>
    [HttpGet]
    [ProducesResponseType<AdminScreeningDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AdminScreeningDto>>> List(DateOnly? date, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (from, to) = CinemaDays.Range(date ?? CinemaDays.Today(now, _zone), _zone);
        var spanish = RequestLanguage.IsSpanish(Request);

        var rows = await db.Screenings.AsNoTracking()
            .Where(s => s.StartsAt >= from && s.StartsAt < to)
            .OrderBy(s => s.StartsAt)
            .Select(s => new
            {
                s.Id,
                s.MovieId,
                MovieTitle = spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title,
                s.AuditoriumId,
                Hall = db.Auditoriums.Where(a => a.Id == s.AuditoriumId).Select(a => new { a.Name, a.Capacity }).First(),
                s.StartsAt,
                s.EndsAt,
                s.Price,
                s.Status,
                Held = db.SeatReservations.Count(r =>
                    r.ScreeningId == s.Id && r.Status == ReservationStatus.Held && r.ExpiresAt > now),
                Sold = db.SeatReservations.Count(r => r.ScreeningId == s.Id && r.Status == ReservationStatus.Sold),
            })
            .ToListAsync(ct);

        // Buyers come from the canonical query; counter buyers without an address are those the edit form must warn about.
        var ids = rows.Select(r => r.Id).ToList();
        var buyers = (await ScreeningBuyers.Of(db)
                .Where(o => ids.Contains(o.ScreeningId))
                .Select(o => new { o.ScreeningId, o.Provider, o.CustomerEmail })
                .ToListAsync(ct))
            .ToLookup(o => o.ScreeningId);

        return rows
            .Select(r => new AdminScreeningDto(
                r.Id,
                r.MovieId,
                r.MovieTitle,
                r.AuditoriumId,
                r.Hall.Name,
                r.Hall.Capacity,
                r.StartsAt,
                r.EndsAt,
                r.Price,
                r.Status.ToString(),
                r.Held,
                r.Sold,
                buyers[r.Id].Count(),
                buyers[r.Id].Count(o =>
                    o.Provider == PaymentProviders.Counter && string.IsNullOrWhiteSpace(o.CustomerEmail))))
            .ToList();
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

        // Read again under the lock: the hall may have been deactivated or deleted since the first read.
        hall = await db.Auditoriums.AsNoTracking().FirstOrDefaultAsync(a => a.Id == hall.Id, ct);
        if (hall is not { Active: true })
        {
            ModelState.AddModelError(
                nameof(CreateScreeningRequest.AuditoriumId),
                hall is null ? "Auditorium does not exist." : "Auditorium is not active.");
            return ValidationProblem(ModelState);
        }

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
        ActivityLog.Add(
            db,
            await ActivityLog.ActorAsync(db, User, ct),
            ActivityActions.ScreeningCreated,
            screening.Id,
            movie.Title,
            new { startsAt = screening.StartsAt, auditorium = hall.Name },
            screening.CreatedAt);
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
            nameof(ScreeningsController.Get), "Screenings", new { id = screening.Id },
            ToDto(screening, movie.TitleIn(Spanish), hall.Name));
    }

    /// <summary>
    /// Edits a screening that has not started: its time and price, and its film while nothing is sold or held. With
    /// buyers the time may only move when neither the current nor the new start is inside the cancellation window
    /// (<see cref="CancelRules.IsTooLate"/>), so buyers keep their right to cancel online. Every rule is decided under
    /// the locks, against the injected clock; a refusal is a 409 with a <c>reason</c> extension. An edit that changes
    /// nothing is a 200 with no entry, so a double click writes once. The 200 is the screening plus <c>notified</c>,
    /// the number of time-change notices this edit wrote.
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType<UpdatedScreeningDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UpdatedScreeningDto>> Update(Guid id, UpdateScreeningRequest request, CancellationToken ct)
    {
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.MovieId, ct);
        if (movie is null)
        {
            ModelState.AddModelError(nameof(UpdateScreeningRequest.MovieId), "Movie does not exist.");
        }

        var startsAt = request.StartsAt.ToUniversalTime();
        if (startsAt <= clock.GetUtcNow())
        {
            ModelState.AddModelError(nameof(UpdateScreeningRequest.StartsAt), "StartsAt must be in the future.");
        }

        if (movie is null || !ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        // The auditorium never changes, so it can be read before the locks; everything else is read after them.
        var hall = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == id)
            .Join(db.Auditoriums, s => s.AuditoriumId, a => a.Id, (s, a) => new { a.Id, a.Name })
            .FirstOrDefaultAsync(ct);
        if (hall is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.");
        }

        // Lock order: 1. the hall's schedule lock (advisory), 2. the screening row FOR UPDATE.
        // No cycle with the other writers: holds, sales and releases take seat advisory locks (and their owner lock)
        // and then the screening row FOR SHARE, and never the hall lock; create takes only the hall lock; cancel
        // takes only the row. So nobody holds the row or a seat lock while waiting for the hall lock, and the only
        // transactions that take both of ours (other edits) take them in this same order. Holding the row FOR UPDATE
        // keeps new holds, new sales (ConfirmHoldAsync takes the row FOR SHARE) and releases of sold seats out until
        // we commit, so the reservations are a stable set. The Paid decision is not: it commits later on another
        // connection, which is why a Sold seat without a Paid order refuses a move (sale_in_progress).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.AuditoriumSchedule(hall.Id), ct);
        await db.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM "Screenings" WHERE "Id" = {id} FOR UPDATE""", ct);
        var screening = await db.Screenings.Include(s => s.Movie).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (screening is null)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.");
        }

        // The film is read again under the locks: it may have been deleted or its duration edited since the first read.
        movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.MovieId, ct);
        if (movie is null)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            ModelState.AddModelError(nameof(UpdateScreeningRequest.MovieId), "Movie does not exist.");
            return ValidationProblem(ModelState);
        }

        var now = clock.GetUtcNow();
        if (screening.Status == ScreeningStatus.Cancelled)
        {
            return await RefuseAsync(
                transaction, "screening_cancelled", "Screening is cancelled.", "A cancelled screening cannot be edited.");
        }

        if (now >= screening.StartsAt)
        {
            return await RefuseAsync(
                transaction, "screening_started", "Screening has started.", "This screening has already started, so it cannot be edited.");
        }

        var movieChanged = screening.MovieId != movie.Id;
        var timeChanged = screening.StartsAt != startsAt;
        var priceChanged = screening.Price != request.Price;
        if (!movieChanged && !timeChanged && !priceChanged)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return ToUpdatedDto(screening, screening.Movie.TitleIn(Spanish), hall.Name, 0);
        }

        // Any Sold or Held reservation, expired holds included (they hold their seats until the sweeper clears them).
        if (movieChanged && await db.SeatReservations.AnyAsync(r => r.ScreeningId == id, ct))
        {
            return await RefuseAsync(
                transaction, "has_sales", "Screening has sales.",
                "It has sales or a purchase in progress, so its film cannot change.");
        }

        // A sale commits in two steps: its seats become Sold (on their own connection, under the row FOR SHARE), and
        // only later does the order become Paid with its tickets. Between them the seats are sold but there is no
        // buyer yet, so the buyer rule below cannot see the sale. Moving then would skip the window check and, with
        // notices, miss the buyer. Refuse any time change in that state; the order rows are never locked here (the
        // Paid path would deadlock with us).
        if (timeChanged)
        {
            var unpaid = await db.SeatReservations.AsNoTracking()
                .Where(r => r.ScreeningId == id
                    && r.Status == ReservationStatus.Sold
                    && !db.Tickets.Any(t => t.ScreeningId == id
                        && t.SeatId == r.SeatId
                        && t.Status != TicketStatus.Cancelled
                        && db.Orders.Any(o => o.Id == t.OrderId && o.Status == OrderStatus.Paid)))
                .OrderBy(r => r.CreatedAt)
                .Select(r => new { r.Id, r.SeatId })
                .Take(10)
                .ToListAsync(ct);
            if (unpaid.Count > 0)
            {
                // Normally gone within moments; one that lingers is a stuck sale staff may need to look at.
                logger.LogWarning(
                    "Edit of screening {ScreeningId} refused: sale in progress. Sold seats with no Paid order: seats {SeatIds}, reservations {ReservationIds}.",
                    id, string.Join(", ", unpaid.Select(r => r.SeatId)), string.Join(", ", unpaid.Select(r => r.Id)));
                return await RefuseAsync(
                    transaction, "sale_in_progress", "A sale is in progress.",
                    "A sale is being completed for this screening. Try again in a moment.");
            }
        }

        if (timeChanged
            && (CancelRules.IsTooLate(screening.StartsAt, now, _window) || CancelRules.IsTooLate(startsAt, now, _window))
            && await ScreeningBuyers.Of(db, id).AnyAsync(ct))
        {
            return await RefuseAsync(
                transaction, "too_close", "Screening is too close to move.",
                $"It has buyers, so it cannot move when it or its new time is less than {_window.TotalHours:0.##} hours away.");
        }

        // EndsAt only moves with the time or the film: a price-only edit must not pick up a duration or cleaning
        // change made since the screening was scheduled (that could create an overlap nobody checked).
        var endsAt = timeChanged || movieChanged
            ? startsAt.AddMinutes(movie.DurationMinutes + _options.CleaningMinutes)
            : screening.EndsAt;
        if (timeChanged || movieChanged)
        {
            var clash = await db.Screenings.AsNoTracking()
                .Where(s => s.AuditoriumId == hall.Id
                    && s.Id != id
                    && s.Status == ScreeningStatus.Scheduled
                    && s.StartsAt < endsAt
                    && s.EndsAt > startsAt)
                .OrderBy(s => s.StartsAt)
                .Select(s => new { s.StartsAt, s.EndsAt, s.Movie.Title })
                .FirstOrDefaultAsync(ct);
            if (clash is not null)
            {
                return await RefuseAsync(
                    transaction, OverlapReason, OverlapTitle,
                    $"{hall.Name} is busy from {Local(clash.StartsAt):HH:mm} to {Local(clash.EndsAt):HH:mm} with {clash.Title}.");
            }
        }

        var changes = ActivityLog.Diff(
            ("movie", screening.Movie.Title, movie.Title, false),
            ("startsAt", screening.StartsAt, startsAt, false),
            ("price", screening.Price, request.Price, false));
        var previousStartsAt = screening.StartsAt;
        var notified = 0;
        screening.MovieId = movie.Id;
        screening.StartsAt = startsAt;
        screening.EndsAt = endsAt;
        screening.Price = request.Price;
        try
        {
            // The notices read the new time from the database, so it is saved first (same transaction).
            if (timeChanged)
            {
                await db.SaveChangesAsync(ct);
                notified = await reschedule.NotifyAsync(id, previousStartsAt, now, ct);
            }

            ActivityLog.Add(
                db,
                await ActivityLog.ActorAsync(db, User, ct),
                ActivityActions.ScreeningUpdated,
                screening.Id,
                movie.Title,
                new { startsAt = previousStartsAt, auditorium = hall.Name, changes, notified },
                now);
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
            return Overlap($"{hall.Name} is already booked for that time.");
        }

        return ToUpdatedDto(screening, movie.TitleIn(Spanish), hall.Name, notified);
    }

    /// <summary>Rolls the transaction back and answers 409 with the <c>reason</c> extension.</summary>
    private async Task<ActionResult<UpdatedScreeningDto>> RefuseAsync(
        IDbContextTransaction transaction, string reason, string title, string detail)
    {
        await transaction.RollbackAsync(CancellationToken.None);
        return Conflict(reason, title, detail);
    }

    private ObjectResult Conflict(string reason, string title, string detail)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, StatusCodes.Status409Conflict, title, detail: detail);
        problem.Extensions["reason"] = reason;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }

    /// <summary>
    /// Cancels a screening that has not started (409 <c>screening_started</c> once it has, sales or not). Its holds
    /// are dropped and the response returns as soon as Cancelled commits; its sold seats stay sold. Afterwards, not
    /// tied to the request, its payment pages are closed and every Paid order is cancelled and refunded
    /// (<see cref="OrderLifecycle.CancelPaidOrdersOfScreeningAsync"/>); the sweeper finishes whatever that run misses.
    /// Cancelling a cancelled screening is a no-op 200.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<CancelledScreeningDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CancelledScreeningDto>> Cancel(Guid id, CancellationToken ct)
    {
        var screening = await db.Screenings.Include(s => s.Movie).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (screening is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.");
        }

        // Read before anything commits, so failing to read it cannot answer 500 for a cancel that went through.
        var hallName = await db.Auditoriums.Where(a => a.Id == screening.AuditoriumId).Select(a => a.Name).SingleAsync(ct);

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
                return ToCancelledDto(screening, hallName, await CounterRefundsAsync(id, ct));
            }

            // Decided under the row lock, against the injected clock: once it has started it cannot be cancelled.
            if (clock.GetUtcNow() >= screening.StartsAt)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                var problem = ProblemDetailsFactory.CreateProblemDetails(
                    HttpContext,
                    StatusCodes.Status409Conflict,
                    "Screening has started.",
                    detail: "This screening has already started, so it cannot be cancelled.");
                problem.Extensions["reason"] = "screening_started";
                return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
            }

            // Drop the holds (only Held rows, so a sale can never be deleted here). Sold seats stay sold: nothing can
            // be bought for a cancelled screening, and their Paid orders are refunded after the commit.
            var freed = await db.SeatReservations
                .FromSql($"""
                    DELETE FROM "SeatReservations"
                    WHERE "ScreeningId" = {id} AND "Status" = {nameof(ReservationStatus.Held)}
                    RETURNING *
                    """)
                .AsNoTracking()
                .ToListAsync(ct);

            screening.Status = ScreeningStatus.Cancelled;

            // The entry commits with the status change, so only the call that cancels writes it. Its snapshot is the
            // Paid orders (online and counter) and what they still hold, read under the screening lock.
            var paid = await db.Orders.AsNoTracking()
                .Where(o => o.ScreeningId == id && o.Status == OrderStatus.Paid)
                .Select(o => db.Tickets
                    .Where(t => t.OrderId == o.Id && t.Status != TicketStatus.Cancelled)
                    .Sum(t => (decimal?)t.PaidPrice) ?? 0m)
                .ToListAsync(ct);
            ActivityLog.Add(
                db,
                await ActivityLog.ActorAsync(db, User, ct),
                ActivityActions.ScreeningCancelled,
                screening.Id,
                screening.Movie.Title,
                new
                {
                    startsAt = screening.StartsAt,
                    auditorium = hallName,
                    orders = paid.Count,
                    amount = paid.Sum(),
                },
                clock.GetUtcNow());
            await db.SaveChangesAsync(ct);

            // What staff must hand back at the desk, read under the screening lock before the commit: no sweeper run
            // or gateway call can have closed a counter order yet, and a retry of a failed request cannot report 0.
            var counterRefunds = await CounterRefundsAsync(id, ct);
            await transaction.CommitAsync(ct);

            // Only after the commit, and never under the screening lock: tell watchers the seats are free and close
            // the screening's payment pages (a payment that completes anyway is refunded as "screening cancelled").
            // Staff watching its occupancy refetch (its holds are gone and it left the door's list).
            // Best effort and not tied to the request: the sweeper closes any page missed here.
            await NotifyFreedAsync(id, [.. freed.Select(r => r.SeatId).Distinct()]);
            await NotifyOccupancyAsync(id);
            await orders.ExpirePendingForScreeningAsync(id, CancellationToken.None);

            // The refunds run after the response (one gateway call per order): on a scope of their own, never awaited.
            // A crash or an outage mid-way is finished by the sweeper (CancelPaidOrdersOfCancelledScreeningsAsync).
            RefundInBackground(id);
            return ToCancelledDto(screening, hallName, counterRefunds);
        }

        return ToCancelledDto(screening, hallName, await CounterRefundsAsync(id, ct));
    }

    /// <summary>
    /// The counter orders of the screening still Paid, and how much of each is not refunded yet, split by payment method
    /// (an earlier partial cancel already handed some back). Zeros when there are none.
    /// </summary>
    private async Task<CounterRefundsDto> CounterRefundsAsync(Guid screeningId, CancellationToken ct)
    {
        var open = await db.Orders.AsNoTracking()
            .Where(o => o.ScreeningId == screeningId && o.Provider == PaymentProviders.Counter
                && o.Status == OrderStatus.Paid)
            .Select(o => new
            {
                o.PaymentMethod,
                Left = o.Amount - (db.Refunds.Where(r => r.OrderId == o.Id).Sum(r => (decimal?)r.Amount) ?? 0m),
            })
            .ToListAsync(ct);
        return new CounterRefundsDto(
            open.Count,
            open.Where(o => o.PaymentMethod == PaymentMethods.Cash).Sum(o => o.Left),
            open.Where(o => o.PaymentMethod == PaymentMethods.Card).Sum(o => o.Left));
    }

    private void RefundInBackground(Guid screeningId)
    {
        // Not tied to the request, but stopped with the application: the sweeper finishes whatever is left.
        var stopping = lifetime.ApplicationStopping;
        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OrderLifecycle>()
                    .CancelPaidOrdersOfScreeningAsync(screeningId, stopping);
            }
            catch (Exception e) when (
                stopping.IsCancellationRequested && e is OperationCanceledException or ObjectDisposedException)
            {
                logger.LogWarning(
                    e, "Refunding the orders of cancelled screening {ScreeningId} stopped at shutdown; the sweeper finishes it.",
                    screeningId);
            }
            catch (Exception e)
            {
                logger.LogError(
                    e, "Refunding the orders of cancelled screening {ScreeningId} failed; the sweeper retries.", screeningId);
            }
        });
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

    private const string OverlapReason = "overlap";
    private const string OverlapTitle = "Screening overlaps another one.";

    private ObjectResult Overlap(string detail) => Conflict(OverlapReason, OverlapTitle, detail);

    private bool Spanish => RequestLanguage.IsSpanish(Request);

    private DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, _zone);

    private CancelledScreeningDto ToCancelledDto(Screening s, string hallName, CounterRefundsDto counterRefunds)
    {
        var dto = ToDto(s, s.Movie.TitleIn(Spanish), hallName);
        return new CancelledScreeningDto(
            dto.Id, dto.MovieId, dto.MovieTitle, dto.AuditoriumId, dto.HallName, dto.StartsAt, dto.EndsAt, dto.Price, dto.Status,
            dto.IsSpectatorDay, counterRefunds);
    }

    private static UpdatedScreeningDto ToUpdatedDto(Screening s, string movieTitle, string hallName, int notified)
    {
        var dto = ToDto(s, movieTitle, hallName);
        return new UpdatedScreeningDto(
            dto.Id, dto.MovieId, dto.MovieTitle, dto.AuditoriumId, dto.HallName, dto.StartsAt, dto.EndsAt, dto.Price, dto.Status,
            dto.IsSpectatorDay, notified);
    }

    private static ScreeningDto ToDto(Screening s, string movieTitle, string hallName) =>
        new(s.Id, s.MovieId, movieTitle, s.AuditoriumId, hallName, s.StartsAt, s.EndsAt, s.Price, s.Status.ToString());
}
