namespace Seatline.Api.Catalog;

/// <summary>Calendar days in the cinema time zone, as UTC instants.</summary>
public static class CinemaDays
{
    /// <summary>The calendar day that <paramref name="now"/> falls on in <paramref name="zone"/>.</summary>
    public static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    /// <summary>The UTC instant at which <paramref name="day"/> starts in <paramref name="zone"/>.</summary>
    public static DateTimeOffset StartOfDay(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>The UTC range [From, To) covering <paramref name="day"/> in <paramref name="zone"/>.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Range(DateOnly day, TimeZoneInfo zone) =>
        (StartOfDay(day, zone), StartOfDay(day.AddDays(1), zone));
}
