namespace Seatline.Api.Pricing;

/// <summary>Pricing settings of the cinema (section <c>Pricing</c>).</summary>
public sealed class PricingOptions
{
    public const string SectionName = "Pricing";

    /// <summary>
    /// The weekday of the cinema's spectator day, in the cinema time zone. A label only: prices do not change.
    /// </summary>
    public DayOfWeek SpectatorDay { get; init; } = DayOfWeek.Wednesday;

    /// <summary>Whether a screening starting at <paramref name="startsAt"/> falls on the spectator day in <paramref name="zone"/>.</summary>
    public bool IsSpectatorDay(DateTimeOffset startsAt, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(startsAt, zone).DayOfWeek == SpectatorDay;
}
