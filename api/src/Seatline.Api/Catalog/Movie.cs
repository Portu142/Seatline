namespace Seatline.Api.Catalog;

public class Movie
{
    public Guid Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Synopsis { get; set; } = string.Empty;

    public int DurationMinutes { get; set; }

    public string AgeRating { get; set; } = string.Empty;

    public string? PosterUrl { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
