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

/// <summary>
/// Optional body of the cancel endpoints: the tickets to cancel. No body, no <see cref="TicketIds"/> or an empty list
/// cancels every remaining Valid ticket; duplicates count once. At most <see cref="HoldOptions.MaxSeatsLimit"/>, the
/// most seats an order can have.
/// </summary>
public sealed record CancelOrderRequest([MaxLength(HoldOptions.MaxSeatsLimit)] IReadOnlyList<Guid>? TicketIds);

public sealed record CheckoutDto(Guid OrderId, string PaymentUrl);

/// <summary><see cref="HallName"/> is the hall's name as stored; a page shows it in its language.</summary>
public sealed record OrderScreeningDto(
    Guid Id, string MovieTitle, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string HallName);

/// <summary>
/// <see cref="Status"/> is the <see cref="OrderStatus"/> name; <see cref="RefundReason"/> one of <see cref="RefundReasons"/>.
/// <see cref="Discount"/> is the coupon's share (with its <see cref="CouponCode"/>); <see cref="Lines"/> list the seats
/// in seat order, their prices adding up to <see cref="Amount"/>. <see cref="Tickets"/> are the order's tickets in seat
/// order and <see cref="Refunds"/> its refund records by creation time.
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
    DateTimeOffset? CancellableUntil = null,
    IReadOnlyList<OrderTicketDto>? Tickets = null,
    IReadOnlyList<OrderRefundDto>? Refunds = null);

/// <summary>One ticket of an order: <c>Status</c> is the <see cref="Tickets.TicketStatus"/> name, <c>Price</c> what the seat paid.</summary>
public sealed record OrderTicketDto(Guid Id, Guid SeatId, string Row, int Number, string Status, decimal Price);

public sealed record RefundSeatDto(string Row, int Number);

/// <summary>
/// One refund record of an order. <c>Status</c> is the <see cref="RefundStatus"/> name, <c>Reason</c> one of
/// <see cref="RefundReasons"/>; <c>Seats</c> are the tickets it covers (none for a refund made at payment time).
/// </summary>
public sealed record OrderRefundDto(
    Guid Id, DateTimeOffset CreatedAt, decimal Amount, string Status, string Reason, IReadOnlyList<RefundSeatDto> Seats);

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
