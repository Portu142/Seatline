using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Pricing;

namespace Seatline.Api.Data;

/// <summary>How many rows a <see cref="DemoCatalogSeeder"/> run created.</summary>
public readonly record struct DemoCatalogResult(int MoviesCreated, int ScreeningsCreated);

/// <summary>
/// Seeds fictional movies (into an empty catalog, or in a public demo whose seeding is pending, whichever of them are
/// missing) and keeps a rolling fortnight of screenings (a week back, a week ahead) topped up, so a freshly deployed
/// demo always has upcoming screenings. Safe to run on every start: slots that would overlap
/// an existing Scheduled screening are skipped (and <see cref="DatabaseInitializer"/> never lets a failure here
/// block startup).
/// </summary>
public static class DemoCatalogSeeder
{
    public const int DaysAhead = 7;

    /// <summary>Days before today that also get screenings, so the demo has a believable past week.</summary>
    public const int DaysBack = 7;

    /// <summary>Weeks of past demo sales (ending yesterday) that <see cref="SeedHistoryAsync"/> and the sales history cover.</summary>
    public const int HistoryWeeks = 16;

    public const decimal Price = 8.50m;
    public const decimal WednesdayPrice = 6.00m;

    /// <summary>
    /// The demo coupon: 10 % off, 500 uses, no expiry. Created when the database has no coupon or, in a public demo whose
    /// seeding is pending, when this one is missing.
    /// </summary>
    public const string DemoCouponCode = "ESTRENO10";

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
    private static readonly SeedMovie[] Movies =
    [
        new("The Lighthouse Cartographer",
            "A retired mapmaker takes a last commission: chart a coastline that moves every night. "
            + "Her apprentice swears the cliffs are walking, and the only witness is the beam of an unmanned light.",
            104, "7",
            "La cartógrafa del faro",
            "Una cartógrafa jubilada acepta un último encargo: trazar una costa que se mueve cada noche. "
            + "Su aprendiz jura que los acantilados caminan, y el único testigo es el haz de un faro sin farero."),
        new("Midnight Tram to Nowhere",
            "A night-shift conductor notices a stop that appears on no timetable. Tonight, for the first time, "
            + "somebody is waiting on the platform, holding a ticket with his own name on it.",
            96, "12",
            "Tranvía a ninguna parte",
            "Un revisor del turno de noche descubre una parada que no figura en ningún horario. Esta noche, por "
            + "primera vez, alguien espera en el andén con un billete que lleva el nombre del propio revisor."),
        new("Saffron and Static",
            "Two rival radio hosts in a mountain town are stranded in the studio during a week-long storm. "
            + "To keep the signal alive they must trade secrets, recipes and, eventually, the truth.",
            112, "TP",
            "Azafrán y estática",
            "Dos locutores rivales de un pueblo de montaña quedan atrapados en el estudio durante una tormenta "
            + "de una semana. Para mantener la señal tendrán que intercambiar secretos, recetas y, al final, la verdad."),
        new("The Glass Orchard",
            "When an heirloom greenhouse begins to bloom out of season, three estranged siblings return to "
            + "sell it. Every flower that opens reveals a memory none of them agrees on.",
            118, "12",
            "El huerto de cristal",
            "Cuando el viejo invernadero familiar empieza a florecer fuera de temporada, tres hermanos distanciados "
            + "vuelven para venderlo. Cada flor que se abre despierta un recuerdo en el que ninguno coincide."),
        new("Paper Moons over Valparo",
            "A street puppeteer and a rooftop astronomer team up to stage one impossible show before the "
            + "harbor lights go out for good. A warm, noisy fable about borrowed courage.",
            92, "TP",
            "Lunas de papel sobre Valparo",
            "Un titiritero callejero y una astrónoma de azotea se alían para montar un espectáculo imposible antes "
            + "de que las luces del puerto se apaguen para siempre. Una fábula cálida y ruidosa sobre el valor prestado."),
        new("Orbit of the Last Quiet Hour",
            "On a failing space station, the only engineer left has sixty minutes of silence before the air "
            + "runs thin. A tense chamber thriller about what we say when nobody can answer.",
            109, "16",
            "La última hora de silencio",
            "En una estación espacial que se cae a pedazos, al único ingeniero que queda le esperan sesenta minutos "
            + "de silencio antes de que se acabe el aire. Un thriller de cámara sobre lo que decimos cuando nadie puede responder."),
    ];

    private sealed record SeedMovie(
        string Title, string Synopsis, int Minutes, string Rating, string TitleEs, string SynopsisEs);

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

    /// <summary>
    /// Seeds the films and the coupon into an empty catalog and tops up the fortnight. With
    /// <paramref name="restoreMissing"/> (a public demo whose seeding is pending) a film or coupon a visitor added
    /// meanwhile does not count: each seeded one that is missing is added, and only seeded films are scheduled.
    /// </summary>
    public static async Task<DemoCatalogResult> SeedAsync(
        AppDbContext db,
        TimeProvider clock,
        ScreeningOptions options,
        CancellationToken ct,
        bool restoreMissing = false)
    {
        var now = clock.GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);

