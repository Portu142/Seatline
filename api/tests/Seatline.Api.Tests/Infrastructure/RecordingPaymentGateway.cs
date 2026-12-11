using System.Collections.Concurrent;
using Seatline.Api.Payments;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>
/// Test double for <see cref="IPaymentGateway"/>: behaves like the simulated gateway and records every call.
/// Thread-safe, because tests run payments in parallel through it.
/// </summary>
public sealed class RecordingPaymentGateway : IPaymentGateway
{
    private const string BaseUrl = "http://localhost:4173";

    private readonly ConcurrentQueue<CreatedPage> _created = new();
    private readonly ConcurrentQueue<string> _expired = new();
    private readonly ConcurrentQueue<RecordedRefund> _refunds = new();
    private int _failNextRefund;
    private int _failNextRefundTransiently;
    private int _expireAlreadyCompleted;

    public sealed record CreatedPage(Guid OrderId, Guid ScreeningId, decimal Amount, string Description);

    public sealed record RecordedRefund(string PaymentId, decimal Amount, string IdempotencyKey);

    public string Provider => PaymentProviders.Simulated;

    public IReadOnlyList<CreatedPage> Created => [.. _created];

    public IReadOnlyList<string> Expired => [.. _expired];

    public IReadOnlyList<RecordedRefund> Refunds => [.. _refunds];

    /// <summary>When true, the next <see cref="RefundAsync"/> throws (then the flag resets).</summary>
    public bool FailNextRefund
    {
        get => Volatile.Read(ref _failNextRefund) == 1;
        set => Volatile.Write(ref _failNextRefund, value ? 1 : 0);
    }

    /// <summary>
    /// When true, the next <see cref="RefundAsync"/> throws a <see cref="TransientPaymentException"/> (then the flag
    /// resets).
    /// </summary>
    public bool FailNextRefundTransiently
    {
        get => Volatile.Read(ref _failNextRefundTransiently) == 1;
        set => Volatile.Write(ref _failNextRefundTransiently, value ? 1 : 0);
    }

    /// <summary>When true, <see cref="ExpireAsync"/> answers <see cref="ExpireOutcome.AlreadyCompleted"/> (stays set).</summary>
    public bool ExpireReturnsAlreadyCompleted
    {
        get => Volatile.Read(ref _expireAlreadyCompleted) == 1;
        set => Volatile.Write(ref _expireAlreadyCompleted, value ? 1 : 0);
    }

    public Task<PaymentPage> CreatePaymentPageAsync(Order order, string description, CancellationToken ct)
    {
        _created.Enqueue(new CreatedPage(order.Id, order.ScreeningId, order.Amount, description));
        return Task.FromResult(new PaymentPage($"sim_{order.Id:N}", $"{BaseUrl}/pay/simulated/{order.Id}"));
    }

    public Task<ExpireOutcome> ExpireAsync(string sessionId, CancellationToken ct)
    {
        _expired.Enqueue(sessionId);
        return Task.FromResult(ExpireReturnsAlreadyCompleted ? ExpireOutcome.AlreadyCompleted : ExpireOutcome.Expired);
    }

    public Task RefundAsync(string paymentId, decimal amount, string idempotencyKey, CancellationToken ct)
    {
        _refunds.Enqueue(new RecordedRefund(paymentId, amount, idempotencyKey));
        if (Interlocked.Exchange(ref _failNextRefund, 0) == 1)
        {
            throw new InvalidOperationException("Refund failed (test double).");
        }

        if (Interlocked.Exchange(ref _failNextRefundTransiently, 0) == 1)
        {
            throw new TransientPaymentException(
                "Refund must wait (test double).", new InvalidOperationException("Busy (test double)."));
        }

        return Task.CompletedTask;
    }
}
