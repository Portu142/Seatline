namespace Seatline.Api.Catalog;

public class Auditorium
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Lines of the plan, front to back, empty ones included.</summary>
    public int Lines { get; set; }

    /// <summary>Columns of the plan, aisles included.</summary>
    public int Columns { get; set; }

    /// <summary>The number of seats. Every write of the seats writes it too.</summary>
    public int Capacity { get; set; }

    public bool Active { get; set; } = true;

    public List<Seat> Seats { get; set; } = [];
}
