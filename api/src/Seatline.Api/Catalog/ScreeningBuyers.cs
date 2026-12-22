using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Catalog;

/// <summary>
/// The one definition of a screening's buyer: a Paid order with at least one ticket that is not Cancelled, online or
/// counter. Refunding and Refunded orders are not buyers. The edit's <c>has_sales</c> rule, the admin list's counts
/// and the notices of a move all read it, so they cannot disagree.
/// </summary>
public static class ScreeningBuyers
{
    /// <summary>The buyers' orders of every screening.</summary>
    public static IQueryable<Order> Of(AppDbContext db) =>
        db.Orders.Where(o => o.Status == OrderStatus.Paid
            && db.Tickets.Any(t => t.OrderId == o.Id && t.Status != TicketStatus.Cancelled));

    /// <summary>The buyers' orders of one screening.</summary>
    public static IQueryable<Order> Of(AppDbContext db, Guid screeningId) =>
        Of(db).Where(o => o.ScreeningId == screeningId);
}
