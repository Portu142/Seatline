namespace Seatline.Api.Payments;

public enum RefundStatus
{
    /// <summary>Recorded, not yet confirmed by the gateway; the sweeper resumes it.</summary>
    Pending,

    /// <summary>The gateway accepted it (or the amount was zero and nothing needed refunding).</summary>
    Refunded,
}

/// <summary>
/// One refund of part or all of an order: the unit of money movement. The gateway is called with this record's stored
/// <see cref="Amount"/> and <see cref="IdempotencyKey"/>, so a retry repeats the same request. Tickets and the
/// cancellation email point at it through their <c>RefundId</c>.
/// </summary>
public sealed class Refund
{
    public Guid Id { get; set; }

    public Guid OrderId { get; set; }

    public decimal Amount { get; set; }

    public string Reason { get; set; } = "";

    public RefundStatus Status { get; set; }

    /// <summary>Stored when the record is created and never recomputed: <see cref="KeyFor"/> for new records.</summary>
    public string IdempotencyKey { get; set; } = "";

    /// <summary>True when no ticket of the order was left outside a refund record once this one was made.</summary>
    public bool ClosesOrder { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public static string KeyFor(Guid refundId) => $"refund-{refundId}";
}
