using Microsoft.Extensions.Options;

namespace Seatline.Api.Payments;

/// <summary>Stand-in gateway used when no Stripe key is configured: nothing leaves the process.</summary>
public sealed class SimulatedPaymentGateway(IOptions<WebOptions> web, ILogger<SimulatedPaymentGateway> logger)
    : IPaymentGateway
{
    public string Provider => PaymentProviders.Simulated;

    public Task<PaymentPage> CreatePaymentPageAsync(Order order, string description, CancellationToken ct)
    {
        var baseUrl = web.Value.BaseUrl.TrimEnd('/');
        return Task.FromResult(new PaymentPage($"sim_{order.Id:N}", $"{baseUrl}/pay/simulated/{order.Id}"));
    }

    public Task<ExpireOutcome> ExpireAsync(string sessionId, CancellationToken ct) =>
        Task.FromResult(ExpireOutcome.Expired);

    public Task RefundAsync(string paymentId, decimal amount, string idempotencyKey, CancellationToken ct)
    {
        logger.LogInformation(
            "Simulated refund of {Amount} of payment {PaymentId} (key {IdempotencyKey})", amount, paymentId, idempotencyKey);
        return Task.CompletedTask;
    }
}
