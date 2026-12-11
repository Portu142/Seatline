using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Reservations;

public sealed class HoldOptions
{
    public const string SectionName = "Holds";

    /// <summary>Rate-limit policy for creating holds, partitioned per signed-in user.</summary>
    public const string RateLimitPolicy = "holds";

    /// <summary>The ceiling <see cref="MaxSeats"/> can be configured to: no order has more seats than this.</summary>
    public const int MaxSeatsLimit = 20;

    [Range(1, MaxSeatsLimit)]
    public int MaxSeats { get; init; } = 8;

    [Range(1, 120)]
    public int DurationMinutes { get; init; } = 10;

    [Range(1, 3600)]
    public int SweepIntervalSeconds { get; init; } = 60;
}
