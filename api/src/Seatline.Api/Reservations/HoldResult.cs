namespace Seatline.Api.Reservations;

/// <summary>Outcome of <see cref="SeatReservationService.HoldAsync"/>.</summary>
public abstract record HoldResult
{
    private HoldResult()
    {
    }

    public sealed record Success(HoldDto Hold) : HoldResult;

    public sealed record NotFound : HoldResult;

    /// <summary>The request itself is wrong (seat count, duplicates, seats of another hall).</summary>
    public sealed record Invalid(string Detail) : HoldResult;

    /// <summary>The screening no longer sells seats (cancelled or already started).</summary>
    public sealed record Closed(string Detail) : HoldResult;

    /// <summary>Some requested seats are held by someone else or sold; nothing was held.</summary>
    public sealed record Conflict(IReadOnlyList<SeatRefDto> Taken) : HoldResult;
}
