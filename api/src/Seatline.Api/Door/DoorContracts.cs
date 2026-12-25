using System.ComponentModel.DataAnnotations;
using Seatline.Api.Reservations;

namespace Seatline.Api.Door;

/// <summary>
/// A code read at the door for the screening the door is admitting (both required: a missing one is a 400).
/// <see cref="ScanId"/> identifies the scan: sent again because the answer was lost, it is admitted again, not "already
/// used".
/// </summary>
public sealed record ValidateTicketRequest(
    [Required] Guid? ScreeningId, [Required, MaxLength(256)] string Code, Guid? ScanId = null);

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
/// A screening on the door's day list: when the door starts admitting it, tickets sold and how many of them are inside.
/// <see cref="Cancelled"/> ones are only in <see cref="DoorTicketsDto"/>.
/// </summary>
public sealed record DoorScreeningDto(
    Guid Id,
    string MovieTitle,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset OpensAt,
    string HallName,
    int Sold,
    int Inside,
    bool Cancelled);

/// <summary>
/// What a phone needs to check a day's tickets without a connection. Whatever changed after
/// <see cref="AsOf"/> (server time) may be missing, and so may an admission timed shortly before it: its time is set
/// before it is saved. The next list has it. It names no customer, order or price.
/// </summary>
public sealed record DoorTicketsDto(
    DateTimeOffset AsOf,
    DateOnly Date,
    IReadOnlyList<DoorScreeningDto> Screenings,
    IReadOnlyList<DoorTicketDto> Tickets);

/// <summary>
/// A ticket of any status; one of a cancelled screening can still say Valid while its refund is on the way.
/// <see cref="CodeHash"/> is the lower-case hex SHA-256 of the exact code in its QR, which cannot be made from it.
/// <see cref="UsedBy"/> is the name of who scanned it and <see cref="UsedScanId"/> the scan, if it had an id.
/// </summary>
public sealed record DoorTicketDto(
    string CodeHash,
    Guid ScreeningId,
    Guid SeatId,
    string Row,
    int Number,
    string Status,
    string TypeName,
    bool RequiresProof,
    DateTimeOffset? UsedAt,
    string? UsedBy,
    Guid? UsedScanId);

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
