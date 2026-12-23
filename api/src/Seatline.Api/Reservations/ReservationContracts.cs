namespace Seatline.Api.Reservations;

public sealed record CreateHoldRequest(IReadOnlyList<Guid> SeatIds);

public sealed record SeatRefDto(Guid Id, string Row, int Number)
{
    /// <summary>"A5". A method, not a property, so it stays out of the JSON contract.</summary>
    public string ToLabel() => $"{Row}{Number}";
}

/// <param name="ServerNow">The server's clock when the hold was created, so clients can correct a skewed device clock.</param>
public sealed record HoldDto(
    Guid HoldId, Guid ScreeningId, IReadOnlyList<SeatRefDto> Seats, DateTimeOffset ExpiresAt, DateTimeOffset ServerNow);

/// <summary>One seat of a screening. <see cref="State"/> is <c>available</c>, <c>held</c> or <c>sold</c>.</summary>
public sealed record SeatStateDto(
    Guid Id, string Row, int Number, int Line, int Column, string Kind, string State, bool HeldByMe);

public sealed record SeatMapDto(
    Guid ScreeningId, Guid AuditoriumId, int Lines, int Columns, IReadOnlyList<SeatStateDto> Seats);

/// <summary>A seat whose state changed. <see cref="State"/> is one of <see cref="SeatStates"/>; no owner information.</summary>
public sealed record SeatStateChange(Guid Id, string State);

public static class SeatStates
{
    public const string Available = "available";
    public const string Held = "held";
    public const string Sold = "sold";
}
