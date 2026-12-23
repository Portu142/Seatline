using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Payments;

public static class OrderQueries
{
    /// <summary>
    /// One of the user's orders as the API shows it, the film title in Spanish when <paramref name="spanish"/>.
    /// Null when it does not exist or is someone else's. <see cref="OrderDto.CancellableUntil"/> follows the rule of
    /// <see cref="PaymentEventHandler.CancelByCustomerAsync(Guid, Guid, IReadOnlyCollection{Guid}, CancellationToken)"/>:
    /// Paid, at least one Valid ticket, screening not Cancelled, no Pending or Failed confirmation email, and
    /// <paramref name="clock"/> not past the start minus <paramref name="window"/> (see <see cref="CancelRules"/>).
    /// A ticket used at the door meanwhile can still refuse the cancel (<c>ticket_used</c>) after this shows.
    /// <see cref="OrderDto.Tickets"/> and <see cref="OrderDto.Refunds"/> list the tickets and refund records.
    /// </summary>
    public static async Task<OrderDto?> GetDtoAsync(
        AppDbContext db, Guid orderId, Guid userId, bool spanish, TimeProvider clock, TimeSpan window,
        CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId && o.UserId == userId)
            .Select(o => new
            {
                o.Id,
                o.Status,
                o.Amount,
                o.RefundReason,
                o.ScreeningId,
                o.Discount,
                CouponCode = db.Coupons.Where(c => c.Id == o.CouponId).Select(c => c.Code).FirstOrDefault(),
                Seats = o.Seats.OrderBy(s => s.Row).ThenBy(s => s.Number)
                    .Select(s => new { s.SeatId, s.Row, s.Number, s.TicketTypeId, s.PaidPrice, s.ListPrice }).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            return null;
        }

        var screening = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == order.ScreeningId)
            .Select(s => new OrderScreeningDto(
                s.Id, spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title, s.StartsAt, s.EndsAt,
                db.Auditoriums.Where(a => a.Id == s.AuditoriumId).Select(a => a.Name).First()))
            .SingleAsync(ct);

        var ticketRows = await db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .OrderBy(t => t.Row).ThenBy(t => t.Number)
            .Select(t => new { t.Id, t.SeatId, t.Row, t.Number, t.Status, t.PaidPrice, t.RefundId })
            .ToListAsync(ct);
        var refundRows = await db.Refunds.AsNoTracking()
            .Where(r => r.OrderId == orderId)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => new { r.Id, r.CreatedAt, r.Amount, r.Status, r.Reason })
            .ToListAsync(ct);

        DateTimeOffset? cancellableUntil = null;
        if (order.Status == OrderStatus.Paid && ticketRows.Any(t => t.Status == TicketStatus.Valid))
        {
            var deadline = screening.StartsAt - window;
            if (!CancelRules.IsTooLate(screening.StartsAt, clock.GetUtcNow(), window)
                && !await db.Screenings.AsNoTracking()
                    .AnyAsync(s => s.Id == order.ScreeningId && s.Status == ScreeningStatus.Cancelled, ct)
                && !await db.OutgoingEmails.AsNoTracking().ConfirmationInFlight(orderId).AnyAsync(ct))
            {
                cancellableUntil = deadline;
            }
        }

        var typeIds = order.Seats.Select(s => s.TicketTypeId).Distinct().ToList();
        var names = await db.TicketTypes.AsNoTracking()
            .Where(t => typeIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.NameIn(spanish), ct);

        return new OrderDto(
            order.Id,
            order.Status.ToString(),
            order.Amount,
            "EUR",
            screening,
            [.. order.Seats.Select(s => new SeatRefDto(s.SeatId, s.Row, s.Number))],
            order.RefundReason,
            order.Discount,
            order.CouponCode,
            [.. order.Seats.Select(s => new OrderLineDto(
                s.SeatId, s.Row, s.Number, names.GetValueOrDefault(s.TicketTypeId, ""), s.PaidPrice, s.ListPrice))],
            cancellableUntil,
            [.. ticketRows.Select(t => new OrderTicketDto(t.Id, t.SeatId, t.Row, t.Number, t.Status.ToString(), t.PaidPrice))],
            [.. refundRows.Select(r => new OrderRefundDto(
                r.Id, r.CreatedAt, r.Amount, r.Status.ToString(), r.Reason,
                [.. ticketRows.Where(t => t.RefundId == r.Id).Select(t => new RefundSeatDto(t.Row, t.Number))]))]);
    }
}
