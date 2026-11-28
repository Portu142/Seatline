using Seatline.Api.Catalog;

namespace Seatline.Api.Reservations;

public enum ReservationStatus
{
    Held,
    Sold,
}

public class SeatReservation
{
    public Guid Id { get; set; }

    public Guid ScreeningId { get; set; }

    public Guid SeatId { get; set; }

    public Seat Seat { get; set; } = null!;

    public Guid UserId { get; set; }

    /// <summary>Groups the seats taken together in one hold.</summary>
    public Guid HoldId { get; set; }

    public ReservationStatus Status { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
