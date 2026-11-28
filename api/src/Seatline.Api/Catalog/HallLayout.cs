namespace Seatline.Api.Catalog;

/// <summary>The demo auditorium: 10 rows (A-J) of 20 seats, with four accessible seats in row J.</summary>
public static class HallLayout
{
    public const string Name = "Hall 1";
    public const int Rows = 10;
    public const int SeatsPerRow = 20;

    public static readonly Guid AuditoriumId = Guid.Parse("5ea7a000-0000-0000-0000-000000000001");

    private static readonly HashSet<string> AccessibleSeats = ["J1", "J2", "J19", "J20"];

    /// <summary>Deterministic id so seed data and tests can address a seat without a lookup. Row A is 1.</summary>
    public static Guid SeatId(string row, int number)
    {
        var rowIndex = row[0] - 'A' + 1;
        return Guid.Parse($"5ea70000-0000-0000-0000-{rowIndex:D6}{number:D6}");
    }

    public static IReadOnlyList<Seat> Seats()
    {
        var seats = new List<Seat>(Rows * SeatsPerRow);
        for (var r = 0; r < Rows; r++)
        {
            var row = ((char)('A' + r)).ToString();
            for (var number = 1; number <= SeatsPerRow; number++)
            {
                seats.Add(new Seat
                {
                    Id = SeatId(row, number),
                    AuditoriumId = AuditoriumId,
                    Row = row,
                    Number = number,
                    Kind = AccessibleSeats.Contains(row + number) ? SeatKind.Accessible : SeatKind.Standard,
                });
            }
        }

        return seats;
    }
}
