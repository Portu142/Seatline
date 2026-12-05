using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Seatline.Api.Catalog;

public sealed class ScreeningOptions
{
    public const string SectionName = "Screenings";

    /// <summary>Minutes the hall is blocked after a screening ends.</summary>
    [Range(0, 120)]
    public int CleaningMinutes { get; init; } = 15;

    /// <summary>
    /// Minutes before a screening starts that the door begins admitting its tickets; a scan before then is refused
    /// with the opening time. Any non-negative value (tests set a very large one so far-future screenings admit).
    /// </summary>
    [Range(0, int.MaxValue)]
    public int DoorOpensMinutesBefore { get; init; } = 45;

    [Required]
    public string TimeZone { get; init; } = "Europe/Madrid";
}

/// <summary>Fails fast at startup when the configured time zone does not exist on this host.</summary>
public sealed class ScreeningOptionsValidator : IValidateOptions<ScreeningOptions>
{
    public ValidateOptionsResult Validate(string? name, ScreeningOptions options)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
            return ValidateOptionsResult.Success;
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            return ValidateOptionsResult.Fail($"Screenings:TimeZone '{options.TimeZone}' is not a valid time zone id.");
        }
    }
}
