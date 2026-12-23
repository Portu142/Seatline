using System.ComponentModel.DataAnnotations;
using Seatline.Api.Reservations;

namespace Seatline.Api.Door;

/// <summary>A code read at the door for the screening the door is admitting (both required: a missing one is a 400).</summary>
public sealed record ValidateTicketRequest([Required] Guid? ScreeningId, [Required, MaxLength(256)] string Code);

/// <summary>
/// The door's answer. <see cref="Result"/> is one of <see cref="TicketVerdicts"/>; <see cref="Reason"/> (only for
/// <see cref="TicketVerdicts.NotValid"/>) one of <see cref="NotValidReasons"/>. <see cref="UsedAt"/> and
/// <see cref="UsedBy"/> (staff display name) come with <see cref="TicketVerdicts.AlreadyUsed"/>;
/// <see cref="OtherScreening"/> with <see cref="NotValidReasons.OtherScreening"/>; <see cref="OpensAt"/> (when the door
/// starts admitting this screening) with <see cref="NotValidReasons.NotOpenYet"/>. <see cref="TicketType"/> comes only
/// with <see cref="TicketVerdicts.Valid"/>.
/// </summary>
public sealed record TicketVerdictDto(
    string Result,
    string? Reason,
    SeatRefDto? Ticket,
    DateTimeOffset? UsedAt,
    string? UsedBy,
    OtherScreeningDto? OtherScreening,
    DateTimeOffset? OpensAt = null,
    VerdictTicketTypeDto? TicketType = null);

/// <summary>The ticket type of an admitted ticket (named in the request language); the door checks proof when <see cref="RequiresProof"/>.</summary>
public sealed record VerdictTicketTypeDto(string Name, bool RequiresProof);

public sealed record OtherScreeningDto(string MovieTitle, DateTimeOffset StartsAt, string HallName);

public static class TicketVerdicts
{
    public const string Valid = "Valid";
    public const string AlreadyUsed = "AlreadyUsed";
    public const string NotValid = "NotValid";
}

public static class NotValidReasons
{
    public const string Forged = "forged";
    public const string Unknown = "unknown";
    public const string Cancelled = "cancelled";
    public const string OtherScreening = "other_screening";

    /// <summary>A good ticket of this screening, scanned before the door opens for it; nothing changes.</summary>
    public const string NotOpenYet = "not_open_yet";
}

/// <summary>
/// A scheduled screening on the door's day list: when the door starts admitting it, tickets sold and how many of them
/// are inside.
/// </summary>
public sealed record DoorScreeningDto(
    Guid Id,
    string MovieTitle,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset OpensAt,
    string HallName,
    int Sold,
    int Inside);

/// <summary>Box office occupancy of a screening; <c>Held</c> counts live holds.</summary>
public sealed record OccupancyDto(
    Guid ScreeningId,
    string MovieTitle,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string Status,
    string HallName,
    int Capacity,
    int Sold,
    int Inside,
    int Held);

public sealed record OccupancySeatDto(
    Guid Id, string Row, int Number, int Line, int Column, string Kind, string State);

public sealed record OccupancyMapDto(
    Guid ScreeningId, int Lines, int Columns, IReadOnlyList<OccupancySeatDto> Seats);