        var seededTitles = Movies.Select(m => m.Title).ToList();
        var missing = await db.Movies.AnyAsync(ct) ? [] : Movies;
        if (restoreMissing)
        {
            var present = await db.Movies.Where(m => seededTitles.Contains(m.Title)).Select(m => m.Title).ToListAsync(ct);
            missing = [.. Movies.Where(m => !present.Contains(m.Title))];
        }

        if (missing.Length > 0)
        {
            db.Movies.AddRange(missing.Select(m => new Movie
            {
                Title = m.Title,
                Synopsis = m.Synopsis,
                TitleEs = m.TitleEs,
                SynopsisEs = m.SynopsisEs,
                DurationMinutes = m.Minutes,
                AgeRating = m.Rating,
                PosterUrl = PosterPath(m.Title),
                CreatedAt = now,
            }));
            await db.SaveChangesAsync(ct);
        }

        // Movies seeded by an earlier version may lack a poster or the Spanish texts: fill only the seeded titles,
        // and only what is missing, so a custom poster or translation written at the box office is never overwritten.
        var incomplete = await db.Movies
            .Where(m => (m.PosterUrl == null || m.TitleEs == null || m.SynopsisEs == null)
                && seededTitles.Contains(m.Title))
            .ToListAsync(ct);
        foreach (var movie in incomplete)
        {
            var seed = Movies.Single(m => m.Title == movie.Title);
            movie.PosterUrl ??= PosterPath(movie.Title);
            movie.TitleEs ??= seed.TitleEs;
            movie.SynopsisEs ??= seed.SynopsisEs;
        }

        if (incomplete.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Coupons.AnyAsync(c => !restoreMissing || c.Code == DemoCouponCode, ct))
        {
            db.Coupons.Add(new Coupon
            {
                Code = DemoCouponCode,
                Kind = CouponKind.Percent,
                Value = 10m,
                MaxUses = 500,
                ExpiresOn = null,
                Active = true,
                CreatedAt = now,
            });
            await db.SaveChangesAsync(ct);
        }

        var catalog = await db.Movies
            .Where(m => !restoreMissing || seededTitles.Contains(m.Title))
            .OrderBy(m => m.Title)
            .ToListAsync(ct);
        if (catalog.Count == 0)
        {
            return new DemoCatalogResult(missing.Length, 0);
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var screeningsCreated = await TopUpAsync(db, catalog, now, today, zone, options, -DaysBack, DaysAhead, ct);
        return new DemoCatalogResult(missing.Length, screeningsCreated);
    }

    /// <summary>
    /// Adds the past screenings of the demo history: every day from <see cref="HistoryWeeks"/> weeks back up to, but
    /// not including, the first day of the demo fortnight (so the fortnight keeps exactly the seeding it had). Days
    /// that already have a screening are left alone, as are slots that overlap a Scheduled screening. Does nothing
    /// on an empty catalog. Returns how many screenings it created.
    /// </summary>
    public static async Task<int> SeedHistoryAsync(
        AppDbContext db, TimeProvider clock, ScreeningOptions options, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
        var catalog = await db.Movies.OrderBy(m => m.Title).ToListAsync(ct);
        if (catalog.Count == 0)
        {
            return 0;
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return await TopUpAsync(db, catalog, now, today, zone, options, -HistoryWeeks * 7, -DaysBack, ct);
    }

    /// <summary>Creates the missing screenings for the days <c>today + firstOffset</c> up to <c>today + endOffset - 1</c>.</summary>
    private static async Task<int> TopUpAsync(
        AppDbContext db,
        List<Movie> catalog,
        DateTimeOffset now,
        DateOnly today,
        TimeZoneInfo zone,
        ScreeningOptions options,
        int firstOffset,
        int endOffset,
        CancellationToken ct)
    {
        var screeningsCreated = 0;

        // Every Scheduled screening that could touch the seeded week (including ones an admin created by hand,
        // e.g. at 00:30 just after a seeded day). A slot that overlaps any of them is skipped, so the exclusion
        // constraint never fires here. Same half-open predicate as the admin create pre-check.
        var weekStart = ToUtc(today.AddDays(firstOffset), TimeSpan.Zero, zone);
        var weekEnd = ToUtc(today.AddDays(endOffset + 1), TimeSpan.Zero, zone);
        var busy = await db.Screenings.AsNoTracking()
            .Where(s => s.AuditoriumId == HallLayout.AuditoriumId
                && s.Status == ScreeningStatus.Scheduled
                && s.StartsAt < weekEnd
                && s.EndsAt > weekStart)
            .Select(s => new { s.StartsAt, s.EndsAt })
            .ToListAsync(ct);
        var taken = busy.Select(s => (s.StartsAt, s.EndsAt)).ToList();

        for (var offset = firstOffset; offset < endOffset; offset++)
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
        return screeningsCreated;
    }

    internal static DateTimeOffset ToUtc(DateOnly day, TimeSpan timeOfDay, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.FromTimeSpan(timeOfDay)), DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}
