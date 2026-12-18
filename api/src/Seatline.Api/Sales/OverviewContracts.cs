namespace Seatline.Api.Sales;

/// <summary>
/// Sales of an inclusive range of cinema days: the totals, the totals of the previous range of the same length, one
/// entry per day, per film and per weekday and time band.
/// </summary>
public sealed record OverviewDto(
    DateOnly From,
    DateOnly To,
    PeriodTotalsDto Totals,
    PeriodTotalsDto Previous,
    IReadOnlyList<OverviewDayDto> Days,
    IReadOnlyList<OverviewMovieDto> Movies,
    IReadOnlyList<OverviewSlotDto> Slots);

/// <summary>Totals over Scheduled screenings; <c>Capacity</c> is the sum of their seat counts.</summary>
public sealed record PeriodTotalsDto(
    decimal Revenue, int Tickets, int Capacity, int Screenings, decimal CounterRevenue, int CounterTickets);

/// <summary>One cinema day; <c>WebRevenue</c> excludes the counter's.</summary>
public sealed record OverviewDayDto(DateOnly Date, decimal WebRevenue, decimal CounterRevenue, int Tickets, int Capacity);

/// <summary>A film with Scheduled screenings in the range, fullest first.</summary>
public sealed record OverviewMovieDto(Guid MovieId, string Title, int Tickets, int Capacity, decimal Revenue);

/// <summary>
/// Screenings at a weekday (1 Monday to 7 Sunday) and time band (0 before 17:00, 1 from 17:00, 2 from 20:00,
/// 3 from 22:30, by local start time).
/// </summary>
public sealed record OverviewSlotDto(int Weekday, int Band, int Tickets, int Capacity, int Screenings);
