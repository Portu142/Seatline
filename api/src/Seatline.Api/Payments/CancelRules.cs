using Seatline.Api.Catalog;
using Seatline.Api.Emails;

namespace Seatline.Api.Payments;

/// <summary>
/// The pieces of "may this order be cancelled" shared by the cancels themselves
/// (<see cref="PaymentEventHandler.CancelByCustomerAsync(Guid, Guid, IReadOnlyCollection{Guid}, CancellationToken)"/>,
/// <see cref="PaymentEventHandler.CancelByBoxOfficeAsync(Guid, IReadOnlyCollection{Guid}?, ActivityActor, CancellationToken)"/>)
/// and what they show: <see cref="OrderDto.CancellableUntil"/> for the customer and the admin search's
/// <c>cancellable</c> for the box office, so a button is never shown for a cancel that would be refused.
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

    /// <summary>The time-change notices not sent yet (Pending). A move replaces them, a whole-order cancel withdraws them.</summary>
    public static IQueryable<OutgoingEmail> PendingNotices(this IQueryable<OutgoingEmail> emails) =>
        emails.Where(e => e.Kind == OutgoingEmailKind.Rescheduled && e.Status == OutgoingEmailStatus.Pending);
}
