namespace Seatline.Api.Payments;

public enum OrderStatus
{
    Pending,
    Paid,
    Expired,
    Refunding,
    Refunded,
}

public sealed class Order
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public Guid ScreeningId { get; set; }

    public Guid HoldId { get; set; }

    public decimal Amount { get; set; }

    public OrderStatus Status { get; set; }

    public string Provider { get; set; } = "";

    public string? ProviderSessionId { get; set; }

    /// <summary>Where the customer pays. Stored because a Stripe page address cannot be derived from the order.</summary>
    public string? PaymentUrl { get; set; }

    public string? ProviderPaymentId { get; set; }

    public string? RefundReason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? PaidAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public List<OrderSeat> Seats { get; set; } = [];
}

public static class RefundReasons
{
    public const string SeatsTaken = "seats_taken";
    public const string ScreeningCancelled = "screening_cancelled";
    public const string ScreeningStarted = "screening_started";
    public const string DuplicatePayment = "duplicate_payment";
}

public static class PaymentProviders
{
    public const string Stripe = "stripe";
    public const string Simulated = "simulated";
}
