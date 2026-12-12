using System.ComponentModel.DataAnnotations;
using Seatline.Api.Controllers;
using Seatline.Api.Pricing;

namespace Seatline.Api.Payments;

/// <summary>
/// A counter sale of the caller's own hold. <see cref="Seats"/> and <see cref="CouponCode"/> choose what to sell exactly
/// as in a checkout (a held seat left out gets the default type; a blank code means no coupon); the server prices it.
/// <see cref="PaymentMethod"/> is one of <see cref="PaymentMethods"/>. <see cref="Email"/> is optional (blank means
/// none): the tickets are emailed there, in <see cref="Language"/> ("en" or "es"; anything else means "en").
/// </summary>
public sealed record CounterSaleRequest(
    Guid HoldId,
    IReadOnlyList<SeatTypeChoice>? Seats,
    [StringLength(PricingRequest.MaxCouponCodeLength)] string? CouponCode,
    string PaymentMethod,
    string? Email,
    string? Language);

/// <summary>What a counter sale of the hold would cost; answered with the same <see cref="QuoteDto"/> as the hold quote.</summary>
public sealed record CounterQuoteRequest(
    Guid HoldId,
    IReadOnlyList<SeatTypeChoice>? Seats,
    [StringLength(PricingRequest.MaxCouponCodeLength)] string? CouponCode);

/// <summary>A completed counter sale: the order, its purchase code (<see cref="OrderCode"/>), what was charged and the seats.</summary>
public sealed record CounterSaleDto(Guid OrderId, string Code, decimal Total, IReadOnlyList<AdminOrderSeatDto> Seats);

/// <summary>Outcome of <see cref="CounterSaleService.SellAsync"/>.</summary>
public abstract record CounterSaleResult
{
    private CounterSaleResult()
    {
    }

    /// <summary>The order is Paid with its tickets issued.</summary>
    public sealed record Sold(Order Order) : CounterSaleResult;

    /// <summary>No live hold of the caller with that id (missing, someone else's, or expired and empty).</summary>
    public sealed record NotFound : CounterSaleResult;

    /// <summary>The screening no longer sells seats; <see cref="Code"/> is <c>screening_started</c> or <c>screening_cancelled</c>.</summary>
    public sealed record Closed(string Code) : CounterSaleResult;

    /// <summary>The seats could not be sold (taken meanwhile); nothing was sold.</summary>
    public sealed record SeatsTaken : CounterSaleResult;

    /// <summary>The coupon cannot be used; <see cref="Reason"/> is one of <see cref="CouponRejections"/>. Nothing was created.</summary>
    public sealed record CouponRejected(string Reason) : CounterSaleResult;

    /// <summary>
    /// A field of the request is not valid: <c>paymentMethod</c>, <c>email</c>, <c>seats</c> (a seat not in the hold or
    /// listed twice) or <c>ticketType</c> (a type that does not exist or is not active). Nothing was created.
    /// </summary>
    public sealed record Invalid(string Field) : CounterSaleResult;
}
