using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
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
/// Refunds are two-phase and run through a <see cref="Refund"/> record: commit Refunding together with a Pending record
/// (its amount and idempotency key stored), call the gateway with that stored amount and key outside the lock, then
/// commit the record Refunded and, when no record of the order is Pending any more, the order Refunded. A failure in
/// between leaves the record Pending, which the next Paid delivery (a payment-time record only) or <see cref="ResumeRefundAsync"/> completes; the
/// stored key makes the repeat safe.
/// </para>
/// <para>
/// Every transition out of Paid goes through one locked step, <see cref="CancelPaidAsync"/>: "no email, no charge"
/// (<see cref="HandleEmailUndeliverableAsync"/>), the customer's cancel (<see cref="CancelByCustomerAsync(Guid, Guid, IReadOnlyCollection{Guid}, CancellationToken)"/>) and the
/// box office's screening cancel (<see cref="CancelForScreeningAsync"/>); a cancel may take only some tickets, and the
/// order stays Paid while any ticket is outside a refund record. It commits the selected tickets Cancelled with their
/// refund record (and Refunding when no ticket is left outside a record, the confirmation withdrawn and the
/// cancellation email queued) under the order row and hold-payment locks first; only then, without the order row lock,
/// <see cref="ReleaseRefundSeatsAsync"/> re-takes the hold-payment lock and releases that record's seats through
/// <see cref="SeatReservationService.ReleaseSoldSeatsAsync"/> (reservation locks inside it; not for a cancelled
/// screening, whose seats stay sold); then the two-phase refund. A seat is therefore never back on sale while a live
/// ticket for it exists.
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
    IOptions<CancellationOptions> cancellationOptions,
    ILogger<PaymentEventHandler> logger) : IEmailUndeliverableHandler
{
    /// <summary>
    /// Internal answer of <see cref="CancelPaidAsync"/> for a screening cancel of an order whose screening is not
    /// Cancelled (never refunded with that reason; the seats would stay sold).
    /// </summary>
    private const string ScreeningNotCancelled = "screening_not_cancelled";

    /// <summary>What <see cref="CancelPaidAsync"/> decided: a refusal, or the Pending record to complete.</summary>
    private readonly record struct CancelResult(string? Refusal, Guid RefundId);

    private static CancelResult Refused(string refusal) => new(refusal, Guid.Empty);

    /// <summary>
    /// The provider took the money for this order. Sells its seats if they can still be had, otherwise refunds it.
    /// Returns the order's status afterwards; an unknown order answers <see cref="OrderStatus.Expired"/> and changes
    /// nothing (the caller still acknowledges the event). <see cref="OrderStatus.Refunding"/> means the refund call
    /// failed and must be retried (a later delivery or <see cref="ResumeRefundAsync"/> does it).
    /// </summary>
    public async Task<OrderStatus> HandlePaidAsync(Guid orderId, string paymentId, CancellationToken ct)
    {
        var status = await DecidePaidAsync(orderId, paymentId, ct);
        // A redelivery may only finish the payment-time record (no ticket points at it); a cancel's record past
        // Stripe's 24 h key window is the sweeper's alone, so the two cannot race on it.
        return status == OrderStatus.Refunding ? await CompletePendingAsync(orderId, paymentTimeOnly: true, ct) : status;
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

    /// <summary>Completes every Pending refund record of the order, oldest first; an order without one is left as is.</summary>
    public async Task ResumeRefundAsync(Guid orderId, CancellationToken ct) =>
        await CompletePendingAsync(orderId, paymentTimeOnly: false, ct);

    /// <summary>
    /// "No email, no charge": the order's confirmation email could not be delivered, so a Paid order is cancelled and
    /// refunded. Its tickets become Cancelled and the order Refunding (reason
    /// <see cref="RefundReasons.EmailUndeliverable"/>) in one committed step; then its seats go back on sale unless the
    /// screening has started (<see cref="ReleaseCancelledSeatsAsync"/>); then the usual two-phase refund completes
    /// it. Any other order is left as is, so repeated or concurrent reports are harmless: only the call that moves the
    /// order out of Paid releases seats and calls the gateway. Whatever it cannot finish (release, refund) the sweeper
    /// finishes. An order with a ticket already used at the door is left Paid (an error is logged for staff).
    /// </summary>
    public async Task HandleEmailUndeliverableAsync(Guid orderId, CancellationToken ct)
    {
        // A counter customer was served and paid at the desk; an email that bounces never cancels that sale.
        if (await db.Orders.AsNoTracking().AnyAsync(o => o.Id == orderId && o.Provider == PaymentProviders.Counter, ct))
        {
            logger.LogInformation(
                "The ticket email of counter order {OrderId} could not be delivered; the sale stands.", orderId);
            return;
        }

        var cancel = await CancelPaidAsync(
            orderId, RefundReasons.EmailUndeliverable, ownerId: null, ticketIds: null, actor: null, ct);
        if (cancel.Refusal is not null)
        {
            return;
        }

        await ReleaseAfterCancelAsync(cancel.RefundId, ct);
        await CompleteRefundAsync(cancel.RefundId, ct);
    }

    /// <summary>Box office cancel of every remaining Valid ticket (see the overload with tickets).</summary>
    public Task<string?> CancelByBoxOfficeAsync(Guid orderId, ActivityActor actor, CancellationToken ct) =>
        CancelByBoxOfficeAsync(orderId, ticketIds: null, actor, ct);

    /// <summary>
    /// The box office cancels tickets of any customer's Paid order (reason
    /// <see cref="RefundReasons.BoxOfficeCancelled"/>), until the screening starts (no cancellation window). Same
    /// selection, locked step, release and two-phase refund as the customer's cancel, without an ownership check. Null
    /// when this call cancelled the tickets; otherwise a <see cref="CancelRefusals"/> value
    /// (<see cref="CancelRefusals.NotFound"/> for an unknown order) and nothing changed.
    /// </summary>
    public async Task<string?> CancelByBoxOfficeAsync(
        Guid orderId, IReadOnlyCollection<Guid>? ticketIds, ActivityActor actor, CancellationToken ct)
    {
        var cancel = await CancelPaidAsync(
            orderId, RefundReasons.BoxOfficeCancelled, ownerId: null, ticketIds, actor, ct);
        if (cancel.Refusal is not null)
        {
            return cancel.Refusal;
        }

        await ReleaseAfterCancelAsync(cancel.RefundId, ct);
        await CompleteRefundAsync(cancel.RefundId, ct);
        return null;
    }

    /// <summary>Customer cancel of every remaining Valid ticket of the order (see the overload with tickets).</summary>
    public Task<string?> CancelByCustomerAsync(Guid orderId, Guid userId, CancellationToken ct) =>
        CancelByCustomerAsync(orderId, userId, ticketIds: null, ct);

    /// <summary>
    /// The customer cancels tickets of their own Paid order (reason <see cref="RefundReasons.CustomerCancelled"/>):
    /// <paramref name="ticketIds"/> (duplicates count once), or every remaining Valid ticket when null or empty. The
    /// tickets Cancelled and linked to a Pending refund record, the cancellation email queued and, when no ticket is
    /// left outside a refund record, the order Refunding, in one committed step; then those seats go back on sale;
    /// then the two-phase refund of the record. Null when this call cancelled the tickets (the refund was attempted;
    /// if the gateway failed the sweeper retries it); otherwise a <see cref="CancelRefusals"/> value and nothing
    /// changed. Someone else's order answers <see cref="CancelRefusals.NotFound"/>, like an unknown one. Repeated or
    /// concurrent cancels serialize on the order row: a later one finds the tickets Cancelled
    /// (<see cref="CancelRefusals.AlreadyCancelled"/>) or the order closed (<see cref="CancelRefusals.NotPaid"/>).
    /// </summary>
    public async Task<string?> CancelByCustomerAsync(
        Guid orderId, Guid userId, IReadOnlyCollection<Guid>? ticketIds, CancellationToken ct)
    {
        var cancel = await CancelPaidAsync(orderId, RefundReasons.CustomerCancelled, userId, ticketIds, actor: null, ct);
        if (cancel.Refusal is not null)
        {
            return cancel.Refusal;
        }

        await ReleaseAfterCancelAsync(cancel.RefundId, ct);
        await CompleteRefundAsync(cancel.RefundId, ct);
        return null;
    }

    /// <summary>
    /// The box office cancelled the order's screening: a Paid order is cancelled and refunded (reason
    /// <see cref="RefundReasons.ScreeningCancelled"/>) even if a ticket was already used (the screening will not take
    /// place; Used tickets stay Used, Valid ones become Cancelled). A Pending or Failed confirmation email is
    /// withdrawn and the cancellation email queued, in the same committed step. The seats stay sold (nothing can be
    /// bought for a cancelled screening). True when this call cancelled the order; false when the order is unknown,
    /// no longer Paid, or its screening is not Cancelled (then nothing changes).
    /// </summary>
    /// <remarks>
    /// The screening is read without a lock, so call this only after the screening's Cancelled status has committed
    /// (the box office's cancel starts it after its commit; the sweeper finds Cancelled screenings). Called earlier,
    /// it logs a warning and does nothing.
    /// </remarks>
    public async Task<bool> CancelForScreeningAsync(Guid orderId, CancellationToken ct)
    {
        var cancel = await CancelPaidAsync(
            orderId, RefundReasons.ScreeningCancelled, ownerId: null, ticketIds: null, actor: null, ct);
        if (cancel.Refusal is not null)
        {
            return false;
        }

        await CompleteRefundAsync(cancel.RefundId, ct);
        return true;
    }

    /// <summary>
    /// Puts the seats of one refund record back on sale: its Cancelled tickets' seats, when the record's reason is
    /// "no email, no charge", a customer cancel or a box office cancel, unless the screening has started or a ticket
    /// that is not Cancelled exists for that seat of the screening (a sibling order of the hold adopted the still-sold
    /// seat: releasing it would sell it twice). Only the hold's Sold rows of those seats are deleted, so the order's
    /// other seats stay sold. Idempotent; called right after the cancel committed and by the sweeper
    /// (<see cref="OrderLifecycle.ReleaseCancelledSeatsAsync"/>) until no such seat is left. Records with any other
    /// reason are left alone (a cancelled screening keeps its seats sold).
    /// </summary>
    /// <remarks>
    /// Holds no order row lock. It re-takes the hold-payment lock (lock order step 2, transaction-scoped) so no Paid
    /// decision of a sibling order runs meanwhile, and the reservation locks are taken inside
    /// <see cref="SeatReservationService.ReleaseSoldSeatsAsync"/> on a connection of its own (step 3).
    /// </remarks>
    public async Task ReleaseRefundSeatsAsync(Guid refundId, CancellationToken ct)
    {
        var record = await db.Refunds.AsNoTracking()
            .Where(r => r.Id == refundId)
            .Select(r => new { r.OrderId, r.Reason })
            .FirstOrDefaultAsync(ct);
        if (record is null || !ReleasesSeats(record.Reason))
        {
            return;
        }

        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == record.OrderId)
            .Select(o => new { o.HoldId, o.ScreeningId })
            .SingleAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldPayment(order.HoldId), ct);

        // Read under the lock: a sibling's Paid decision (which issues its tickets) has either committed and is seen
        // here, or waits for this release and then finds the seats free.
        var seatIds = await db.Tickets.AsNoTracking()
            .Where(t => t.RefundId == refundId && t.Status == TicketStatus.Cancelled
                && !db.Tickets.Any(live => live.ScreeningId == t.ScreeningId && live.SeatId == t.SeatId
                    && live.Status != TicketStatus.Cancelled))
            .Select(t => t.SeatId)
            .ToListAsync(ct);
        if (seatIds.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return;
        }

        bool released;
        await using (var scope = scopes.CreateAsyncScope())
        {
            released = await scope.ServiceProvider.GetRequiredService<SeatReservationService>()
                .ReleaseSoldSeatsAsync(order.ScreeningId, order.HoldId, seatIds, ct);
        }

        await transaction.CommitAsync(ct);
        if (released)
        {
            logger.LogInformation(
                "Seats of refund {RefundId} (order {OrderId}) are back on sale.", refundId, record.OrderId);
        }
    }

    /// <summary>
    /// Puts the seats of every refund record of the order back on sale (<see cref="ReleaseRefundSeatsAsync"/>, oldest
    /// record first).
    /// </summary>
    public async Task ReleaseCancelledSeatsAsync(Guid orderId, CancellationToken ct)
    {
        var refundIds = await db.Refunds.AsNoTracking()
            .Where(r => r.OrderId == orderId)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => r.Id)
            .ToListAsync(ct);
        foreach (var refundId in refundIds)
        {
            await ReleaseRefundSeatsAsync(refundId, ct);
        }
    }

    /// <summary>The former name of <see cref="ReleaseCancelledSeatsAsync"/>, kept for existing callers.</summary>
    public Task ReleaseUndeliverableSeatsAsync(Guid orderId, CancellationToken ct) =>
        ReleaseCancelledSeatsAsync(orderId, ct);

    /// <summary>The refund reasons whose cancellation puts the seats back on sale.</summary>
    internal static bool ReleasesSeats(string? refundReason) =>
        refundReason is RefundReasons.EmailUndeliverable or RefundReasons.CustomerCancelled
            or RefundReasons.BoxOfficeCancelled;

    /// <summary>
    /// Releases the seats of a record right after its cancel committed. The tickets are already cancelled, so the
    /// money must not wait for the seats: a failure is logged and the sweeper releases them
    /// (OrderLifecycle.ReleaseCancelledSeatsAsync).
    /// </summary>
    private async Task ReleaseAfterCancelAsync(Guid refundId, CancellationToken ct)
    {
        try
        {
            await ReleaseRefundSeatsAsync(refundId, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Releasing the seats of refund {RefundId} failed; the sweeper retries it.", refundId);
        }
    }

    /// <summary>
    /// Orders already reported as unclosable (see <see cref="CloseRefundedOrderAsync"/>), so the sweep logs the error
    /// once per order and process, not on every sweep. Bounded: the set starts over past <see cref="MaxReported"/>.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> ReportedUnclosable = new();

    private const int MaxReported = 1000;

    private static bool FirstReportOfUnclosable(Guid orderId)
    {
        if (ReportedUnclosable.Count >= MaxReported)
        {
            ReportedUnclosable.Clear();
        }

        return ReportedUnclosable.TryAdd(orderId, 0);
    }

    /// <summary>
    /// Closes a Refunding order that has no Pending refund record left (the sweeper's backstop: every path closes it
    /// itself when its last record completes). Under the order row lock: Refunded with <c>ClosedAt</c> when it has a
    /// record and no ticket outside a record; otherwise an error is logged for staff and it is left as is. True when
    /// this call closed it.
    /// </summary>
    public async Task<bool> CloseRefundedOrderAsync(Guid orderId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var order = await LockOrderAsync(orderId, ct);
        if (order is not { Status: OrderStatus.Refunding }
            || await db.Refunds.AnyAsync(r => r.OrderId == orderId && r.Status == RefundStatus.Pending, ct))
        {
            await transaction.CommitAsync(ct);
            return false;
        }

        if (!await db.Refunds.AnyAsync(r => r.OrderId == orderId, ct)
            || await db.Tickets.AnyAsync(t => t.OrderId == orderId && t.RefundId == null, ct))
        {
            await transaction.CommitAsync(ct);
            if (FirstReportOfUnclosable(orderId))
            {
                logger.LogError(
                    "Order {OrderId} is Refunding with no pending refund, but it has no refund record or a ticket "
                    + "outside one; it cannot be closed. Staff should check it.",
                    orderId);
            }

            return false;
        }

        order.Status = OrderStatus.Refunded;
        order.ClosedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("Order {OrderId} refunded ({Reason}).", orderId, order.RefundReason);
        return true;
    }

    /// <summary>
    /// The one locked step that cancels tickets of a Paid order ("no email, no charge", customer or box office cancel,
    /// screening cancel), in one transaction: a Pending refund record, the selected tickets Cancelled and linked to it,
    /// the cancellation email queued (and, except for "no email, no charge", an unsent confirmation withdrawn), and,
    /// when no ticket of the order is left outside a refund record, the order Refunding with
    /// <paramref name="reason"/>; all committed together before any seat is released or money moves, so a seat is
    /// never on sale while a live ticket exists for it and no confirmation goes out after a cancellation.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Selection: customer and box office take the Valid tickets in <paramref name="ticketIds"/> (duplicates count
    /// once), or every Valid ticket when it is null or empty; a selected Cancelled ticket answers
    /// <see cref="CancelRefusals.AlreadyCancelled"/>, a selected Used one (or no Valid ticket left)
    /// <see cref="CancelRefusals.TicketUsed"/>, an id not of the order <see cref="CancelRefusals.UnknownTicket"/>. A
    /// screening cancel takes every ticket not yet in a refund record (Valid ones become Cancelled, Used ones stay Used
    /// but join the record). "No email, no charge" takes every ticket and is refused if any is Used. An undeliverable
    /// email on an order of a Cancelled screening takes the screening-cancel path.
    /// </para>
    /// <para>
    /// Amount: the selected tickets' paid prices; the record that leaves no ticket outside a record refunds whatever of
    /// the order's amount no earlier record (Pending or Refunded) covers, so the records add up to the payment.
    /// </para>
    /// <para>
    /// Lock order as every Paid decision: the order row (step 1), then the hold-payment lock (step 2). No network call,
    /// reservation lock or coupon lock is taken here; the release and the refund run after the commit.
    /// </para>
    /// </remarks>
    private async Task<CancelResult> CancelPaidAsync(
        Guid orderId,
        string reason,
        Guid? ownerId,
        IReadOnlyCollection<Guid>? ticketIds,
        ActivityActor? actor,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Lock order step 1. Someone else's order is answered exactly like an unknown one.
        var order = await LockOrderAsync(orderId, ct);
        if (order is null || (ownerId is { } owner && order.UserId != owner))
        {
            if (reason == RefundReasons.EmailUndeliverable)
            {
                logger.LogWarning("Undeliverable email reported for unknown order {OrderId}; ignored.", orderId);
            }

            return Refused(CancelRefusals.NotFound);
        }

        if (order.Status != OrderStatus.Paid)
        {
            // Already cancelled by an earlier call, or never sold: nothing to do.
            await transaction.CommitAsync(ct);
            return Refused(CancelRefusals.NotPaid);
        }

        List<Guid>? requested = ticketIds is { Count: > 0 } ? [.. ticketIds.Distinct()] : null;
        if (requested is not null
            && await db.Tickets.CountAsync(t => t.OrderId == orderId && requested.Contains(t.Id), ct)
                != requested.Count)
        {
            await transaction.CommitAsync(ct);
            return Refused(CancelRefusals.UnknownTicket);
        }

        var now = clock.GetUtcNow();
        var screening = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == order.ScreeningId)
            .Select(s => new { s.Status, s.StartsAt })
            .SingleAsync(ct);
        if (reason == RefundReasons.EmailUndeliverable && screening.Status == ScreeningStatus.Cancelled)
        {
            // The screening is cancelled: this is the box office's refund, whatever tripped it (seats stay sold, a
            // Used ticket is refunded too, the cancellation email is queued). The screening is read without a lock;
            // a Cancelled screening never becomes anything else.
            reason = RefundReasons.ScreeningCancelled;
        }

        var undeliverable = reason == RefundReasons.EmailUndeliverable;
        var selective = reason is RefundReasons.CustomerCancelled or RefundReasons.BoxOfficeCancelled;
        if (selective
            && await CancelRefusalAsync(orderId, reason, order.IsCounter, screening.Status, screening.StartsAt, now, ct) is { } refusal)
        {
            await transaction.CommitAsync(ct);
            return Refused(refusal);
        }

        if (reason == RefundReasons.ScreeningCancelled && screening.Status != ScreeningStatus.Cancelled)
        {
            await transaction.CommitAsync(ct);
            logger.LogWarning(
                "Order {OrderId} was to be refunded for a cancelled screening, but its screening is not cancelled; "
                + "left as is.",
                orderId);
            return Refused(ScreeningNotCancelled);
        }

        // Lock order step 2: a Paid decision of another order of this hold waits until this one has committed, so it
        // reads this order either as Paid (and refunds itself as a duplicate) or as Refunding (and keeps the seats).
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldPayment(order.HoldId), ct);

        // The selection, read under the order row lock: RefundId only changes under it, so the tickets outside a record
        // cannot change before the commit. A scan may still turn a Valid ticket Used meanwhile (it takes no order
        // lock); the conditional update below catches that.
        var tickets = await db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .Select(t => new { t.Id, t.Status, t.RefundId, t.PaidPrice })
            .ToListAsync(ct);
        List<Guid> selected;
        if (selective)
        {
            if (requested is null)
            {
                selected =
                    [.. tickets.Where(t => t.Status == TicketStatus.Valid && t.RefundId == null).Select(t => t.Id)];
            }
            else
            {
                var chosen = tickets.Where(t => requested.Contains(t.Id)).ToList();
                if (chosen.Any(t => t.Status == TicketStatus.Cancelled))
                {
                    await transaction.CommitAsync(ct);
                    return Refused(CancelRefusals.AlreadyCancelled);
                }

                if (chosen.Any(t => t.Status == TicketStatus.Used))
                {
                    await transaction.CommitAsync(ct);
                    LogNotCancelled(orderId, reason);
                    return Refused(CancelRefusals.TicketUsed);
                }

                selected = requested;
            }

            if (selected.Count == 0)
            {
                // Every ticket outside a record was used at the door: nothing left to cancel.
                await transaction.CommitAsync(ct);
                LogNotCancelled(orderId, reason);
                return Refused(CancelRefusals.TicketUsed);
            }
        }
        else
        {
            // Screening cancel and "no email, no charge": every ticket not yet in a refund record.
            selected = [.. tickets.Where(t => t.RefundId == null).Select(t => t.Id)];
        }

        var closes = tickets.All(t => t.RefundId != null || selected.Contains(t.Id));
        var earlier = await db.Refunds.Where(r => r.OrderId == orderId).SumAsync(r => r.Amount, ct);
        var remainder = order.Amount - earlier;
        var selectedPrice = tickets.Where(t => selected.Contains(t.Id)).Sum(t => t.PaidPrice);
        var amount = closes ? remainder : Math.Min(selectedPrice, remainder);
        if (!closes && amount != selectedPrice)
        {
            logger.LogWarning(
                "Order {OrderId}: the selected tickets' prices add up to {SelectedPrice}, more than the {Remainder} "
                + "left to refund; refunding {Amount}.",
                orderId, selectedPrice, remainder, amount);
        }

        // The record of this cancel, saved before the ticket update, which links the tickets to it.
        var refund = new Refund
        {
            Id = Guid.CreateVersion7(now),
            OrderId = orderId,
            Amount = amount,
            Reason = reason,
            Status = RefundStatus.Pending,
            ClosesOrder = closes,
            CreatedAt = now,
        };
        refund.IdempotencyKey = Refund.KeyFor(refund.Id);
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);

        // Only Valid tickets: a ticket a scan has marked Used is left alone, and a scan that comes after this update
        // waits for this transaction and then finds the ticket Cancelled. The scan takes no order lock, so "was a
        // selected ticket used?" is asked after the update (which waited for any scan of these rows), never before it.
        var cancelled = await db.Tickets
            .Where(t => t.OrderId == orderId && selected.Contains(t.Id)
                && t.Status == TicketStatus.Valid && t.RefundId == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.Status, TicketStatus.Cancelled).SetProperty(t => t.RefundId, (Guid?)refund.Id),
                ct);
        bool used;
        if (reason == RefundReasons.ScreeningCancelled)
        {
            // The screening will not take place: a Used ticket stays Used but is refunded with the rest.
            await db.Tickets
                .Where(t => t.OrderId == orderId && t.Status == TicketStatus.Used && t.RefundId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RefundId, (Guid?)refund.Id), ct);
            used = false;
        }
        else if (undeliverable)
        {
            used = await db.Tickets.AnyAsync(t => t.OrderId == orderId && t.Status == TicketStatus.Used, ct);
        }
        else
        {
            used = cancelled != selected.Count;
        }

        if (used)
        {
            // The customer was let in: no cancel, no refund. The order stays Paid (and its email row as it was). The
            // record added above is rolled back with the rest; forget it so later work in this scope is not confused.
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            if (undeliverable)
            {
                logger.LogError(
                    "The tickets of order {OrderId} could not be emailed, but a ticket was already used at the door; "
                    + "the order is not cancelled or refunded. Staff should contact the customer.",
                    orderId);
            }
            else
            {
                LogNotCancelled(orderId, reason);
            }

            return Refused(CancelRefusals.TicketUsed);
        }

        if (closes)
        {
            order.Status = OrderStatus.Refunding;
            order.RefundReason = reason;
        }

        if (closes)
        {
            // The order is closed, so a time-change notice not sent yet (its QR codes are cancelled) must not go out.
            // Also on "no email, no charge", which closes the order too; a partial cancel keeps the notice.
            await db.OutgoingEmails
                .Where(e => e.OrderId == orderId)
                .PendingNotices()
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Withdrawn), ct);
        }

        if (!undeliverable)
        {
            // A confirmation not sent yet must never go out now (its QR codes are cancelled). The sender only claims
            // and finishes Pending rows, so a Withdrawn row is final; a Failed one can no longer reach "no email, no
            // charge" (the order is not Paid). The customer and box office paths refused both above, so this only
            // touches screening cancels. "No email, no charge" keeps its Failed row: that is what happened.
            await db.OutgoingEmails
                .ConfirmationInFlight(orderId)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Withdrawn), ct);

            // Queued with the cancel, linked to its refund record (the sender re-renders a body-less row from it).
            // Loaded under the lock, after the ticket update; rendering never throws. A counter order without an
            // address has nobody to tell.
            if (!order.IsCounter || order.CustomerEmail is not null)
            {
                var document = await documents.LoadRefundAsync(refund.Id, ct)
                    ?? throw new InvalidOperationException($"Order {orderId} has no ticket document.");
                var email = emailComposer.ComposeCancellation(
                    document,
                    refund.Id,
                    new CancellationNotice(reason, refund.Amount, SeatsRemain: !refund.ClosesOrder),
                    emailOptions.Value.Enabled,
                    now);
                db.OutgoingEmails.Add(email);
            }
        }

        // Written with the cancel, once the order has left Paid. A screening cancel (including an undeliverable email
        // rewritten to it above) is the screening's own entry, and a customer's cancel is not staff activity.
        if (reason == RefundReasons.BoxOfficeCancelled)
        {
            ActivityLog.Add(
                db,
                actor ?? ActivityActor.System,
                ActivityActions.OrderCancelled,
                orderId,
                OrderCode.For(orderId),
                new { seats = cancelled, amount, whole = closes },
                now);
        }
        else if (undeliverable)
        {
            ActivityLog.Add(
                db,
                ActivityActor.System,
                ActivityActions.OrderAutoCancelled,
                orderId,
                OrderCode.For(orderId),
                new { amount },
                now);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (undeliverable)
        {
            logger.LogWarning(
                "The tickets of order {OrderId} could not be emailed; tickets cancelled, refunding.", orderId);
        }
        else if (closes)
        {
            logger.LogInformation("Order {OrderId} cancelled ({Reason}); refunding.", orderId, reason);
        }
        else
        {
            logger.LogInformation(
                "{Count} tickets of order {OrderId} cancelled ({Reason}); refunding {Amount}.",
                selected.Count, orderId, reason, amount);
        }

        await NotifyOccupancyAsync(order.ScreeningId); // its cancelled tickets no longer count as sold
        return new CancelResult(null, refund.Id);
    }

    private void LogNotCancelled(Guid orderId, string reason) =>
        logger.LogInformation(
            "Tickets of order {OrderId} were not cancelled ({Reason}): a selected ticket was already used at the door.",
            orderId, reason);

    /// <summary>
    /// Why the customer may not cancel this Paid order, in this order: the screening was cancelled (the box office
    /// refund handles it), the window has closed (inclusive deadline: exactly <c>StartsAt - Window</c> is allowed), or
    /// the confirmation email is still Pending or Failed ("no email, no charge" may still cancel it, and a confirmation
    /// must never go out after a cancel). An order without a confirmation row may be cancelled. Null when allowed.
    /// For the box office (<see cref="RefundReasons.BoxOfficeCancelled"/>) the first two become
    /// <see cref="CancelRules.BoxOfficeRefusal"/> (screening cancelled, or started: no window), then the same
    /// confirmation check.
    /// </summary>
    /// <remarks>
    /// Read under the order row lock. A confirmation that is Sent or NotSent never becomes Pending again, and a Paid
    /// order only gains a missing row from the startup ticket backfill, as NotSent, so the answer cannot go stale
    /// before the commit.
    /// </remarks>
    private async Task<string?> CancelRefusalAsync(
        Guid orderId, string reason, bool counter, ScreeningStatus screeningStatus, DateTimeOffset startsAt,
        DateTimeOffset now, CancellationToken ct)
    {
        if (reason == RefundReasons.BoxOfficeCancelled)
        {
            if (CancelRules.BoxOfficeRefusal(screeningStatus, startsAt, now) is { } boxOfficeRefusal)
            {
                return boxOfficeRefusal;
            }
        }
        else if (screeningStatus == ScreeningStatus.Cancelled)
        {
            return CancelRefusals.ScreeningCancelled;
        }
        else if (CancelRules.IsTooLate(startsAt, now, cancellationOptions.Value.Window))
        {
            return CancelRefusals.TooLate;
        }

        // A counter order is never confirming: its sale is settled at the desk whatever happens to its email.
        var confirming = !counter && await db.OutgoingEmails.ConfirmationInFlight(orderId).AnyAsync(ct);
        return confirming ? CancelRefusals.Confirming : null;
    }

    /// <summary>
    /// The locked decision of a counter sale: staff took the money at the counter, so there is no gateway, no payment id
    /// and nothing to refund. Same locked steps as a Paid event (<see cref="DecidePaidAsync"/>): the order row, the
    /// hold-payment lock, then the hold confirmed or, if it ran out, its seats sold directly to the seller
    /// (<see cref="Order.SoldById"/>, the hold's owner). A Pending counter order then becomes Paid with its tickets and,
    /// only when an address was given (<see cref="Order.CustomerEmail"/>), its confirmation email row, all in one
    /// commit. A sale that cannot complete (seats taken, screening cancelled or started) leaves the order Expired with
    /// no refund record; nothing is released beyond what the hold's expiry already frees. True when the order is Paid
    /// (also on a repeat); false for an unknown or online order, or one that could not be sold.
    /// </summary>
    public async Task<bool> DecideCounterPaidAsync(Guid orderId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Lock order step 1.
        var order = await LockOrderAsync(orderId, ct);
        if (order is not { IsCounter: true })
        {
            logger.LogWarning("Counter sale decision for unknown or online order {OrderId}; ignored.", orderId);
            return false;
        }

        if (order.Status != OrderStatus.Pending)
        {
            await transaction.CommitAsync(ct);
            return order.Status == OrderStatus.Paid;
        }

        // Steps 2 and 3. From the sale onwards the caller's token is no longer honoured (see DecidePaidAsync).
        var uncancellable = CancellationToken.None;
        var failure = await SellOrderSeatsAsync(order, order.SoldById!.Value, ct);
        var now = clock.GetUtcNow();
        if (failure is null)
        {
            await IssueTicketsAsync(order, now, uncancellable);

            var seller = await db.Users.AsNoTracking()
                .Where(u => u.Id == order.SoldById)
                .Select(u => u.DisplayName)
                .FirstOrDefaultAsync(uncancellable);
            ActivityLog.Add(
                db,
                new ActivityActor(order.SoldById, seller ?? ""),
                ActivityActions.CounterSold,
                order.Id,
                OrderCode.For(order.Id),
                new { seats = order.Seats.Count, amount = order.Amount, method = order.PaymentMethod },
                now);
        }
        else
        {
            // No money went through the system, so there is nothing to refund: the sale simply did not happen.
            order.Status = OrderStatus.Expired;
            order.ClosedAt = now;
        }

        await db.SaveChangesAsync(uncancellable);
        await transaction.CommitAsync(uncancellable);

        if (failure is not null)
        {
            logger.LogInformation("Counter sale {OrderId} could not complete ({Reason}); nothing was sold.", orderId, failure);
            return false;
        }

        logger.LogInformation(
            "Counter order {OrderId} paid ({Method}), sold by {StaffId}.", orderId, order.PaymentMethod, order.SoldById);
        await NotifyOccupancyAsync(order.ScreeningId); // its tickets now count as sold
        return true;
    }

    /// <summary>
    /// Steps 2-3 of a Paid decision, with the order row already locked: the hold-payment lock of the order's hold, the
    /// order's seats loaded (tracked), then on a connection of its own the hold confirmed or, failing that, the seats
    /// sold directly to <paramref name="buyerId"/>. Null when the seats are now this order's; otherwise why not, as a
    /// <see cref="RefundReasons"/> value. <paramref name="ct"/> covers only the lock and the load: once the child
    /// connection may commit a sale, a client disconnect must not leave the order Pending with its seats Sold (nothing
    /// would repair that with the simulated gateway, and the sweeper skips holds with Sold rows).
    /// </summary>
    private async Task<string?> SellOrderSeatsAsync(Order order, Guid buyerId, CancellationToken ct)
    {
        // Lock order step 2: decisions of every order of this hold queue here, so "is another order of this hold
        // Paid?" below cannot race a sibling that sold the hold but has not committed Paid yet.
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldPayment(order.HoldId), ct);
        // Tracked, so the locked order's Seats are filled in: they are sold below and become its tickets.
        await db.OrderSeats.Where(s => s.OrderId == order.Id).LoadAsync(ct);
        var seatIds = order.Seats.Select(s => s.SeatId).ToList();

        // Lock order step 3, on a connection of its own (see remarks).
        var uncancellable = CancellationToken.None;
        await using var scope = scopes.CreateAsyncScope();
        var reservations = scope.ServiceProvider.GetRequiredService<SeatReservationService>();
        var confirmed = await reservations.ConfirmHoldAsync(order.HoldId, uncancellable);
        return confirmed switch
        {
            ConfirmOutcome.Sold => null,
            ConfirmOutcome.AlreadySold => await AnotherPaidOrderOfHoldAsync(order, uncancellable)
                ? RefundReasons.DuplicatePayment
                : null, // our own sale, committed by an earlier delivery that died before marking the order
            _ => await reservations.SellDirectAsync(
                    order.ScreeningId, buyerId, order.HoldId, seatIds, uncancellable) switch
            {
                DirectSaleOutcome.Sold => null,
                DirectSaleOutcome.SeatsTaken => RefundReasons.SeatsTaken,
                DirectSaleOutcome.ScreeningCancelled => RefundReasons.ScreeningCancelled,
                DirectSaleOutcome.ScreeningStarted => RefundReasons.ScreeningStarted,
                var other => throw new InvalidOperationException($"Unexpected direct sale outcome {other}."),
            },
        };
    }

    /// <summary>
    /// Marks the locked order Paid and adds its tickets and confirmation email row to the open transaction, so a Paid
    /// order always has its tickets and a repeated decision (which finds the order Paid) never issues more. Rendering is
    /// pure CPU (no network call under the order lock) and never throws: a failure stores the row without a body for
    /// the sender to retry. A counter order without an address gets no email row.
    /// </summary>
    private async Task IssueTicketsAsync(Order order, DateTimeOffset now, CancellationToken ct)
    {
        order.Status = OrderStatus.Paid;
        order.PaidAt = now;

        var tickets = Ticket.IssueFor(order, now);
        db.Tickets.AddRange(tickets);

        if (order.IsCounter && order.CustomerEmail is null)
        {
            return;
        }

        var document = await documents.ForIssuedAsync(order, tickets, ct);
        db.OutgoingEmails.Add(emailComposer.Compose(document, emailOptions.Value.Enabled, now));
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

        if (order.IsCounter)
        {
            // Paid at the counter, never through a gateway (its decision is DecideCounterPaidAsync).
            await transaction.CommitAsync(ct);
            logger.LogWarning("Paid event (payment {PaymentId}) for counter order {OrderId}; ignored.", paymentId, orderId);
            return order.Status;
        }

        if (order.Status is OrderStatus.Paid or OrderStatus.Refunded or OrderStatus.Refunding)
        {
            // A repeat. Refunding is returned so the caller resumes the refund (outside this lock).
            await transaction.CommitAsync(ct);
            return order.Status;
        }

        // Pending or Expired: a payment that completed while the page was being closed is still honoured or refunded.
        var late = order.Status == OrderStatus.Expired;

        // Lock order steps 2 and 3; from the sale onwards the caller's token is no longer honoured.
        var uncancellable = CancellationToken.None;
        var refundReason = await SellOrderSeatsAsync(order, order.UserId!.Value, ct);

        order.ProviderPaymentId = paymentId;
        if (refundReason is null)
        {
            await IssueTicketsAsync(order, clock.GetUtcNow(), uncancellable);
        }
        else
        {
            order.Status = OrderStatus.Refunding;
            order.RefundReason = refundReason;

            // The whole payment goes back, with no ticket to link (none was issued).
            var now = clock.GetUtcNow();
            var refund = new Refund
            {
                Id = Guid.CreateVersion7(now),
                OrderId = orderId,
                Amount = order.Amount,
                Reason = refundReason,
                Status = RefundStatus.Pending,
                ClosesOrder = true,
                CreatedAt = now,
            };
            refund.IdempotencyKey = Refund.KeyFor(refund.Id);
            db.Refunds.Add(refund);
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

    /// <summary>
    /// Completes every Pending record of the order, oldest first, and answers the order's status afterwards (an unknown
    /// order answers <see cref="OrderStatus.Expired"/>). With <paramref name="paymentTimeOnly"/> only the records made
    /// at payment time (no ticket points at them) are completed; the others are left to the sweeper.
    /// </summary>
    private async Task<OrderStatus> CompletePendingAsync(Guid orderId, bool paymentTimeOnly, CancellationToken ct)
    {
        var refundIds = await db.Refunds.AsNoTracking()
            .Where(r => r.OrderId == orderId && r.Status == RefundStatus.Pending
                && (!paymentTimeOnly || !db.Tickets.Any(t => t.RefundId == r.Id)))
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => r.Id)
            .ToListAsync(ct);
        var status = OrderStatus.Expired;
        foreach (var refundId in refundIds)
        {
            status = await CompleteRefundAsync(refundId, ct);
        }

        if (refundIds.Count > 0)
        {
            return status;
        }

        return await db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => (OrderStatus?)o.Status)
            .FirstOrDefaultAsync(ct) ?? OrderStatus.Expired;
    }

    /// <summary>
    /// Steps 2-3 of a refund: the gateway call outside any lock, with the record's stored amount and key; then, under
    /// the order row lock, the record Refunded and, if the order is Refunding with no record left Pending, the order
    /// Refunded. A record already Refunded is never sent again; one of amount 0 skips the gateway (Stripe rejects it).
    /// Answers the order's status afterwards (<see cref="OrderStatus.Refunding"/> while the gateway call has to be
    /// retried; <see cref="OrderStatus.Expired"/> for an unknown record or order).
    /// </summary>
    public async Task<OrderStatus> CompleteRefundAsync(Guid refundId, CancellationToken ct)
    {
        var record = await db.Refunds.AsNoTracking()
            .Where(r => r.Id == refundId)
            .Select(r => new { r.OrderId, r.Status, r.Amount, r.IdempotencyKey })
            .FirstOrDefaultAsync(ct);
        if (record is null)
        {
            return OrderStatus.Expired;
        }

        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == record.OrderId)
            .Select(o => new { o.Status, o.ProviderPaymentId, Counter = o.Provider == PaymentProviders.Counter })
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            return OrderStatus.Expired;
        }

        if (record.Status == RefundStatus.Refunded)
        {
            return order.Status;
        }

        // Counter orders were paid at the desk: the money goes back across it, so there is no gateway to call.
        if (record.Amount > 0m && !order.Counter)
        {
            if (order.ProviderPaymentId is null)
            {
                logger.LogError("Refund {RefundId} has no payment id on order {OrderId}; cannot refund.", refundId, record.OrderId);
                return order.Status;
            }

            try
            {
                await gateway.RefundAsync(order.ProviderPaymentId, record.Amount, record.IdempotencyKey, ct);
            }
            catch (TransientPaymentException e)
            {
                logger.LogWarning(e, "Refund {RefundId} of order {OrderId} must wait; it stays Pending and will be retried.", refundId, record.OrderId);
                return order.Status;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Refund {RefundId} of order {OrderId} failed; it stays Pending and will be retried.", refundId, record.OrderId);
                return order.Status;
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await LockOrderAsync(record.OrderId, ct);
        if (locked is null)
        {
            return OrderStatus.Expired;
        }

        var now = clock.GetUtcNow();
        var pending = await db.Refunds.SingleAsync(r => r.Id == refundId, ct);
        if (pending.Status == RefundStatus.Pending)
        {
            pending.Status = RefundStatus.Refunded;
            pending.CompletedAt = now;
            await db.SaveChangesAsync(ct);
        }

        if (locked.Status == OrderStatus.Refunding
            && !await db.Refunds.AnyAsync(r => r.OrderId == locked.Id && r.Status == RefundStatus.Pending, ct))
        {
            locked.Status = OrderStatus.Refunded;
            locked.ClosedAt = now;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Order {OrderId} refunded ({Reason}).", locked.Id, locked.RefundReason);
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
            || (order.UserId is { } buyer && await others.AnyAsync(o => o.UserId == buyer, ct));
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
