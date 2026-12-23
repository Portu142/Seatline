namespace Seatline.Api.Catalog;

/// <summary>Hall 1: 10 rows (A-J) of 20 seats around a central aisle, with four accessible seats in row J.</summary>
public static class HallLayout
{
    public const string Name = "Hall 1";

    /// <summary>Rows and seats per row, for code that addresses Hall 1's seats by name. Its size is in <see cref="Plan"/>.</summary>
    public const int Rows = 10;
    public const int SeatsPerRow = 20;

    public static readonly Guid AuditoriumId = Guid.Parse("5ea7a000-0000-0000-0000-000000000001");

    public static readonly HallPlan Plan = HallPlan.TryParse(
        [.. Enumerable.Repeat("SSSSSSSSSS_SSSSSSSSSS", 9), "AASSSSSSSS_SSSSSSSSAA"], out var plan, out var error)
        ? plan
        : throw new InvalidOperationException(error);

    /// <summary>Deterministic id so seed data and tests can address a seat without a lookup. Row A is 1.</summary>
    public static Guid SeatId(string row, int number)
    {
        var rowIndex = row[0] - 'A' + 1;
        return Guid.Parse($"5ea70000-0000-0000-0000-{rowIndex:D6}{number:D6}");
    }

    public static IReadOnlyList<Seat> Seats() =>
    [
        .. Plan.Seats.Select(seat => new Seat
        {
            Id = SeatId(seat.Row, seat.Number),
            AuditoriumId = AuditoriumId,
            Row = seat.Row,
            Number = seat.Number,
            Line = seat.Line,
            Column = seat.Column,
            Kind = seat.Kind,
        }),
    ];
}
