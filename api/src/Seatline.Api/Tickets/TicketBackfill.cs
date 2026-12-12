using Microsoft.EntityFrameworkCore;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;

namespace Seatline.Api.Tickets;

/// <summary>What one backfill run did: orders that received tickets, and orders that received an email row.</summary>
public sealed record BackfillResult(int TicketedOrders, int Emails);

/// <summary>
/// Repairs Paid orders from before tickets and emails existed: a Paid order without tickets gets them, and a Paid
/// order without a confirmation email gets a <see cref="OutgoingEmailStatus.NotSent"/> row (never sent, even with
/// sending on: those customers bought long ago). Orders written by <see cref="DemoSalesSeeder"/> are left without one:
/// demo sales never have an email. Counter orders are left alone too: their email row, if they have an address at all,
/// is written with the sale (<see cref="PaymentEventHandler.DecideCounterPaidAsync"/>). Idempotent, so it runs on every start. Several instances starting at
/// once queue on a transaction-scoped advisory lock, so the later ones find nothing left to do instead of crashing on
/// the unique indexes.
/// </summary>
public sealed class TicketBackfill(
    AppDbContext db, TicketDocuments documents, TicketEmailComposer composer, TimeProvider clock)
{
    public async Task<BackfillResult> RunAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.TicketBackfill(), ct);
        var now = clock.GetUtcNow();

        // Read after the lock: each statement sees what an earlier instance committed (read committed).
        var unticketed = await db.Orders
            .Include(o => o.Seats)
            .Where(o => o.Status == OrderStatus.Paid && !db.Tickets.Any(t => t.OrderId == o.Id))
            .ToListAsync(ct);
        foreach (var order in unticketed)
        {
            db.Tickets.AddRange(Ticket.IssueFor(order, now));
        }

        // Saved first so the documents below read every order's tickets from the database.
        await db.SaveChangesAsync(ct);

        var unemailed = await db.Orders.AsNoTracking()
            .Where(o => o.Status == OrderStatus.Paid
                && o.Provider != PaymentProviders.Counter
                && !db.OutgoingEmails.Any(e => e.OrderId == o.Id && e.Kind == OutgoingEmailKind.Confirmation)
                && (o.ProviderPaymentId == null || !o.ProviderPaymentId.StartsWith(DemoSalesSeeder.PaymentIdPrefix)))
            .Select(o => o.Id)
            .ToListAsync(ct);
        foreach (var orderId in unemailed)
        {
            var document = await documents.LoadAsync(orderId, ct)
                ?? throw new InvalidOperationException($"Order {orderId} vanished during the backfill.");
            db.OutgoingEmails.Add(composer.Compose(document, sendingEnabled: false, now));
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new BackfillResult(unticketed.Count, unemailed.Count);
    }
}
