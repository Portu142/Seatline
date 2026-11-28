namespace Seatline.Api.Catalog;

public class Auditorium
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int Rows { get; set; }

    public int SeatsPerRow { get; set; }

    public List<Seat> Seats { get; set; } = [];
}
