using System.ComponentModel.DataAnnotations;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;

namespace Seatline.Api.Payments;

/// <summary>
/// Optional checkout body: <see cref="Language"/> is "en" or "es" (anything else, or no body, means "en");
/// <see cref="Seats"/> and <see cref="CouponCode"/> choose what to buy exactly as in a <see cref="PricingRequest"/>
/// (a held seat left out gets the default type; a blank code means no coupon). The server prices it; a client never
/// sends a price.
/// </summary>
public sealed record CheckoutRequest(
    string? Language,
    IReadOnlyList<SeatTypeChoice>? Seats = null,
    [StringLength(PricingRequest.MaxCouponCodeLength)] string? CouponCode = null);

public sealed record CheckoutDto(Guid OrderId, string PaymentUrl);

public sealed record OrderScreeningDto(Guid Id, string MovieTitle, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>
/// <see cref="Status"/> is the <see cref="OrderStatus"/> name; <see cref="RefundReason"/> one of <see cref="RefundReasons"/>.
/// <see cref="Discount"/> is the coupon's share (with its <see cref="CouponCode"/>); <see cref="Lines"/> list the seats
/// in seat order, their prices adding up to <see cref="Amount"/>.
/// </summary>
public sealed record OrderDto(
    Guid Id,
    string Status,
    decimal Amount,
    string Currency,
    OrderScreeningDto Screening,
    IReadOnlyList<SeatRefDto> Seats,
    string? RefundReason,
    decimal Discount = 0,
    string? CouponCode = null,
    IReadOnlyList<OrderLineDto>? Lines = null,
    DateTimeOffset? CancellableUntil = null);

/// <summary>One seat of an order: its ticket type (named in the request language) and what it costs after the coupon.</summary>
/// <summary>
/// One seat of an order. <c>Price</c> is what the seat paid after the coupon's share; <c>ListPrice</c> is the price
/// before the coupon, so the lines' list prices add up to the subtotal and subtotal − discount = amount.
/// </summary>
public sealed record OrderLineDto(
    Guid SeatId, string Row, int Number, string TicketTypeName, decimal Price, decimal ListPrice = 0);

/// <summary>The caller's live hold on a screening and, once they pressed Pay, its pending order.</summary>
public sealed record MyHoldDto(
    Guid HoldId,
    IReadOnlyList<SeatRefDto> Seats,
    DateTimeOffset ExpiresAt,
    Guid? PendingOrderId,
    string? PendingPaymentUrl);
