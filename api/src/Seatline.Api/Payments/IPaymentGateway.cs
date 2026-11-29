namespace Seatline.Api.Payments;

public sealed record PaymentPage(string SessionId, string Url);

public enum ExpireOutcome
{
    Expired,
    AlreadyCompleted,
}

/// <summary>A gateway call that failed for a reason expected to clear by itself; the caller retries later.</summary>
public sealed class TransientPaymentException(string message, Exception inner) : Exception(message, inner);

public interface IPaymentGateway
{
    string Provider { get; }

    Task<PaymentPage> CreatePaymentPageAsync(Order order, string description, CancellationToken ct);

    Task<ExpireOutcome> ExpireAsync(string sessionId, CancellationToken ct);

    Task RefundAsync(string paymentId, string idempotencyKey, CancellationToken ct);
}
