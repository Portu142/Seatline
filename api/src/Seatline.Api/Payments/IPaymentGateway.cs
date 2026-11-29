namespace Seatline.Api.Payments;

public sealed record PaymentPage(string SessionId, string Url);

public enum ExpireOutcome
{
    Expired,
    AlreadyCompleted,
}

public interface IPaymentGateway
{
    string Provider { get; }

    Task<PaymentPage> CreatePaymentPageAsync(Order order, string description, CancellationToken ct);

    Task<ExpireOutcome> ExpireAsync(string sessionId, CancellationToken ct);

    Task RefundAsync(string paymentId, string idempotencyKey, CancellationToken ct);
}
