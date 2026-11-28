namespace Seatline.Api.Catalog;

public enum ScreeningStatus
{
    Scheduled,
    Cancelled,
}

public class Screening
{
    public Guid Id { get; set; }

    public Guid MovieId { get; set; }

    public Movie Movie { get; set; } = null!;

    public Guid AuditoriumId { get; set; }

    public DateTimeOffset StartsAt { get; set; }

    public DateTimeOffset EndsAt { get; set; }

    public decimal Price { get; set; }

    public ScreeningStatus Status { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
