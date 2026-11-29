namespace Seatline.Api.Reservations;

/// <summary>Outcome of <see cref="SeatReservationService.ConfirmHoldAsync"/>.</summary>
public enum ConfirmOutcome
{
    /// <summary>Every seat of the hold is now sold.</summary>
    Sold,

    /// <summary>The hold had already been sold (a repeated confirmation). Nothing changed.</summary>
    AlreadySold,

    /// <summary>The hold expired, was swept, released or replaced. Nothing was sold.</summary>
    Gone,

    /// <summary>The screening is cancelled or has already started. Nothing was sold.</summary>
    Closed,
}
