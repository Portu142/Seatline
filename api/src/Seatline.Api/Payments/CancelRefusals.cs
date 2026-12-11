namespace Seatline.Api.Payments;

/// <summary>
/// Why a Paid order could not be cancelled (<see cref="PaymentEventHandler.CancelByCustomerAsync"/>). Sent to the web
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

    /// <summary>A ticket of the order was already used at the door.</summary>
    public const string TicketUsed = "ticket_used";

    /// <summary>The screening was cancelled: the box office refund handles the order.</summary>
    public const string ScreeningCancelled = "screening_cancelled";

    /// <summary>The screening has started: the box office may no longer cancel the order (customers get <see cref="TooLate"/>).</summary>
    public const string ScreeningStarted = "screening_started";
}
