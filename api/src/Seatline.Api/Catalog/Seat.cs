namespace Seatline.Api.Catalog;

public enum SeatKind
{
    Standard,
    Accessible,
}

public class Seat
{
    public Guid Id { get; set; }

    public Guid AuditoriumId { get; set; }

    /// <summary>Single letter, A to J.</summary>
    public string Row { get; set; } = string.Empty;

    public int Number { get; set; }

    public SeatKind Kind { get; set; }
}
