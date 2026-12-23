namespace Seatline.Api.Sales;

/// <summary>
/// How often each seat sold over an inclusive range of cinema days: the halls with Scheduled screenings in it, in
/// natural order, and the seats of one of them (null when there is none).
/// </summary>
public sealed record SeatSalesDto(
    DateOnly From, DateOnly To, IReadOnlyList<SeatSalesHallDto> Halls, HallSeatSalesDto? Hall);

/// <summary>A hall with its stored name and its Scheduled screenings in the range.</summary>
public sealed record SeatSalesHallDto(Guid Id, string Name, int Screenings);

/// <summary>Every seat of a hall, by line and column; <c>Screenings</c> is what each seat's figure is a share of.</summary>
public sealed record HallSeatSalesDto(
    Guid Id, int Lines, int Columns, int Screenings, IReadOnlyList<SeatSalesSeatDto> Seats);

/// <summary>A seat and the number of those screenings it was sold in.</summary>
public sealed record SeatSalesSeatDto(Guid Id, string Row, int Number, int Line, int Column, string Kind, int Sold);
