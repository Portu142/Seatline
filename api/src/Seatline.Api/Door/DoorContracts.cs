using System.ComponentModel.DataAnnotations;
using Seatline.Api.Reservations;

namespace Seatline.Api.Door;

/// <summary>A code read at the door for the screening the door is admitting.</summary>
public sealed record ValidateTicketRequest(Guid ScreeningId, [Required, MaxLength(256)] string Code);

/// <summary>
/// The door's answer. <see cref="Result"/> is one of <see cref="TicketVerdicts"/>; <see cref="Reason"/> (only for
/// <see cref="TicketVerdicts.NotValid"/>) one of <see cref="NotValidReasons"/>. <see cref="UsedAt"/> and
/// <see cref="UsedBy"/> (staff display name) come with <see cref="TicketVerdicts.AlreadyUsed"/>;
/// <see cref="OtherScreening"/> with <see cref="NotValidReasons.OtherScreening"/>.
/// </summary>
public sealed record TicketVerdictDto(
    string Result,
    string? Reason,
    SeatRefDto? Ticket,
    DateTimeOffset? UsedAt,
    string? UsedBy,
    OtherScreeningDto? OtherScreening);

public sealed record OtherScreeningDto(string MovieTitle, DateTimeOffset StartsAt);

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
}
