using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Payments;

/// <summary>
/// The single place where an order changes state after the payment provider reports on it (Stripe webhook or the
/// simulated endpoints). Every transition runs in a transaction that holds the order row FOR UPDATE, and a transition
/// from a final state is a no-op, so repeated or concurrent deliveries of an event are harmless. No network call is
/// made while the order row is locked.
/// </summary>
/// <remarks>
/// <para>
/// Lock order of a Paid decision (the same on every path):
///   1. the order row, FOR UPDATE (this handler's connection);
///   2. the hold-payment advisory lock of the order's hold (same connection), which serializes the decisions of all
///      orders of one hold;
///   3. on a second connection, through <see cref="SeatReservationService"/>, the block-2 reservation locks:
///      (user, screening) lock, seat locks ascending, the screening row FOR SHARE, then the rows.
/// The reservation work runs on its own connection (its own scope and DbContext) and commits on its own, while 1-2
/// stay held. PostgreSQL cannot see that wait, so nothing may ever take an order row lock while holding a reservation
/// lock: paths that change holds and then close orders (release, replace, sweep, cancel) must commit the hold change
/// first and lock the order afterwards, never inside the same transaction.
/// </para>
/// <para>
/// Because the sale commits before the order does, a crash in between leaves sold seats on a Pending or Expired order.
/// The next delivery repairs it: <see cref="SeatReservationService.ConfirmHoldAsync"/> then reports AlreadySold, which
/// counts as this order's own sale unless another order of the same hold is already Paid.
/// </para>
/// <para>
/// Refunds are two-phase: commit Refunding with the reason, call the gateway with the idempotency key
/// <c>refund-{orderId}</c> outside the lock, then commit Refunded. A failure in between leaves Refunding, which the
/// next Paid delivery or <see cref="ResumeRefundAsync"/> completes; the key makes the repeat safe.
/// </para>
/// <para>
/// The one transition out of Paid is <see cref="HandleEmailUndeliverableAsync"/> ("no email, no charge"). It commits
/// tickets Cancelled + Refunding under the order row and hold-payment locks first; only then, without the order row
/// lock, <see cref="ReleaseUndeliverableSeatsAsync"/> re-takes the hold-payment lock and releases the seats through
/// <see cref="SeatReservationService.ReleaseSoldSeatsAsync"/> (reservation locks inside it); then the two-phase refund.
/// A seat is therefore never back on sale while a live ticket for it exists.
/// </para>
/// </remarks>
public sealed class PaymentEventHandler(
    AppDbContext db,
    IServiceScopeFactory scopes,
    IPaymentGateway gateway,
    TimeProvider clock,
    TicketDocuments documents,
    TicketEmailComposer emailComposer,
    IOptions<EmailOptions> emailOptions,
    IOccupancyNotifier occupancy,
    CouponRules couponRules,
    ILogger<PaymentEventHandler> logger) : IEmailUndeliverableHandler
{
    public static string RefundKey(Guid orderId) => $"refund-{orderId}";

    /// <summary>
    /// The provider took the money for this order. Sells its seats if they can still be had, otherwise refunds it.
    /// Returns the order's status afterwards; an unknown order answers <see cref="OrderStatus.Expired"/> and changes
    /// nothing (the caller still acknowledges the event). <see cref="OrderStatus.Refunding"/> means the refund call
    /// failed and must be retried (a later delivery or <see cref="ResumeRefundAsync"/> does it).
    /// </summary>
    public async Task<OrderStatus> HandlePaidAsync(Guid orderId, string paymentId, CancellationToken ct)
    {
        var status = await DecidePaidAsync(orderId, paymentId, ct);
        return status == OrderStatus.Refunding ? await CompleteRefundAsync(orderId, ct) : status;
    }

    /// <summary>The payment page closed without a payment: Pending becomes Expired. The hold is left alone.</summary>
    public async Task HandleExpiredAsync(Guid orderId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var order = await LockOrderAsync(orderId, ct);
        if (order is null)
        {
            logger.LogWarning("Expired event for unknown order {OrderId}; ignored.", orderId);
            return;
        }

        if (order.Status == OrderStatus.Pending)
        {
            order.Status = OrderStatus.Expired;
            order.ClosedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Order {OrderId} expired.", orderId);
        }

        await transaction.CommitAsync(ct);
    }

    /// <summary>Completes the refund of a <see cref="OrderStatus.Refunding"/> order; any other order is left as is.</summary>
    public async Task ResumeRefundAsync(Guid orderId, CancellationToken ct) => await CompleteRefundAsync(orderId, ct);

    /// <summary>
    /// "No email, no charge": the order's confirmation email could not be delivered, so a Paid order is cancelled and
    /// refunded. Its tickets become Cancelled and the order Refunding (reason
    /// <see cref="RefundReasons.EmailUndeliverable"/>) in one committed step; then its seats go back on sale unless the
    /// screening has started (<see cref="ReleaseUndeliverableSeatsAsync"/>); then the usual two-phase refund completes
    /// it. Any other order is left as is, so repeated or concurrent reports are harmless: only the call that moves the
    /// order out of Paid releases seats and calls the gateway. Whatever it cannot finish (release, refund) the sweeper
    /// finishes. An order with a ticket already used at the door is left Paid (an error is logged for staff).
    /// </summary>
    public async Task HandleEmailUndeliverableAsync(Guid orderId, CancellationToken ct)
    {
        if (!await CancelUndeliverableAsync(orderId, ct))
        {
            return;
        }

        try
        {
            await ReleaseUndeliverableSeatsAsync(orderId, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The order is already cancelled, so the money must not wait for the seats: refund now and let the
            // sweeper release the seats (OrderLifecycle.ReleaseUndeliverableSeatsAsync).
            logger.LogError(e, "Releasing the seats of cancelled order {OrderId} failed; the sweeper retries it.", orderId);
        }

        await CompleteRefundAsync(orderId, ct);
    }

    /// <summary>
    /// Puts the seats of an order cancelled by "no email, no charge" back on sale, unless the screening has started or
    /// another order of the same hold is Paid (it adopted the still-sold seats: releasing them would sell them twice).
    /// Idempotent by hold; called right after the cancellation and by the sweeper until no sold seat of the hold is left.
    /// </summary>
    /// <remarks>
    /// Holds no order row lock. It re-takes the hold-payment lock (lock order step 2, transaction-scoped) so no Paid
    /// decision of a sibling order runs meanwhile, and the reservation locks are taken inside
    /// <see cref="SeatReservationService.ReleaseSoldSeatsAsync"/> on a connection of its own (step 3).
    /// </remarks>
    public async Task ReleaseUndeliverableSeatsAsync(Guid orderId, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.HoldId, o.ScreeningId, o.Status, o.RefundReason })
            .FirstOrDefaultAsync(ct);
        if (order is null
            || order.RefundReason != RefundReasons.EmailUndeliverable
            || order.Status is not (OrderStatus.Refunding or OrderStatus.Refunded))
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldPayment(order.HoldId), ct);

        // Read under the lock: a sibling's Paid decision has either committed (and is seen here) or not started.
        if (await db.Orders.AnyAsync(o => o.HoldId == order.HoldId && o.Status == OrderStatus.Paid, ct))
        {
            await transaction.CommitAsync(ct);
            logger.LogInformation(
                "Seats of cancelled order {OrderId} stay sold: another order of its hold is Paid.", orderId);
            return;
        }

        bool released;
        await using (var scope = scopes.CreateAsyncScope())
        {
            released = await scope.ServiceProvider.GetRequiredService<SeatReservationService>()
                .ReleaseSoldSeatsAsync(order.ScreeningId, order.HoldId, ct);
        }

        await transaction.CommitAsync(ct);
        if (released)
        {
            logger.LogInformation("Seats of cancelled order {OrderId} are back on sale.", orderId);
        }
    }

    /// <summary>
    /// Step 1 of the "no email, no charge" refund, under the order lock: tickets Cancelled and the order Refunding,
    /// committed together before any seat is released, so a seat is never on sale while a live ticket exists for it.
    /// True when the order was Paid and none of its tickets had been used at the door (then nothing changes: the
    /// customer was let in, so the order is neither cancelled nor refunded).
    /// </summary>
    private async Task<bool> CancelUndeliverableAsync(Guid orderId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Lock order step 1.
        var order = await LockOrderAsync(orderId, ct);
        if (order is null)
        {
            logger.LogWarning("Undeliverable email reported for unknown order {OrderId}; ignored.", orderId);
            return false;
        }

        if (order.Status != OrderStatus.Paid)
        {
            // Already cancelled by an earlier report, or never sold: nothing to do.
            await transaction.CommitAsync(ct);
            return false;
        }

        // Lock order step 2: a Paid decision of another order of this hold waits until this one has committed, so it
        // reads this order either as Paid (and refunds itself as a duplicate) or as Refunding (and keeps the seats).
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldPayment(order.HoldId), ct);

        // Only Valid tickets: a ticket a scan has marked Used is left alone, and a scan that comes after this update
        // waits for this transaction and then finds the ticket Cancelled. The scan takes no order lock, so "is any
        // ticket Used?" is asked after the update (which waited for any scan of these rows), never before it.
        await db.Tickets
            .Where(t => t.OrderId == orderId && t.Status == TicketStatus.Valid)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Cancelled), ct);
        if (await db.Tickets.AnyAsync(t => t.OrderId == orderId && t.Status == TicketStatus.Used, ct))
        {
            // The customer was let in: no cancel, no refund. The order stays Paid and its email row stays Failed.
            await transaction.RollbackAsync(ct);
            logger.LogError(
                "The tickets of order {OrderId} could not be emailed, but a ticket was already used at the door; "
                + "the order is not cancelled or refunded. Staff should contact the customer.",
                orderId);
            return false;
        }

        order.Status = OrderStatus.Refunding;
        order.RefundReason = RefundReasons.EmailUndeliverable;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogWarning(
            "The tickets of order {OrderId} could not be emailed; tickets cancelled, refunding.", orderId);
        await NotifyOccupancyAsync(order.ScreeningId); // its tickets no longer count as sold
        return true;
    }

    /// <summary>The locked decision of a Paid event (the spec's "Payment events → Paid").</summary>
    private async Task<OrderStatus> DecidePaidAsync(Guid orderId, string paymentId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Lock order step 1.
        var order = await LockOrderAsync(orderId, ct);
        if (order is null)
        {
            logger.LogWarning("Paid event (payment {PaymentId}) for unknown order {OrderId}; ignored.", paymentId, orderId);
            return OrderStatus.Expired;
        }

        if (order.Status is OrderStatus.Paid or OrderStatus.Refunded or OrderStatus.Refunding)
        {
            // A repeat. Refunding is returned so the caller resumes the refund (outside this lock).
            await transaction.CommitAsync(ct);
            return order.Status;
        }

        // Pending or Expired: a payment that completed while the page was being closed is still honoured or refunded.
        var late = order.Status == OrderStatus.Expired;
        // Lock order step 2: decisions of every order of this hold queue here, so "is another order of this hold
        // Paid?" below cannot race a sibling that sold the hold but has not committed Paid yet.
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldPayment(order.HoldId), ct);
        // Tracked, so the locked order's Seats are filled in: they are sold below and become its tickets.
        await db.OrderSeats.Where(s => s.OrderId == orderId).LoadAsync(ct);
        var seatIds = order.Seats.Select(s => s.SeatId).ToList();

        // Lock order step 3, on a connection of its own (see remarks).
        // From the sale onwards the caller's token is no longer honoured: once the child connection has committed the
        // sale, a client disconnect must not leave the order Pending with its seats Sold (nothing would repair that
        // with the simulated gateway, and the sweeper skips holds with Sold rows).
        var uncancellable = CancellationToken.None;
        string? refundReason;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var reservations = scope.ServiceProvider.GetRequiredService<SeatReservationService>();
            var confirmed = await reservations.ConfirmHoldAsync(order.HoldId, uncancellable);
            refundReason = confirmed switch
            {
                ConfirmOutcome.Sold => null,
                ConfirmOutcome.AlreadySold => await AnotherPaidOrderOfHoldAsync(order, uncancellable)
                    ? RefundReasons.DuplicatePayment
                    : null, // our own sale, committed by an earlier delivery that died before marking the order
                _ => await reservations.SellDirectAsync(
                        order.ScreeningId, order.UserId, order.HoldId, seatIds, uncancellable) switch
                {
                    DirectSaleOutcome.Sold => null,
                    DirectSaleOutcome.SeatsTaken => RefundReasons.SeatsTaken,
                    DirectSaleOutcome.ScreeningCancelled => RefundReasons.ScreeningCancelled,
                    DirectSaleOutcome.ScreeningStarted => RefundReasons.ScreeningStarted,
                    var other => throw new InvalidOperationException($"Unexpected direct sale outcome {other}."),
                },
            };
        }

        order.ProviderPaymentId = paymentId;
        if (refundReason is null)
        {
            var now = clock.GetUtcNow();
            order.Status = OrderStatus.Paid;
            order.PaidAt = now;

            // Saved with Paid in the same transaction: a Paid order always has its tickets, and a repeated delivery
            // (which finds the order Paid above) never issues more.
            var tickets = Ticket.IssueFor(order, now);
            db.Tickets.AddRange(tickets);

            // The confirmation email's outbox row goes in the same transaction. Rendering is pure CPU (no network call
            // under the order lock) and never throws: a failure stores the row without a body for the sender to retry.
            var document = await documents.ForIssuedAsync(order, tickets, uncancellable);
            db.OutgoingEmails.Add(emailComposer.Compose(document, emailOptions.Value.Enabled, now));
        }
        else
        {
            order.Status = OrderStatus.Refunding;
            order.RefundReason = refundReason;
        }

        await db.SaveChangesAsync(uncancellable);
        await transaction.CommitAsync(uncancellable);

        if (refundReason is null)
        {
            logger.LogInformation("Order {OrderId} paid (payment {PaymentId}).", orderId, paymentId);
            if (late && order.CouponId is { } couponId)
            {
                await LogCouponPastLimitsAsync(order, couponId);
            }

            await NotifyOccupancyAsync(order.ScreeningId); // its tickets now count as sold
        }
        else
        {
            logger.LogWarning(
                "Order {OrderId} was paid (payment {PaymentId}) but its seats cannot be sold ({Reason}); refunding.",
                orderId, paymentId, refundReason);
        }

        return order.Status;
    }

    /// <summary>Steps 2-3 of a refund: the gateway call outside any lock, then Refunded under the order lock.</summary>
    private async Task<OrderStatus> CompleteRefundAsync(Guid orderId, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.Status, o.ProviderPaymentId })
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            return OrderStatus.Expired;
        }

        if (order.Status != OrderStatus.Refunding)
        {
            return order.Status;
        }

        if (order.ProviderPaymentId is null)
        {
            logger.LogError("Order {OrderId} is Refunding without a payment id; cannot refund.", orderId);
            return OrderStatus.Refunding;
        }

        try
        {
            await gateway.RefundAsync(order.ProviderPaymentId, RefundKey(orderId), ct);
        }
        catch (TransientPaymentException e)
        {
            logger.LogWarning(e, "Refunding order {OrderId} must wait; it stays Refunding and will be retried.", orderId);
            return OrderStatus.Refunding;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Refunding order {OrderId} failed; it stays Refunding and will be retried.", orderId);
            return OrderStatus.Refunding;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await LockOrderAsync(orderId, ct);
        if (locked is null)
        {
            return OrderStatus.Expired;
        }

        if (locked.Status == OrderStatus.Refunding)
        {
            locked.Status = OrderStatus.Refunded;
            locked.ClosedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Order {OrderId} refunded ({Reason}).", orderId, locked.RefundReason);
        }

        await transaction.CommitAsync(ct);
        return locked.Status;
    }

    /// <summary>
    /// Tells staff the screening's counts changed. Called only after the commit (no lock is held: a notification is
    /// not a lock and never waits on one); never fails the caller and is not cancelled with the request, since the
    /// change already happened and a watcher that misses it catches up on its next fetch.
    /// </summary>
    private async Task NotifyOccupancyAsync(Guid screeningId)
    {
        try
        {
            await occupancy.NotifyAsync(screeningId, CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Notifying the occupancy of screening {ScreeningId} failed.", screeningId);
        }
    }

    /// <summary>
    /// A late payment keeps its coupon even past the coupon's limits (the customer paid the price shown); it is only
    /// logged. Runs after the decision has committed, so it holds no lock (the coupon lock is never taken while an
    /// order row is locked) and a failure here only logs: it can never undo or abort the sale. The answer is the same
    /// as before the commit, since the order's own hold is left out of the count.
    /// </summary>
    private async Task LogCouponPastLimitsAsync(Order order, Guid couponId)
    {
        try
        {
            if (await CouponPastLimitsAsync(order, couponId, CancellationToken.None) is { } code)
            {
                logger.LogWarning(
                    "Coupon {Code} used past its limits by late payment of order {OrderId}", code, order.Id);
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Checking the coupon limits after the late payment of order {OrderId} failed.", order.Id);
        }
    }

    /// <summary>
    /// The coupon's code when this order, becoming Paid again, takes it past its limits: more active uses than
    /// <see cref="Coupon.MaxUses"/>, or a second use by the customer. Orders of the same hold are left out, as at
    /// checkout (<see cref="CouponRules.CheckAsync"/>); null when within the limits.
    /// </summary>
    private async Task<string?> CouponPastLimitsAsync(Order order, Guid couponId, CancellationToken ct)
    {
        var coupon = await db.Coupons.AsNoTracking()
            .Where(c => c.Id == couponId)
            .Select(c => new { c.Code, c.MaxUses })
            .SingleAsync(ct);
        var others = couponRules.ActiveUses(couponId).Where(o => o.HoldId != order.HoldId);
        var past = await others.CountAsync(ct) + 1 > coupon.MaxUses
            || await others.AnyAsync(o => o.UserId == order.UserId, ct);
        return past ? coupon.Code : null;
    }

    private async Task<bool> AnotherPaidOrderOfHoldAsync(Order order, CancellationToken ct) =>
        await db.Orders.AnyAsync(
            o => o.HoldId == order.HoldId && o.Id != order.Id && o.Status == OrderStatus.Paid, ct);

    /// <summary>Reads the order row FOR UPDATE (tracked). Must run inside a transaction.</summary>
    private async Task<Order?> LockOrderAsync(Guid orderId, CancellationToken ct) =>
        (await db.Orders
            .FromSql($"""SELECT * FROM "Orders" WHERE "Id" = {orderId} FOR UPDATE""")
            .ToListAsync(ct))
        .SingleOrDefault();
}
