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

    /// <summary>
    /// Refunds <paramref name="amount"/> (euros) of the payment; repeating the same key must not refund twice. The key is
    /// the stored <see cref="Refund.IdempotencyKey"/> and identifies the refund record, so a gateway may use it to
    /// recognise a refund it already made even after the provider has forgotten the key.
    /// </summary>
    Task RefundAsync(string paymentId, decimal amount, string idempotencyKey, CancellationToken ct);
}
