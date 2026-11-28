using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Reservations;

public sealed class HoldOptions
{
    public const string SectionName = "Holds";

    /// <summary>Rate-limit policy for creating holds, partitioned per signed-in user.</summary>
    public const string RateLimitPolicy = "holds";

    [Range(1, 20)]
    public int MaxSeats { get; init; } = 8;

    [Range(1, 120)]
    public int DurationMinutes { get; init; } = 10;

    [Range(1, 3600)]
    public int SweepIntervalSeconds { get; init; } = 60;
}
