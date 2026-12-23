using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Data;

/// <summary>
/// Seeds the demo content of the admin Emails and Activity tabs, after the fortnight and the history exist: two failed
/// emails and one activity entry for every seeded row that corresponds to a recorded action. Nothing is invented: an
/// entry exists only where a row proves it, and no edit is seeded (no row could prove one).
/// </summary>
/// <remarks>
/// Runs once: it does nothing when the log already has an entry. The failed emails are each created only when no
/// failed email of that kind exists, so a run that finds them (entries lost or never written) adds no duplicate.
/// In a public demo visitors act while the history is still being seeded, so there <c>HistoryPending</c> decides instead
/// of an empty log: the caller asks for a run only while it is set, and the run clears it in the same commit.
/// </remarks>
public static class DemoActivitySeeder
{
    /// <summary>How far back counter sales and box office cancels get an entry, and the failed confirmation's order is paid.</summary>
    public const int RecentDays = 14;

    /// <summary>The failed confirmation's screening must have started at least this many days ago.</summary>
    public const int PastDays = 2;

    private const string AdminNormalizedEmail = "ADMIN@SEATLINE.DEV";
    private const string CustomerNormalizedEmail = "CUSTOMER@SEATLINE.DEV";
    private const string SmtpError = "550 5.1.1 Mailbox unavailable";

    /// <summary>
    /// Returns the number of activity entries written. With <paramref name="publicDemo"/>, what the log already tells
    /// (the same action on the same subject) is left out, and both failed emails belong to seeded audience orders.
    /// </summary>
    public static async Task<int> SeedAsync(
        AppDbContext db,
        TicketDocuments documents,
        TicketEmailComposer composer,
        DateTimeOffset now,
        CancellationToken ct,
        bool publicDemo = false)
    {
        if (!publicDemo && await db.ActivityEntries.AnyAsync(ct))
        {
            return 0;
        }

        // One commit: the refunded order, its failed email and its entry appear together or not at all.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var since = now.AddDays(-RecentDays);
        var admin = await AdminAsync(db, ct);

        await FailConfirmationAsync(db, documents, composer, since, now, ct);
        await FailCancellationNoticeAsync(db, publicDemo, ct);
        var written = db.ChangeTracker.Entries<ActivityEntry>().Count();

        written += await AddCounterSalesAsync(db, since, now, ct);
        if (admin is not null)
        {
            written += await AddBoxOfficeCancelsAsync(db, admin, since, now, ct);
            written += await AddCreatedAsync(db, admin, now, ct);
        }

        if (publicDemo)
        {
            written -= await DropLoggedAsync(db, ct);
            await db.DemoStates.ExecuteUpdateAsync(state => state.SetProperty(x => x.HistoryPending, false), ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return written;
    }

    /// <summary>The demo box office account, which signs what the demo created.</summary>
    internal static Task<ActivityActor?> AdminAsync(AppDbContext db, CancellationToken ct) => db.Users.AsNoTracking()
        .Where(u => u.NormalizedEmail == AdminNormalizedEmail)
        .Select(u => new ActivityActor(u.Id, u.DisplayName))
        .FirstOrDefaultAsync(ct);

    internal static void AddHallCreated(
        AppDbContext db, ActivityActor admin, Guid id, string name, int capacity, DateTimeOffset at) =>
        ActivityLog.Add(db, admin, ActivityActions.HallCreated, id, name, new { capacity }, at);

    /// <summary>
    /// Drops the entries about to be written whose action and subject are in the log already, and returns how many. An
    /// action commits together with its entry, so reading the log after the rows it is compared with misses none.
    /// </summary>
    private static async Task<int> DropLoggedAsync(AppDbContext db, CancellationToken ct)
    {
        var logged = (await db.ActivityEntries.AsNoTracking().Select(e => new { e.Action, e.SubjectId }).ToListAsync(ct))
            .ToHashSet();
        var repeated = db.ChangeTracker.Entries<ActivityEntry>()
            .Where(e => logged.Contains(new { e.Entity.Action, e.Entity.SubjectId }))
            .ToList();
        repeated.ForEach(e => e.State = EntityState.Detached);
        return repeated.Count;
    }

    /// <summary>
    /// The lowest-id seeded online order that is Paid, paid in the last fortnight, for a screening that started at
    /// least <see cref="PastDays"/> days ago, with every ticket still Valid (a no-show), no refund, no coupon, no email
    /// row and not <c>customer@</c>'s: its confirmation Failed after every attempt, and the order is left as
    /// <see cref="PaymentEventHandler.HandleEmailUndeliverableAsync"/> leaves a started screening's order.
    /// </summary>
    private static async Task FailConfirmationAsync(
        AppDbContext db, TicketDocuments documents, TicketEmailComposer composer, DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.OutgoingEmails.AnyAsync(
                e => e.Status == OutgoingEmailStatus.Failed && e.Kind == OutgoingEmailKind.Confirmation, ct))
        {
            return;
        }

        var startedBefore = now.AddDays(-PastDays);
        var order = await db.Orders
            .Where(o => o.Status == OrderStatus.Paid
                && o.Provider == PaymentProviders.Simulated
                && o.ProviderPaymentId!.StartsWith(DemoSalesSeeder.PaymentIdPrefix)
                && o.CouponId == null
                && o.PaidAt >= since
                && db.Screenings.Any(s => s.Id == o.ScreeningId && s.StartsAt <= startedBefore)
                && !db.Users.Any(u => u.Id == o.UserId && u.NormalizedEmail == CustomerNormalizedEmail)
                && !db.Refunds.Any(r => r.OrderId == o.Id)
                && !db.OutgoingEmails.Any(e => e.OrderId == o.Id)
                && db.Tickets.Any(t => t.OrderId == o.Id)
                && !db.Tickets.Any(t => t.OrderId == o.Id && t.Status != TicketStatus.Valid))
            .OrderBy(o => o.Id)
            .FirstOrDefaultAsync(ct);
        var document = order is null ? null : await documents.LoadAsync(order.Id, ct);
        if (order is null || document?.CustomerEmail is null)
        {
            return;
        }

        // Six attempts, the first when it was paid, then the policy's delays: the last failure is the end of it.
        var failedAt = order.PaidAt!.Value + EmailRetry.Delays.Aggregate(TimeSpan.Zero, (sum, delay) => sum + delay);
        // Rendered as the sender would have (a real Failed row always has its body), then marked as it ended.
        var email = composer.Compose(document, sendingEnabled: true, order.PaidAt.Value);
        email.Status = OutgoingEmailStatus.Failed;
        email.Attempts = EmailRetry.MaxAttempts;
        email.NextAttemptAt = failedAt;
        email.LastError = SmtpError;
        db.OutgoingEmails.Add(email);

        var refund = new Refund
        {
            Id = Guid.CreateVersion7(failedAt),
            OrderId = order.Id,
            Amount = order.Amount,
            Reason = RefundReasons.EmailUndeliverable,
            Status = RefundStatus.Refunded,
            ClosesOrder = true,
            CreatedAt = failedAt,
            CompletedAt = failedAt,
        };
        refund.IdempotencyKey = Refund.KeyFor(refund.Id);
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct); // the tickets link to the record, so it exists first
        await db.Tickets.Where(t => t.OrderId == order.Id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.Status, TicketStatus.Cancelled).SetProperty(t => t.RefundId, (Guid?)refund.Id),
                ct);

