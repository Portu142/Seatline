namespace Seatline.Api.Reservations;

/// <summary>Outcome of <see cref="SeatReservationService.SellDirectAsync"/>.</summary>
public enum DirectSaleOutcome
{
    /// <summary>Every requested seat is now sold.</summary>
    Sold,

    /// <summary>At least one seat is sold or held by someone else. Nothing changed.</summary>
    SeatsTaken,

    /// <summary>The screening is cancelled (or no longer exists). Nothing changed.</summary>
    ScreeningCancelled,

    /// <summary>The screening has already started. Nothing changed.</summary>
    ScreeningStarted,
}
