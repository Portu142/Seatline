using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Catalog;

public sealed record MovieDto(
    Guid Id, string Title, string Synopsis, int DurationMinutes, string AgeRating, string? PosterUrl);

public sealed record MovieRequest(
    [Required, StringLength(200, MinimumLength = 1)] string Title,
    [Required, StringLength(2000)] string Synopsis,
    [Range(1, 400)] int DurationMinutes,
    [Required, AllowedValues("TP", "7", "12", "16", "18")] string AgeRating,
    [StringLength(500)] string? PosterUrl);

public sealed record SeatDto(Guid Id, string Row, int Number, string Kind);

public sealed record AuditoriumDto(
    Guid Id, string Name, int Rows, int SeatsPerRow, IReadOnlyList<SeatDto> Seats);

public sealed record ScreeningDto(
    Guid Id,
    Guid MovieId,
    string MovieTitle,
    Guid AuditoriumId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal Price,
    string Status);

/// <summary>One screening with its film's details, for the screening page.</summary>
public sealed record ScreeningDetailDto(
    Guid Id,
    Guid MovieId,
    string MovieTitle,
    string Synopsis,
    int DurationMinutes,
    string AgeRating,
    string? PosterUrl,
    Guid AuditoriumId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal Price,
    string Status);

public sealed record AdminScreeningDto(
    Guid Id,
    Guid MovieId,
    string MovieTitle,
    Guid AuditoriumId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal Price,
    string Status,
    int HeldSeats,
    int SoldSeats);

public sealed record CreateScreeningRequest(
    Guid MovieId,
    Guid AuditoriumId,
    DateTimeOffset StartsAt,
    [Range(typeof(decimal), "0.50", "50.00")] decimal Price);