        // The failure came before the screening started, so its seats went back on sale (ReleaseRefundSeatsAsync).
        await db.SeatReservations
            .Where(r => r.HoldId == order.HoldId && r.Status == ReservationStatus.Sold)
            .ExecuteDeleteAsync(ct);
        order.Status = OrderStatus.Refunded;
        order.RefundReason = RefundReasons.EmailUndeliverable;
        order.ClosedAt = failedAt;

        ActivityLog.Add(
            db,
            ActivityActor.System,
            ActivityActions.OrderAutoCancelled,
            order.Id,
            OrderCode.For(order.Id),
            new { amount = order.Amount },
            failedAt);
    }

    /// <summary>
    /// The lowest-id customer-cancelled order's cancellation notice, which never left (so Retry can be tried). With
    /// <paramref name="audienceOnly"/> it is a seeded order of the audience, which only the seeder can have cancelled.
    /// </summary>
    private static async Task FailCancellationNoticeAsync(AppDbContext db, bool audienceOnly, CancellationToken ct)
    {
        if (await db.OutgoingEmails.AnyAsync(
                e => e.Status == OutgoingEmailStatus.Failed && e.Kind == OutgoingEmailKind.Cancellation, ct))
        {
            return;
        }

        var notice = await db.OutgoingEmails
            .Where(e => e.Kind == OutgoingEmailKind.Cancellation
                && e.Status == OutgoingEmailStatus.NotSent
                && db.Orders.Any(o => o.Id == e.OrderId
                    && o.Status == OrderStatus.Refunded
                    && o.RefundReason == RefundReasons.CustomerCancelled
                    && (!audienceOnly
                        || (o.ProviderPaymentId!.StartsWith(DemoSalesSeeder.PaymentIdPrefix)
                            && !db.Users.Any(u => u.Id == o.UserId && u.NormalizedEmail == CustomerNormalizedEmail)))))
            .OrderBy(e => e.OrderId)
            .FirstOrDefaultAsync(ct);
        if (notice is null)
        {
            return;
        }

        notice.Status = OutgoingEmailStatus.Failed;
        notice.Attempts = EmailRetry.MaxAttempts;
        notice.NextAttemptAt = notice.CreatedAt + EmailRetry.Delays.Aggregate(TimeSpan.Zero, (sum, delay) => sum + delay);
        notice.LastError = SmtpError;
    }

    /// <summary>One <c>counter.sold</c> per counter order paid in the window, by its seller, at its paid time.</summary>
    private static async Task<int> AddCounterSalesAsync(AppDbContext db, DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        var sales = await db.Orders.AsNoTracking()
            .Where(o => o.Provider == PaymentProviders.Counter && o.SoldById != null && o.PaidAt >= since && o.PaidAt <= now)
            .OrderBy(o => o.PaidAt).ThenBy(o => o.Id)
            .Select(o => new
            {
                o.Id,
                o.SoldById,
                o.PaidAt,
                o.PaymentMethod,
                o.Amount,
                Seats = o.Seats.Count,
                Seller = db.Users.Where(u => u.Id == o.SoldById).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .ToListAsync(ct);
        foreach (var sale in sales)
        {
            ActivityLog.Add(
                db,
                new ActivityActor(sale.SoldById, sale.Seller ?? ""),
                ActivityActions.CounterSold,
                sale.Id,
                OrderCode.For(sale.Id),
                new { seats = sale.Seats, amount = sale.Amount, method = sale.PaymentMethod },
                sale.PaidAt!.Value);
        }

        return sales.Count;
    }

    /// <summary>
    /// One <c>order.cancelled</c> per box office refund record of the window. The demo seeds none; any found is
    /// attributed to the seeded admin. Cancelled screenings are not seeded here: a screening carries no cancel time.
    /// </summary>
    private static async Task<int> AddBoxOfficeCancelsAsync(
        AppDbContext db, ActivityActor admin, DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        var cancels = await db.Refunds.AsNoTracking()
            .Where(r => r.Reason == RefundReasons.BoxOfficeCancelled && r.CreatedAt >= since && r.CreatedAt <= now)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => new
            {
                r.OrderId,
                r.Amount,
                r.ClosesOrder,
                r.CreatedAt,
                Seats = db.Tickets.Count(t => t.RefundId == r.Id),
            })
            .ToListAsync(ct);
        foreach (var cancel in cancels)
        {
            ActivityLog.Add(
                db,
                admin,
                ActivityActions.OrderCancelled,
                cancel.OrderId,
                OrderCode.For(cancel.OrderId),
                new { seats = cancel.Seats, amount = cancel.Amount, whole = cancel.ClosesOrder },
                cancel.CreatedAt);
        }

        return cancels.Count;
    }

    /// <summary>
    /// A <c>created</c> entry for each seeded tariff and coupon and for halls 2 and 3 (Hall 1 comes with the database),
    /// stamped with the seeding time.
    /// </summary>
    private static async Task<int> AddCreatedAsync(AppDbContext db, ActivityActor admin, DateTimeOffset now, CancellationToken ct)
    {
        var tariffs = await db.TicketTypes.AsNoTracking().OrderBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Name }).ToListAsync(ct);
        var coupons = await db.Coupons.AsNoTracking().OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Code }).ToListAsync(ct);
        var addedHalls = DemoHalls.Ids.Skip(1).ToList();
        var halls = await db.Auditoriums.AsNoTracking().Where(h => addedHalls.Contains(h.Id)).OrderBy(h => h.Id)
            .Select(h => new { h.Id, h.Name, h.Capacity }).ToListAsync(ct);
        foreach (var hall in halls)
        {
            AddHallCreated(db, admin, hall.Id, hall.Name, hall.Capacity, now);
        }

        foreach (var tariff in tariffs)
        {
            ActivityLog.Add(db, admin, ActivityActions.TariffCreated, tariff.Id, tariff.Name, null, now);
        }

        foreach (var coupon in coupons)
        {
            ActivityLog.Add(db, admin, ActivityActions.CouponCreated, coupon.Id, coupon.Code, null, now);
        }

        return halls.Count + tariffs.Count + coupons.Count;
    }
}
