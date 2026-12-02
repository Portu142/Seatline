namespace Seatline.Api.Emails;

/// <summary>
/// Told when an order's confirmation email ends <see cref="OutgoingEmailStatus.Failed"/> ("no email, no charge":
/// the order is cancelled and refunded). Must be idempotent.
/// </summary>
public interface IEmailUndeliverableHandler
{
    Task HandleEmailUndeliverableAsync(Guid orderId, CancellationToken ct);
}

/// <summary>Placeholder until the refund side exists: it only logs. Replaced by the PaymentEventHandler-backed one.</summary>
public sealed partial class LoggingEmailUndeliverableHandler(ILogger<LoggingEmailUndeliverableHandler> logger)
    : IEmailUndeliverableHandler
{
    public Task HandleEmailUndeliverableAsync(Guid orderId, CancellationToken ct)
    {
        LogUndeliverable(logger, orderId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The confirmation email of order {OrderId} could not be delivered; no refund handler is registered yet")]
    private static partial void LogUndeliverable(ILogger logger, Guid orderId);
}
