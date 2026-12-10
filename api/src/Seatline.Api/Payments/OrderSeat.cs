namespace Seatline.Api.Payments;

/// <summary>Snapshot of a seat bought by an order (row and number are kept so the order reads on its own).</summary>
public sealed class OrderSeat
{
    public Guid OrderId { get; set; }

    public Guid SeatId { get; set; }

    public string Row { get; set; } = "";

    public int Number { get; set; }

    public Guid TicketTypeId { get; set; }

    /// <summary>The seat's price under its ticket type, before any coupon.</summary>
    public decimal ListPrice { get; set; }

    /// <summary>What this seat finally costs: the list price minus its share of the coupon.</summary>
    public decimal PaidPrice { get; set; }
}
