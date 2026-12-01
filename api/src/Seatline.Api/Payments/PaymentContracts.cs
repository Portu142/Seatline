using Seatline.Api.Reservations;

namespace Seatline.Api.Payments;

/// <summary>Optional checkout body: <see cref="Language"/> is "en" or "es"; anything else, or no body, means "en".</summary>
public sealed record CheckoutRequest(string? Language);

public sealed record CheckoutDto(Guid OrderId, string PaymentUrl);

public sealed record OrderScreeningDto(Guid Id, string MovieTitle, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary><see cref="Status"/> is the <see cref="OrderStatus"/> name; <see cref="RefundReason"/> one of <see cref="RefundReasons"/>.</summary>
public sealed record OrderDto(
    Guid Id,
    string Status,
    decimal Amount,
    string Currency,
    OrderScreeningDto Screening,
    IReadOnlyList<SeatRefDto> Seats,
    string? RefundReason);

/// <summary>The caller's live hold on a screening and, once they pressed Pay, its pending order.</summary>
public sealed record MyHoldDto(
    Guid HoldId,
    IReadOnlyList<SeatRefDto> Seats,
    DateTimeOffset ExpiresAt,
    Guid? PendingOrderId,
    string? PendingPaymentUrl);
