using Seatline.Api.Payments;

namespace Seatline.Api.Tickets;

public enum TicketStatus
{
    Valid,
    Used,
    Cancelled,
}

/// <summary>
/// One admission for one seat of one screening, issued when its order becomes Paid. Row and number are copied from
/// the order's seat snapshot so a ticket reads on its own.
/// </summary>
public sealed class Ticket
{
    public Guid Id { get; set; }

    public Guid OrderId { get; set; }

    public Guid ScreeningId { get; set; }

    public Guid SeatId { get; set; }

    public string Row { get; set; } = "";

    public int Number { get; set; }

    public Guid TicketTypeId { get; set; }

    public decimal PaidPrice { get; set; }

    public TicketStatus Status { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public Guid? UsedByUserId { get; set; }

    /// <summary>The scan that admitted it, as identified by the phone; null when the phone sent no id.</summary>
    public Guid? UsedScanId { get; set; }

    /// <summary>
    /// The name the phone gave for who scanned it, when somebody else (<see cref="UsedByUserId"/>) sent the scan.
    /// </summary>
    public string? UsedReportedBy { get; set; }

    /// <summary>The refund record this ticket belongs to once it is cancelled (or covered by a refund); null otherwise.</summary>
    public Guid? RefundId { get; set; }

    /// <summary>One <see cref="TicketStatus.Valid"/> ticket per seat of the order (its <see cref="Order.Seats"/> must be loaded).</summary>
    public static IReadOnlyList<Ticket> IssueFor(Order order, DateTimeOffset now) =>
        [.. order.Seats
            .OrderBy(s => s.Row, StringComparer.Ordinal)
            .ThenBy(s => s.Number)
            .Select(seat => new Ticket
            {
                Id = Guid.CreateVersion7(now),
                OrderId = order.Id,
                ScreeningId = order.ScreeningId,
                SeatId = seat.SeatId,
                Row = seat.Row,
                Number = seat.Number,
                TicketTypeId = seat.TicketTypeId,
                PaidPrice = seat.PaidPrice,
                Status = TicketStatus.Valid,
                CreatedAt = now,
            })];
}
