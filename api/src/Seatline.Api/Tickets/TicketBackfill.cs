using Microsoft.EntityFrameworkCore;
using Seatline.Api.Data;
using Seatline.Api.Payments;

namespace Seatline.Api.Tickets;

/// <summary>
/// Gives every Paid order that has no tickets its tickets (orders paid before tickets existed). Idempotent: an order
/// that already has tickets is skipped, so running it on every start changes nothing the second time.
/// </summary>
public static class TicketBackfill
{
    /// <summary>Returns the number of orders that received tickets.</summary>
    public static async Task<int> RunAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var orders = await db.Orders
            .Include(o => o.Seats)
            .Where(o => o.Status == OrderStatus.Paid && !db.Tickets.Any(t => t.OrderId == o.Id))
            .ToListAsync(ct);
        if (orders.Count == 0)
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        foreach (var order in orders)
        {
            db.Tickets.AddRange(Ticket.IssueFor(order, now));
        }

        await db.SaveChangesAsync(ct);
        return orders.Count;
    }
}
