using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Catalog;

public sealed record MovieDto(
    Guid Id, string Title, string Synopsis, int DurationMinutes, string AgeRating, string? PosterUrl);

public sealed record MovieRequest(
    [Required, StringLength(200, MinimumLength = 1)] string Title,
    [Required, StringLength(2000)] string Synopsis,
    [Range(1, 400)] int DurationMinutes,
    [Required, AllowedValues("TP", "7", "12", "16", "18")] string AgeRating,
    [Url] string? PosterUrl);

public sealed record SeatDto(Guid Id, string Row, int Number, string Kind);

public sealed record AuditoriumDto(
    Guid Id, string Name, int Rows, int SeatsPerRow, IReadOnlyList<SeatDto> Seats);
