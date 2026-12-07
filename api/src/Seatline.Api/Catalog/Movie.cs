namespace Seatline.Api.Catalog;

public class Movie
{
    public Guid Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Synopsis { get; set; } = string.Empty;

    /// <summary>Spanish title; null shows <see cref="Title"/> to Spanish speakers too.</summary>
    public string? TitleEs { get; set; }

    /// <summary>Spanish synopsis; null shows <see cref="Synopsis"/> to Spanish speakers too.</summary>
    public string? SynopsisEs { get; set; }

    public int DurationMinutes { get; set; }

    public string AgeRating { get; set; } = string.Empty;

    public string? PosterUrl { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The title to show in the given language (Spanish falls back to the original title).</summary>
    public string TitleIn(bool spanish) => spanish ? TitleEs ?? Title : Title;
}
