namespace Seatline.Api.Sales;

/// <summary>
/// Box office figures of one screening: <c>TicketsSold</c> counts Valid and Used tickets of Paid orders and
/// <c>Revenue</c> is those tickets at the screening price. <c>Capacity</c> is the hall's seat count. The counter
/// figures are the part of the two totals sold at the box office.
/// </summary>
public sealed record ScreeningSalesDto(
    Guid ScreeningId,
    string MovieTitle,
    DateTimeOffset StartsAt,
    string HallName,
    int Capacity,
    int TicketsSold,
    decimal Revenue,
    int CounterTicketsSold,
    decimal CounterRevenue);

/// <summary>Sales of a cinema day over its Scheduled screenings. <c>Capacity</c> is the sum of their capacities.</summary>
public sealed record DaySalesDto(
    DateOnly Date,
    int TicketsSold,
    decimal Revenue,
    int Capacity,
    IReadOnlyList<ScreeningSalesDto> Screenings,
    int CounterTicketsSold,
    decimal CounterRevenue);
