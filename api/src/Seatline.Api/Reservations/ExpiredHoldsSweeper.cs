using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Payments;

namespace Seatline.Api.Reservations;

/// <summary>
/// Periodically deletes holds whose time ran out. It is housekeeping only: holds already ignore expired
/// rows when someone takes their seat and <c>ConfirmHoldAsync</c> refuses them, so a late or failed sweep
/// never affects correctness. Watchers of the seat map are told which seats it freed. Each tick also closes the payment
/// pages of holds that are no longer live, cancels Paid orders whose email failed or whose screening was cancelled and
/// finishes half-done refunds (see <see cref="OrderLifecycle"/>).
/// </summary>
public sealed class ExpiredHoldsSweeper(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<HoldOptions> options,
    ISeatChangeNotifier notifier,
    IOccupancyNotifier occupancy,
    ILogger<ExpiredHoldsSweeper> logger) : BackgroundService
{
    /// <summary>
    /// Deletes every <c>Held</c> row whose <c>ExpiresAt</c> has passed and returns the seats it freed.
    /// One transaction per screening, so the number of seat locks held at once is bounded by the hall size.
    /// </summary>
    public async Task<IReadOnlyList<(Guid ScreeningId, Guid SeatId)>> SweepOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();

        var expired = await db.SeatReservations.AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Held && r.ExpiresAt <= now)
            .Select(r => new { r.Id, r.ScreeningId, r.SeatId })
            .ToListAsync(ct);

        var freed = new List<(Guid ScreeningId, Guid SeatId)>(expired.Count);
        foreach (var screening in expired.GroupBy(r => r.ScreeningId))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // Block-2 lock order, as when a hold clears someone else's expired rows: seat locks ascending, then the
            // rows. Rows a hold change cleared or replaced since the read above are simply no longer matched.
            var keys = screening.Select(r => AdvisoryLocks.Seat(screening.Key, r.SeatId)).Distinct().Order();
            foreach (var key in keys)
            {
                await AdvisoryLocks.AcquireAsync(db, key, ct);
            }

            var ids = screening.Select(r => r.Id).ToArray();
            var deleted = await db.SeatReservations
                .FromSql($"""
                    DELETE FROM "SeatReservations"
                    WHERE "Id" = ANY({ids}) AND "Status" = {nameof(ReservationStatus.Held)} AND "ExpiresAt" <= {now}
                    RETURNING *
                    """)
                .AsNoTracking()
                .ToListAsync(ct);
            await transaction.CommitAsync(ct);

            freed.AddRange(deleted.Select(r => (r.ScreeningId, r.SeatId)));
        }

        return freed;
    }

    /// <summary>
    /// One sweeper tick: deletes expired holds and tells watchers, then closes the payment pages of holds that are
    /// no longer live, then cancels Paid orders whose screening was cancelled, then those whose email failed, and frees
    /// the seats cancelled orders still hold, then finishes refunds left in Refunding. The order work runs after the hold
    /// transactions have committed (never under a reservation lock). Each step fails on its own: it is logged and
    /// retried next tick.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            var freed = await SweepOnceAsync(ct);
            if (freed.Count > 0)
            {
                logger.LogInformation("Swept {Count} expired seat reservations.", freed.Count);
                await NotifyAsync(freed, ct);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "Sweeping expired holds failed; retrying on the next tick.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var orders = scope.ServiceProvider.GetRequiredService<OrderLifecycle>();
        await orders.ExpirePendingOfExpiredHoldsAsync(ct); // all five log their own failures and never throw
        // A cancelled screening first: its orders are refunded as screening_cancelled with their seats kept, never
        // as email_undeliverable (which would put seats of a cancelled screening back on sale).
        await orders.CancelPaidOrdersOfCancelledScreeningsAsync(ct);
        await orders.CancelUndeliverableAsync(ct);
        await orders.ReleaseCancelledSeatsAsync(ct);
        await orders.ResumeRefundsAsync(ct);
    }

    /// <summary>Tells watchers about the freed seats, one message per screening. Failures are logged, not thrown.</summary>
    private async Task NotifyAsync(IReadOnlyList<(Guid ScreeningId, Guid SeatId)> freed, CancellationToken ct)
    {
        foreach (var screening in freed.GroupBy(r => r.ScreeningId))
        {
            try
            {
                await notifier.NotifyAsync(
                    screening.Key,
                    [.. screening.Select(r => new SeatStateChange(r.SeatId, SeatStates.Available))],
                    ct);
                await occupancy.NotifyAsync(screening.Key, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "Notifying the seats freed in screening {ScreeningId} failed.", screening.Key);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.SweepIntervalSeconds), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    logger.LogError(e, "Sweeper tick failed; retrying on the next tick.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}
