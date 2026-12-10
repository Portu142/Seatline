using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Pricing;

/// <summary>A tariff a customer can pick; the name is in the request language.</summary>
public sealed record TicketTypeDto(Guid Id, string Name, int DiscountPercent, bool RequiresProof, bool IsDefault);

public sealed record AdminTicketTypeDto(
    Guid Id,
    string Name,
    string NameEs,
    int DiscountPercent,
    bool RequiresProof,
    bool IsDefault,
    bool Active,
    int SortOrder);

/// <summary>The ticket type chosen for one held seat.</summary>
public sealed record SeatTypeChoice(Guid SeatId, Guid TicketTypeId);

/// <summary>
/// What to price: a type per seat (a held seat left out gets the default type; an empty or missing list prices every
/// seat with it) and an optional coupon code (blank means none; longer than <see cref="MaxCouponCodeLength"/> is a 400).
/// </summary>
public sealed record PricingRequest(
    IReadOnlyList<SeatTypeChoice>? Seats,
    [StringLength(PricingRequest.MaxCouponCodeLength)] string? CouponCode)
{
    /// <summary>Far above any real code; only bounds what a request can make the server normalize and look up.</summary>
    public const int MaxCouponCodeLength = 64;
}

public sealed record QuoteLineDto(
    Guid SeatId,
    string Row,
    int Number,
    Guid TicketTypeId,
    string TicketTypeName,
    decimal ListPrice,
    decimal PaidPrice);

/// <summary>
/// A price quote for a hold. <see cref="CouponCode"/> is the normalized code asked for (null when none);
/// <see cref="CouponRejection"/> is why it was not applied, one of <see cref="CouponRejections"/>.
/// </summary>
public sealed record QuoteDto(
    IReadOnlyList<QuoteLineDto> Lines,
    decimal Subtotal,
    decimal Discount,
    decimal Total,
    string? CouponCode,
    string? CouponRejection);

public sealed record TicketTypeRequest(
    [Required, StringLength(40, MinimumLength = 1)] string Name,
    [StringLength(40)] string NameEs,
    [Range(0, 90)] int DiscountPercent,
    bool RequiresProof,
    [Range(0, int.MaxValue)] int SortOrder);

/// <summary><see cref="Kind"/> is "Percent" or "Amount".</summary>
public sealed record AdminCouponDto(
    Guid Id,
    string Code,
    string Kind,
    decimal Value,
    int MaxUses,
    int Uses,
    DateOnly? ExpiresOn,
    bool Active);

public sealed record CouponRequest(
    [Required] string Code,
    [Required] string Kind,
    decimal Value,
    [Range(1, 100_000)] int MaxUses,
    DateOnly? ExpiresOn);
