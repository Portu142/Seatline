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

    /// <summary>Single letter, A to T.</summary>
    public string Row { get; set; } = string.Empty;

    public int Number { get; set; }

    /// <summary>Line of the hall's plan, from 0 at the front.</summary>
    public int Line { get; set; }

    /// <summary>Column of the hall's plan, from 0 at the left, facing the screen.</summary>
    public int Column { get; set; }

    public SeatKind Kind { get; set; }
}
