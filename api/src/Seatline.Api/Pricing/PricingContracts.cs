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

public sealed record TicketTypeRequest(
    [Required, StringLength(40, MinimumLength = 1)] string Name,
    [StringLength(40)] string NameEs,
    [Range(0, 90)] int DiscountPercent,
    bool RequiresProof,
    [Range(0, int.MaxValue)] int SortOrder);
