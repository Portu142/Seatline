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

    /// <summary>The customer's account; null for a counter order, which has no customer.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The staff member who sold a counter order; null for online orders.</summary>
    public Guid? SoldById { get; set; }

    /// <summary>How a counter order was paid (<see cref="PaymentMethods"/>); null for online orders.</summary>
    public string? PaymentMethod { get; set; }

    /// <summary>The address given at the counter for the tickets; null when none was asked for or for online orders.</summary>
    public string? CustomerEmail { get; set; }

    public Guid ScreeningId { get; set; }

    public Guid HoldId { get; set; }

    /// <summary>What the customer pays: the sum of the seats' paid prices.</summary>
    public decimal Amount { get; set; }

    public Guid? CouponId { get; set; }

    /// <summary>The coupon's share of the price; <c>Amount = sum of list prices - Discount</c>.</summary>
    public decimal Discount { get; set; }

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

    /// <summary>The purchase language (<see cref="OrderLanguages"/>), used by the email and the PDF. Updated while
    /// Pending, final once Paid.</summary>
    public string Language { get; set; } = OrderLanguages.English;

    public List<OrderSeat> Seats { get; set; } = [];

    public bool IsCounter => Provider == PaymentProviders.Counter;
}

public static class OrderLanguages
{
    public const string English = "en";
    public const string Spanish = "es";

    /// <summary>"es" (any case, surrounding spaces ignored) is Spanish; anything else, or nothing, is English.</summary>
    public static string Normalize(string? language) =>
        string.Equals(language?.Trim(), Spanish, StringComparison.OrdinalIgnoreCase) ? Spanish : English;
}

public static class RefundReasons
{
    public const string SeatsTaken = "seats_taken";
    public const string ScreeningCancelled = "screening_cancelled";
    public const string ScreeningStarted = "screening_started";
    public const string DuplicatePayment = "duplicate_payment";
    public const string EmailUndeliverable = "email_undeliverable";
    public const string CustomerCancelled = "customer_cancelled";
    public const string BoxOfficeCancelled = "box_office_cancelled";
}

public static class PaymentProviders
{
    public const string Stripe = "stripe";
    public const string Simulated = "simulated";
    public const string Counter = "counter";
}

public static class PaymentMethods
{
    public const string Cash = "cash";
    public const string Card = "card";

    public static bool IsValid(string? method) => method is Cash or Card;
}
