using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Catalog;

public sealed class ScreeningOptions
{
    public const string SectionName = "Screenings";

    /// <summary>Minutes the hall is blocked after a screening ends.</summary>
    [Range(0, 120)]
    public int CleaningMinutes { get; init; } = 15;

    [Required]
    public string TimeZone { get; init; } = "Europe/Madrid";
}
