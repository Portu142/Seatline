using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Payments;

/// <summary>
/// Closes payment pages whose seats are no longer held (hold released, replaced, expired, swept or converted by a
/// late payment; screening cancelled), cancels Paid orders whose email failed or whose screening was cancelled,
/// releases the seats of cancelled orders and finishes refunds left half-done.
/// Best effort: no method throws (except on cancellation); every failure is logged and the sweeper retries on its next
/// tick, because a Pending order with no live hold, a Paid order with a Failed email, or a Refunding order, is found
/// again there.
/// </summary>
/// <remarks>
/// This class takes no lock itself. It only reads candidates, asks the gateway to close each page (a network call,
/// so never under an order lock) and hands the state change to <see cref="PaymentEventHandler"/>, which locks the
/// order row and re-checks that it is still Pending. Callers must invoke it only after their reservation change has
/// committed (never while holding a reservation lock): see the lock-order remarks of <see cref="PaymentEventHandler"/>.
/// <para>
/// The sweep skips an order whose hold was sold to that same order (see <see cref="ExpirePendingOfExpiredHoldsAsync"/>).
/// If any path still reaches an order whose Paid decision is in progress (e.g. a screening cancel), it is harmless:
/// a completed provider session answers AlreadyCompleted and is left alone, and otherwise
/// <see cref="PaymentEventHandler.HandleExpiredAsync"/> waits for the decision's order lock and then sees it is no
/// longer Pending. A payment that completes on an order closed here is still honoured or refunded by the Paid event.
/// </para>
/// </remarks>
public sealed class OrderLifecycle(
    AppDbContext db,
    IServiceScopeFactory scopes,
    IPaymentGateway gateway,
    TimeProvider clock,
    ILogger<OrderLifecycle> logger)
{
    /// <summary>Closes the pending order of a hold that was just released or replaced.</summary>
    public async Task ExpirePendingForHoldAsync(Guid holdId, CancellationToken ct) =>
        await ExpireAllAsync(PendingOrders().Where(o => o.HoldId == holdId), ct);

    /// <summary>
    /// Closes one pending order that checkout is replacing (its customer changed the selection): Expired first, under
    /// the order row lock in a transaction of its own (<see cref="PaymentEventHandler.HandleExpiredAsync"/>), which
    /// releases its coupon use; then, after that commit, its payment page is expired. A payment that still lands on
    /// that page follows the late-payment rules (sold if it wins the hold, otherwise refunded as a duplicate).
    /// </summary>
    /// <remarks>
    /// Unlike the sweeps, the order is closed before its page: checkout must be able to rely on the order no longer
    /// being Pending once this returns. Call it with no lock held (checkout calls it before its locked transaction).
    /// A failure to close the order propagates (checkout fails and nothing new is created); a failure to expire the
    /// page is only logged.
    /// </remarks>
    public async Task ExpirePendingOrderAsync(Guid orderId, CancellationToken ct)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().HandleExpiredAsync(orderId, ct);
        }

        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.Status, o.ProviderSessionId })
            .FirstOrDefaultAsync(ct);
        if (order is not { Status: OrderStatus.Expired, ProviderSessionId: { } sessionId })
        {
            // No page yet (the checkout creating it closes it itself), or the order was decided Paid meanwhile.
            return;
        }

        try
        {
            if (await gateway.ExpireAsync(sessionId, ct) == ExpireOutcome.AlreadyCompleted)
            {
                logger.LogInformation(
                    "Payment page of replaced order {OrderId} already completed; its Paid event decides it.", orderId);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "Expiring the payment page of replaced order {OrderId} failed.", orderId);
        }
    }

    /// <summary>Closes every pending order of a screening that was just cancelled.</summary>
    public async Task ExpirePendingForScreeningAsync(Guid screeningId, CancellationToken ct) =>
        await ExpireAllAsync(PendingOrders().Where(o => o.ScreeningId == screeningId), ct);

    /// <summary>
    /// Closes every pending order whose hold has no live Held row left: expired, swept, released, replaced, or
    /// converted by a late payment of the same customer (<see cref="SeatReservationService.SellDirectAsync"/>).
    /// A hold with Sold rows is skipped unless another order of it is Paid: those rows are this order's own sale
    /// (its Paid decision is in progress, or died before marking the order), which the Paid event settles.
    /// </summary>
    public async Task ExpirePendingOfExpiredHoldsAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await ExpireAllAsync(
            PendingOrders().Where(o =>
                !db.SeatReservations.Any(r =>
                    r.HoldId == o.HoldId && r.Status == ReservationStatus.Held && r.ExpiresAt > now)
                && (!db.SeatReservations.Any(r => r.HoldId == o.HoldId && r.Status == ReservationStatus.Sold)
                    || db.Orders.Any(p => p.HoldId == o.HoldId && p.Id != o.Id && p.Status == OrderStatus.Paid))),
            ct);
    }

    /// <summary>
    /// Completes every Pending refund record, oldest first, one scope each; then closes every Refunding order left with
    /// no Pending record (<see cref="PaymentEventHandler.CloseRefundedOrderAsync"/>, which logs an error for one that
    /// cannot be closed), so none stays Refunding unseen. Failures are logged and skipped.
    /// </summary>
    /// <remarks>
    /// Resuming must stay single-instance: at Stripe, listing the payment's refunds and then creating one is not
    /// atomic, and past the 24 h idempotency-key window two sweepers racing on one record could both create it. The
    /// sweeper is the only path that resumes a cancel's refund (a redelivered Paid webhook completes only the
    /// payment-time record), so running one instance keeps each such record to a single caller.
    /// </remarks>
    public async Task ResumeRefundsAsync(CancellationToken ct)
    {
        List<Guid> refundIds;
        try
        {
            refundIds = await db.Refunds.AsNoTracking()
                .Where(r => r.Status == RefundStatus.Pending)
                .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                .Select(r => r.Id)
                .ToListAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "Finding the refunds to resume failed; retrying on the next sweep.");
            return;
        }

        foreach (var refundId in refundIds)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().CompleteRefundAsync(refundId, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(e, "Resuming refund {RefundId} failed; retrying on the next sweep.", refundId);
            }
        }

        await CloseRefundingWithoutPendingAsync(ct);
    }

    /// <summary>
    /// Closes every Refunding order with no Pending refund record (none should exist: the last record's completion
    /// closes its order). The handler re-checks under the order row lock.
    /// </summary>
    private async Task CloseRefundingWithoutPendingAsync(CancellationToken ct)
    {
        List<Guid> orderIds;
        try
        {
            orderIds = await db.Orders.AsNoTracking()
                .Where(o => o.Status == OrderStatus.Refunding
                    && !db.Refunds.Any(r => r.OrderId == o.Id && r.Status == RefundStatus.Pending))
                .OrderBy(o => o.CreatedAt)
                .Select(o => o.Id)
                .ToListAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "Finding the refunding orders to close failed; retrying on the next sweep.");
            return;
        }

        foreach (var orderId in orderIds)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .CloseRefundedOrderAsync(orderId, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(e, "Closing refunding order {OrderId} failed; retrying on the next sweep.", orderId);
            }
        }
    }

    /// <summary>
    /// Cancels and refunds every Paid order whose confirmation email ended Failed ("no email, no charge"). The sender
    /// reports each one as it gives up, but if that report failed nothing else would ever repeat it; this makes the
    /// refund happen eventually. The handler locks the order and re-checks that it is still Paid.
    /// An order with a ticket already used at the door is skipped: the handler would only back off again (it logged
    /// that once when the email failed).
    /// </summary>
    public async Task CancelUndeliverableAsync(CancellationToken ct)
    {
        List<Guid> orderIds;
        try
        {
            // Counter orders are never selected: the sale stands whatever happens to the email.
            orderIds = await db.Orders.AsNoTracking()
                .Where(o => o.Status == OrderStatus.Paid && o.Provider != PaymentProviders.Counter
                    && db.OutgoingEmails.Any(e => e.OrderId == o.Id && e.Kind == OutgoingEmailKind.Confirmation
                        && e.Status == OutgoingEmailStatus.Failed)
                    && !db.Tickets.Any(t => t.OrderId == o.Id && t.Status == TicketStatus.Used))
                .OrderBy(o => o.CreatedAt)
                .Select(o => o.Id)
                .ToListAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "Finding the orders whose email failed did not work; retrying on the next sweep.");
            return;
        }

        foreach (var orderId in orderIds)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .HandleEmailUndeliverableAsync(orderId, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(
                    e, "Cancelling order {OrderId} (email undeliverable) failed; retrying on the next sweep.", orderId);
            }
        }
    }

    /// <summary>
    /// Cancels and refunds every Paid order of a cancelled screening (reason
    /// <see cref="RefundReasons.ScreeningCancelled"/>), oldest first, one at a time, each on its own scope: the box
    /// office's cancel starts this after its commit, not tied to the request. A failure is logged and skipped (the
    /// next order still runs); <see cref="CancelPaidOrdersOfCancelledScreeningsAsync"/> retries it on the next sweep.
    /// </summary>
    /// <remarks>
    /// Call only after the screening's Cancelled status has committed:
    /// <see cref="PaymentEventHandler.CancelForScreeningAsync"/> re-reads it and does nothing for a screening that is not Cancelled. No lock is held across orders.
    /// </remarks>
    public async Task CancelPaidOrdersOfScreeningAsync(Guid screeningId, CancellationToken ct) =>
        await CancelForScreeningAsync(
            db.Orders.AsNoTracking().Where(o => o.ScreeningId == screeningId && o.Status == OrderStatus.Paid), ct);

    /// <summary>
    /// Sweeper backstop of <see cref="CancelPaidOrdersOfScreeningAsync"/>: cancels and refunds every Paid order of
    /// every Cancelled screening, which a crash or a failure left behind after the cancel committed. Racing the
    /// cancel's own run is harmless: the handler locks each order and only the call that moves it out of Paid refunds.
    /// </summary>
    public async Task CancelPaidOrdersOfCancelledScreeningsAsync(CancellationToken ct) =>
        await CancelForScreeningAsync(
            db.Orders.AsNoTracking().Where(o => o.Status == OrderStatus.Paid
                && db.Screenings.Any(s => s.Id == o.ScreeningId && s.Status == ScreeningStatus.Cancelled)),
            ct);

    /// <summary>
    /// Releases the seats of refund records of "no email, no charge", a customer cancel or a box office cancel that
    /// are still sold: the release right after the cancel failed or the process died before it. Picks each record
    /// with a Cancelled ticket whose seat still has a Sold row in the order's hold and no live ticket (a sibling order
    /// of the hold may have adopted it), on a screening that has not started (after that the seats stay sold for good,
    /// so they are not looked at again); one release per record. Records of a cancelled screening keep their seats
    /// sold and are not looked at.
    /// </summary>
    public async Task ReleaseCancelledSeatsAsync(CancellationToken ct)
    {
        List<Guid> refundIds;
        try
        {
            var now = clock.GetUtcNow();
            refundIds = await db.Refunds.AsNoTracking()
                .Where(r => (r.Reason == RefundReasons.EmailUndeliverable
                        || r.Reason == RefundReasons.CustomerCancelled
                        || r.Reason == RefundReasons.BoxOfficeCancelled)
                    && db.Orders.Any(o => o.Id == r.OrderId
                        && db.Screenings.Any(s => s.Id == o.ScreeningId && s.StartsAt > now)
                        && db.Tickets.Any(t => t.RefundId == r.Id && t.Status == TicketStatus.Cancelled
                            && db.SeatReservations.Any(sr => sr.HoldId == o.HoldId && sr.ScreeningId == t.ScreeningId
                                && sr.SeatId == t.SeatId && sr.Status == ReservationStatus.Sold)
                            && !db.Tickets.Any(live => live.ScreeningId == t.ScreeningId && live.SeatId == t.SeatId
                                && live.Status != TicketStatus.Cancelled))))
                .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                .Select(r => r.Id)
                .ToListAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(
                e, "Finding the seats of cancelled tickets to release did not work; retrying on the next sweep.");
            return;
        }

        foreach (var refundId in refundIds)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .ReleaseRefundSeatsAsync(refundId, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(
                    e, "Releasing the seats of refund {RefundId} failed; retrying on the next sweep.", refundId);
            }
        }
    }

    private async Task CancelForScreeningAsync(IQueryable<Order> candidates, CancellationToken ct)
    {
        List<Guid> orderIds;
        try
        {
            orderIds = await candidates.OrderBy(o => o.CreatedAt).Select(o => o.Id).ToListAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "Finding the paid orders of cancelled screenings failed; retrying on the next sweep.");
            return;
        }

        foreach (var orderId in orderIds)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .CancelForScreeningAsync(orderId, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(
                    e, "Cancelling order {OrderId} (screening cancelled) failed; retrying on the next sweep.", orderId);
            }
        }
    }

    private IQueryable<Order> PendingOrders() =>
        db.Orders.AsNoTracking().Where(o => o.Status == OrderStatus.Pending);

    private async Task ExpireAllAsync(IQueryable<Order> candidates, CancellationToken ct)
    {
        List<(Guid Id, string? ProviderSessionId)> orders;
        try
        {
            orders = [.. (await candidates
                    .OrderBy(o => o.CreatedAt)
                    .Select(o => new { o.Id, o.ProviderSessionId })
                    .ToListAsync(ct))
                .Select(o => (o.Id, o.ProviderSessionId))];
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "Finding the payment pages to close failed; retrying on the next sweep.");
            return;
        }

        foreach (var order in orders)
        {
            try
            {
                await ExpireOneAsync(order.Id, order.ProviderSessionId, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(e, "Closing the payment page of order {OrderId} failed; retrying on the next sweep.", order.Id);
            }
        }
    }

    private async Task ExpireOneAsync(Guid orderId, string? sessionId, CancellationToken ct)
    {
        // No session yet: checkout is still creating the page (or died doing so). Marking the order Expired is enough:
        // checkout only stores a page on a Pending order and closes the page itself otherwise.
        if (sessionId is not null
            && await gateway.ExpireAsync(sessionId, ct) == ExpireOutcome.AlreadyCompleted)
        {
            // The customer paid: the Paid event is on its way and decides the order.
            logger.LogInformation(
                "Payment page of order {OrderId} already completed; leaving the order to its Paid event.", orderId);
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>().HandleExpiredAsync(orderId, ct);
    }
}
