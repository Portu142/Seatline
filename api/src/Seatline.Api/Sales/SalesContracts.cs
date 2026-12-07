namespace Seatline.Api.Sales;

/// <summary>
/// Box office figures of one screening: <c>TicketsSold</c> counts Valid and Used tickets of Paid orders and
/// <c>Revenue</c> is those tickets at the screening price. <c>Capacity</c> is the hall's seat count.
/// </summary>
public sealed record ScreeningSalesDto(
    Guid ScreeningId,
    string MovieTitle,
    DateTimeOffset StartsAt,
    int Capacity,
    int TicketsSold,
    decimal Revenue);

/// <summary>Sales of a cinema day over its Scheduled screenings. <c>Capacity</c> is the sum of their capacities.</summary>
public sealed record DaySalesDto(
    DateOnly Date,
    int TicketsSold,
    decimal Revenue,
    int Capacity,
    IReadOnlyList<ScreeningSalesDto> Screenings);
