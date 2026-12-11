using Seatline.Api.Catalog;
using Seatline.Api.Emails;

namespace Seatline.Api.Payments;

/// <summary>
/// The pieces of "may the customer cancel this order" shared by the cancel itself
/// (<see cref="PaymentEventHandler.CancelByCustomerAsync"/>) and <see cref="OrderDto.CancellableUntil"/>, so the
/// button is never shown for a cancel that would be refused.
/// </summary>
public static class CancelRules
{
    /// <summary>The window has closed. The deadline is inclusive: exactly <c>startsAt - window</c> is still allowed.</summary>
    public static bool IsTooLate(DateTimeOffset startsAt, DateTimeOffset now, TimeSpan window) =>
        now > startsAt - window;

    /// <summary>
    /// Why the box office may not cancel an order of a screening in this state: it was cancelled (the screening
    /// refund handles its orders) or it has started (<c>now &gt;= startsAt</c>; there is no cancellation window). Null
    /// when allowed. The same rule serves the cancel itself and the admin search's <c>cancellable</c> flag.
    /// </summary>
    public static string? BoxOfficeRefusal(ScreeningStatus status, DateTimeOffset startsAt, DateTimeOffset now) =>
        status == ScreeningStatus.Cancelled ? CancelRefusals.ScreeningCancelled
        : now >= startsAt ? CancelRefusals.ScreeningStarted
        : null;

    /// <summary>
    /// The order's confirmation email is still in flight: Pending, or Failed and waiting for "no email, no charge".
    /// An order with no confirmation row is not.
    /// </summary>
    public static IQueryable<OutgoingEmail> ConfirmationInFlight(this IQueryable<OutgoingEmail> emails, Guid orderId) =>
        emails.Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation
            && (e.Status == OutgoingEmailStatus.Pending || e.Status == OutgoingEmailStatus.Failed));
}
