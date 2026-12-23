using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Catalog;

/// <summary>A catalog entry with both languages: Title and Synopsis are the original (English) texts.</summary>
public sealed record MovieDto(
    Guid Id,
    string Title,
    string Synopsis,
    int DurationMinutes,
    string AgeRating,
    string? PosterUrl,
    string? TitleEs,
    string? SynopsisEs);

public sealed record MovieRequest(
    [Required, StringLength(200, MinimumLength = 1)] string Title,
    [Required, StringLength(2000)] string Synopsis,
    [Range(1, 400)] int DurationMinutes,
    [Required, AllowedValues("TP", "7", "12", "16", "18")] string AgeRating,
    [StringLength(500)] string? PosterUrl,
    [StringLength(200)] string? TitleEs = null,
    [StringLength(2000)] string? SynopsisEs = null);

public sealed record SeatDto(Guid Id, string Row, int Number, int Line, int Column, string Kind);

public sealed record AuditoriumDto(
    Guid Id, string Name, int Lines, int Columns, int Capacity, bool Active, IReadOnlyList<SeatDto> Seats);

public sealed record ScreeningDto(
    Guid Id,
    Guid MovieId,
    string MovieTitle,
    Guid AuditoriumId,
    string HallName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal Price,
    string Status,
    bool IsSpectatorDay = false);

/// <summary>A screening as <see cref="ScreeningDto"/>, as answered by an edit, plus how many time-change notices it wrote.</summary>
public sealed record UpdatedScreeningDto(
    Guid Id,
    Guid MovieId,
    string MovieTitle,
    Guid AuditoriumId,
    string HallName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal Price,
    string Status,
    bool IsSpectatorDay,
    int Notified);

/// <summary>The counter orders a cancelled screening refunds: how many, and what staff give back, by payment method.</summary>
public sealed record CounterRefundsDto(int Purchases, decimal Cash, decimal Card);

/// <summary>A screening as <see cref="ScreeningDto"/>, as answered by the box office's cancel, plus its counter refunds.</summary>
public sealed record CancelledScreeningDto(
    Guid Id,
    Guid MovieId,
    string MovieTitle,
    Guid AuditoriumId,
    string HallName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal Price,
    string Status,
    bool IsSpectatorDay,
    CounterRefundsDto CounterRefunds);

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
    string HallName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal Price,
    string Status,
    bool IsSpectatorDay = false);

public sealed record AdminScreeningDto(
    Guid Id,
    Guid MovieId,
    string MovieTitle,
    Guid AuditoriumId,
    string HallName,
    int Capacity,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal Price,
    string Status,
    int HeldSeats,
    int SoldSeats,
    int PaidOrders = 0,
    int BuyersWithoutEmail = 0);

public sealed record CreateScreeningRequest(
    Guid MovieId,
    Guid AuditoriumId,
    DateTimeOffset StartsAt,
    [Range(typeof(decimal), "0.50", "50.00")] decimal Price);

/// <summary>The new details of a screening that has not started; the auditorium cannot change.</summary>
public sealed record UpdateScreeningRequest(
    Guid MovieId,
    DateTimeOffset StartsAt,
    [Range(typeof(decimal), "0.50", "50.00")] decimal Price);
