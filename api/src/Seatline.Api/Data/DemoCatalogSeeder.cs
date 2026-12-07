using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;

namespace Seatline.Api.Data;

/// <summary>How many rows a <see cref="DemoCatalogSeeder"/> run created.</summary>
public readonly record struct DemoCatalogResult(int MoviesCreated, int ScreeningsCreated);

/// <summary>
/// Seeds fictional movies (only into an empty catalog) and keeps a rolling fortnight of screenings (a week back, a week ahead) topped up,
/// so a freshly deployed demo always has upcoming screenings. Safe to run on every start: slots that would overlap
/// an existing Scheduled screening are skipped (and <see cref="DatabaseInitializer"/> never lets a failure here
/// block startup).
/// </summary>
public static class DemoCatalogSeeder
{
    public const int DaysAhead = 7;

    /// <summary>Days before today that also get screenings, so the demo has a believable past week.</summary>
    public const int DaysBack = 7;

    public const decimal Price = 8.50m;
    public const decimal WednesdayPrice = 6.00m;

    /// <summary>Local wall-clock start times, in <see cref="ScreeningOptions.TimeZone"/>.</summary>
    private static readonly TimeSpan[] Slots =
    [
        new(16, 0, 0),
        new(18, 30, 0),
        new(21, 0, 0),
        new(23, 15, 0),
    ];

    // Every title is invented. Durations stay at or below 120 min so that, with the cleaning buffer,
    // each fits the shortest gap between two slots (21:00 to 23:15) and all four slots run daily.
    private static readonly (string Title, string Synopsis, int Minutes, string Rating)[] Movies =
    [
        ("The Lighthouse Cartographer",
         "A retired mapmaker takes a last commission: chart a coastline that moves every night. "
         + "Her apprentice swears the cliffs are walking, and the only witness is the beam of an unmanned light.",
         104, "7"),
        ("Midnight Tram to Nowhere",
         "A night-shift conductor notices a stop that appears on no timetable. Tonight, for the first time, "
         + "somebody is waiting on the platform, holding a ticket with his own name on it.",
         96, "12"),
        ("Saffron and Static",
         "Two rival radio hosts in a mountain town are stranded in the studio during a week-long storm. "
         + "To keep the signal alive they must trade secrets, recipes and, eventually, the truth.",
         112, "TP"),
        ("The Glass Orchard",
         "When an heirloom greenhouse begins to bloom out of season, three estranged siblings return to "
         + "sell it. Every flower that opens reveals a memory none of them agrees on.",
         118, "12"),
        ("Paper Moons over Valparo",
         "A street puppeteer and a rooftop astronomer team up to stage one impossible show before the "
         + "harbor lights go out for good. A warm, noisy fable about borrowed courage.",
         92, "TP"),
        ("Orbit of the Last Quiet Hour",
         "On a failing space station, the only engineer left has sixty minutes of silence before the air "
         + "runs thin. A tense chamber thriller about what we say when nobody can answer.",
         109, "16"),
    ];

    private static readonly Dictionary<string, string> PosterSlugs = new(StringComparer.Ordinal)
    {
        ["The Lighthouse Cartographer"] = "lighthouse-cartographer",
        ["Midnight Tram to Nowhere"] = "midnight-tram",
        ["Saffron and Static"] = "saffron-and-static",
        ["The Glass Orchard"] = "glass-orchard",
        ["Paper Moons over Valparo"] = "paper-moons",
        ["Orbit of the Last Quiet Hour"] = "orbit-quiet-hour",
    };

    /// <summary>Site-relative poster path of a seeded title (served by the web app), or null for any other title.</summary>
    public static string? PosterPath(string title) =>
        PosterSlugs.TryGetValue(title, out var slug) ? $"/posters/{slug}.svg" : null;

    public static async Task<DemoCatalogResult> SeedAsync(
        AppDbContext db, TimeProvider clock, ScreeningOptions options, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);

