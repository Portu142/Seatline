namespace Seatline.Api.Payments;

/// <summary>
/// Why a Paid order could not be cancelled (<see cref="PaymentEventHandler.CancelByCustomerAsync(Guid, Guid, IReadOnlyCollection{Guid}, CancellationToken)"/>). Sent to the web
/// as the problem's <c>reason</c> extension, except <see cref="NotFound"/>, which the controller answers with 404.
/// </summary>
public static class CancelRefusals
{
    /// <summary>No such order, or it belongs to another customer (internal: answered as 404, like <c>GET</c>).</summary>
    public const string NotFound = "not_found";

    /// <summary>The order is not Paid (never paid, or already cancelled or refunded).</summary>
    public const string NotPaid = "not_paid";

    /// <summary>The confirmation email is still Pending, or Failed and waiting for "no email, no charge".</summary>
    public const string Confirming = "confirming";

    /// <summary>The cancellation window before the screening's start has closed.</summary>
    public const string TooLate = "too_late";

    /// <summary>A selected ticket was already used at the door, or no Valid ticket is left to cancel.</summary>
    public const string TicketUsed = "ticket_used";

    /// <summary>A selected ticket was already cancelled by an earlier cancel.</summary>
    public const string AlreadyCancelled = "already_cancelled";

    /// <summary>A selected ticket is not one of the order's (internal: answered as 400).</summary>
    public const string UnknownTicket = "unknown_ticket";

    /// <summary>The screening was cancelled: the box office refund handles the order.</summary>
    public const string ScreeningCancelled = "screening_cancelled";

    /// <summary>The screening has started: the box office may no longer cancel the order (customers get <see cref="TooLate"/>).</summary>
    public const string ScreeningStarted = "screening_started";
}
