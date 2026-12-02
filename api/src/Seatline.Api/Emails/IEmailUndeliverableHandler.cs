namespace Seatline.Api.Emails;

/// <summary>
/// Told when an order's confirmation email ends <see cref="OutgoingEmailStatus.Failed"/> ("no email, no charge":
/// the order is cancelled and refunded). Must be idempotent. Implemented by
/// <see cref="Payments.PaymentEventHandler"/>; the sweeper also calls it for Paid orders whose email is Failed, in
/// case this report itself failed.
/// </summary>
public interface IEmailUndeliverableHandler
{
    Task HandleEmailUndeliverableAsync(Guid orderId, CancellationToken ct);
}