        var moviesCreated = 0;
        if (!await db.Movies.AnyAsync(ct))
        {
            db.Movies.AddRange(Movies.Select(m => new Movie
            {
                Title = m.Title,
                Synopsis = m.Synopsis,
                DurationMinutes = m.Minutes,
                AgeRating = m.Rating,
                PosterUrl = PosterPath(m.Title),
                CreatedAt = now,
            }));
            await db.SaveChangesAsync(ct);
            moviesCreated = Movies.Length;
        }

        // Movies seeded by an earlier version have no poster yet: fill only the seeded titles, never a custom URL.
        var seededTitles = PosterSlugs.Keys.ToList();
        var unposted = await db.Movies
            .Where(m => m.PosterUrl == null && seededTitles.Contains(m.Title))
            .ToListAsync(ct);
        foreach (var movie in unposted)
        {
            movie.PosterUrl = PosterPath(movie.Title);
        }

        if (unposted.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        var catalog = await db.Movies.OrderBy(m => m.Title).ToListAsync(ct);
        if (catalog.Count == 0)
        {
            return new DemoCatalogResult(moviesCreated, 0);
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var screeningsCreated = 0;

        // Every Scheduled screening that could touch the seeded week (including ones an admin created by hand,
        // e.g. at 00:30 just after a seeded day). A slot that overlaps any of them is skipped, so the exclusion
        // constraint never fires here. Same half-open predicate as the admin create pre-check.
        var weekStart = ToUtc(today.AddDays(-DaysBack), TimeSpan.Zero, zone);
        var weekEnd = ToUtc(today.AddDays(DaysAhead + 1), TimeSpan.Zero, zone);
        var busy = await db.Screenings.AsNoTracking()
            .Where(s => s.AuditoriumId == HallLayout.AuditoriumId
                && s.Status == ScreeningStatus.Scheduled
                && s.StartsAt < weekEnd
                && s.EndsAt > weekStart)
            .Select(s => new { s.StartsAt, s.EndsAt })
            .ToListAsync(ct);
        var taken = busy.Select(s => (s.StartsAt, s.EndsAt)).ToList();

        for (var offset = -DaysBack; offset < DaysAhead; offset++)
        {
            var day = today.AddDays(offset);
            var dayStart = ToUtc(day, TimeSpan.Zero, zone);
            var dayEnd = ToUtc(day.AddDays(1), TimeSpan.Zero, zone);

            var hasScreenings = await db.Screenings.AnyAsync(
                s => s.AuditoriumId == HallLayout.AuditoriumId && s.StartsAt >= dayStart && s.StartsAt < dayEnd, ct);
            if (hasScreenings)
            {
                continue;
            }

            var price = day.DayOfWeek == DayOfWeek.Wednesday ? WednesdayPrice : Price;

            for (var slot = 0; slot < Slots.Length; slot++)
            {
                var startsAt = ToUtc(day, Slots[slot], zone);
                if (offset >= 0 && startsAt <= now)
                {
                    continue;
                }

                var movie = catalog[(day.DayNumber * Slots.Length + slot) % catalog.Count];
                var endsAt = startsAt.AddMinutes(movie.DurationMinutes + options.CleaningMinutes);
                if (taken.Any(t => t.StartsAt < endsAt && t.EndsAt > startsAt))
                {
                    continue;
                }

                taken.Add((startsAt, endsAt));
                db.Screenings.Add(new Screening
                {
                    MovieId = movie.Id,
                    AuditoriumId = HallLayout.AuditoriumId,
                    StartsAt = startsAt,
                    EndsAt = endsAt,
                    Price = price,
                    Status = ScreeningStatus.Scheduled,
                    CreatedAt = now,
                });
                screeningsCreated++;
            }
        }

        await db.SaveChangesAsync(ct);
        return new DemoCatalogResult(moviesCreated, screeningsCreated);
    }

    internal static DateTimeOffset ToUtc(DateOnly day, TimeSpan timeOfDay, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.FromTimeSpan(timeOfDay)), DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}
