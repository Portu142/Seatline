using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Pricing;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>
/// Each test seeds a brand-new database on the shared Testcontainers server, so the demo week never
/// collides with the screenings other tests create in the shared database. The times and days checked here are Hall 1's;
/// <see cref="DemoHallTests"/> has the other two halls.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DemoCatalogSeederTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ScreeningOptions Options = new();
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById(Options.TimeZone);

    private readonly string _database = $"seeder_{Guid.NewGuid():N}";
    private AppDbContext _db = null!;

    public async ValueTask InitializeAsync()
    {
        var admin = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Pooling = false };
        await using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_database}\"", connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        var fresh = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = _database, Pooling = false };
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fresh.ConnectionString).Options);
        await _db.Database.MigrateAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    private static FakeTimeProvider ClockAt(string utc) => new(DateTimeOffset.Parse(utc));

    private Task<List<DateTimeOffset>> HallOneStartsAsync() => _db.Screenings
        .Where(s => s.AuditoriumId == HallLayout.AuditoriumId).Select(s => s.StartsAt).ToListAsync(Ct);

    private static DateOnly LocalDay(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Madrid).DateTime);

    [Fact]
    public async Task Seeds_the_demo_coupon_only_when_there_are_no_coupons()
    {
        var clock = ClockAt("2026-12-01T08:00:00Z");
        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);

        var coupon = await _db.Coupons.SingleAsync(Ct);
        Assert.Equal("ESTRENO10", DemoCatalogSeeder.DemoCouponCode);
        Assert.Equal(DemoCatalogSeeder.DemoCouponCode, coupon.Code);
        Assert.Equal(CouponKind.Percent, coupon.Kind);
        Assert.Equal(10m, coupon.Value);
        Assert.Equal(500, coupon.MaxUses);
        Assert.Null(coupon.ExpiresOn);
        Assert.True(coupon.Active);

        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);
        Assert.Equal(1, await _db.Coupons.CountAsync(Ct));

        _db.Coupons.Remove(coupon);
        _db.Coupons.Add(new Coupon { Code = "OTHER", Kind = CouponKind.Amount, Value = 2m, MaxUses = 5, CreatedAt = clock.GetUtcNow() });
        await _db.SaveChangesAsync(Ct);
        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);
        Assert.Equal(["OTHER"], await _db.Coupons.Select(c => c.Code).ToListAsync(Ct));
    }

    [Fact]
    public async Task Seeds_six_movies_and_a_week_of_screenings()
    {
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        Assert.Equal(6, await _db.Movies.CountAsync(Ct));
        var starts = await HallOneStartsAsync();
        Assert.Equal(14 * 4, starts.Count);
        Assert.Equal(14, starts.Select(LocalDay).Distinct().Count());
        Assert.Equal(new DateOnly(2026, 11, 24), starts.Select(LocalDay).Min());
        Assert.Equal(new DateOnly(2026, 12, 7), starts.Select(LocalDay).Max());
    }

    [Fact]
    public async Task Local_times_are_madrid_wall_clock()
    {
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        var first = await _db.Screenings.OrderBy(s => s.StartsAt).FirstAsync(Ct);
        Assert.Equal(DateTimeOffset.Parse("2026-11-24T15:00:00Z"), first.StartsAt);

        var locals = (await HallOneStartsAsync())
            .Select(s => TimeZoneInfo.ConvertTime(s, Madrid).TimeOfDay)
            .Distinct()
            .Order()
            .ToList();
        Assert.Equal(
            [new TimeSpan(16, 0, 0), new TimeSpan(18, 30, 0), new TimeSpan(21, 0, 0), new TimeSpan(23, 15, 0)],
            locals);
    }

    [Fact]
    public async Task Prices_are_6_on_wednesdays_and_8_50_otherwise()
    {
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        foreach (var screening in await _db.Screenings.ToListAsync(Ct))
        {
            var day = TimeZoneInfo.ConvertTime(screening.StartsAt, Madrid).DayOfWeek;
            Assert.Equal(day == DayOfWeek.Wednesday ? 6.00m : 8.50m, screening.Price);
        }
    }

    [Fact]
    public async Task Skips_slots_already_in_the_past_today()
    {
        // 19:00 Madrid on 2026-12-01: the 16:00 and 18:30 slots are gone.
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T18:00:00Z"), Options, Ct);

        var today = (await HallOneStartsAsync())
            .Where(s => LocalDay(s) == new DateOnly(2026, 12, 1))
            .ToList();
        Assert.Equal(2, today.Count);
    }

    [Fact]
    public async Task Running_twice_does_not_duplicate()
    {
        var clock = ClockAt("2026-12-01T08:00:00Z");
        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);
        var movies = await _db.Movies.CountAsync(Ct);
        var screenings = await _db.Screenings.CountAsync(Ct);

        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);

        Assert.Equal(movies, await _db.Movies.CountAsync(Ct));
        Assert.Equal(screenings, await _db.Screenings.CountAsync(Ct));
    }

    [Fact]
    public async Task Tops_up_new_days_as_time_passes()
    {
        var clock = ClockAt("2026-12-01T08:00:00Z");
        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);

        clock.Advance(TimeSpan.FromDays(2));
        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);

        var starts = await HallOneStartsAsync();
        var perDay = starts.GroupBy(LocalDay).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new DateOnly(2026, 12, 9), perDay.Keys.Max());
        Assert.Equal(16, perDay.Count);
        Assert.All(perDay.Values, count => Assert.Equal(4, count));
        Assert.Equal(6, await _db.Movies.CountAsync(Ct));
    }

    [Fact]
    public async Task Seeded_screenings_never_overlap()
    {
        // The exclusion constraint would make SaveChanges throw; this also checks the end times by hand.
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        foreach (var hall in (await _db.Screenings.OrderBy(s => s.StartsAt).ToListAsync(Ct)).GroupBy(s => s.AuditoriumId))
        {
            var all = hall.ToList();
            for (var i = 1; i < all.Count; i++)
            {
                Assert.True(all[i].StartsAt >= all[i - 1].EndsAt, $"Screening {i} overlaps the previous one");
            }
        }
    }

    [Fact]
    public async Task Skips_slots_that_overlap_an_existing_screening_on_the_next_day()
    {
        // An admin screening at 00:30 Madrid on 2026-12-02 overlaps the 23:15 slot of 2026-12-01 (which ends
        // after midnight). Seeding must skip that slot instead of hitting the exclusion constraint.
        var movie = new Movie
        {
            Title = "Admin Late Show",
            Synopsis = "Scheduled by hand.",
            DurationMinutes = 100,
            AgeRating = "12",
            CreatedAt = DateTimeOffset.Parse("2026-11-30T08:00:00Z"),
        };
        _db.Movies.Add(movie);
        await _db.SaveChangesAsync(Ct);
        var lateStart = DateTimeOffset.Parse("2026-12-01T23:30:00Z"); // 00:30 Madrid on 2026-12-02
        _db.Screenings.Add(new Screening
        {
            MovieId = movie.Id,
            AuditoriumId = HallLayout.AuditoriumId,
            StartsAt = lateStart,
            EndsAt = lateStart.AddMinutes(movie.DurationMinutes + Options.CleaningMinutes),
            Price = 8.50m,
            Status = ScreeningStatus.Scheduled,
            CreatedAt = movie.CreatedAt,
        });
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();

        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        var starts = await HallOneStartsAsync();
        var firstDay = starts
            .Where(s => LocalDay(s) == new DateOnly(2026, 12, 1))
            .Select(s => TimeZoneInfo.ConvertTime(s, Madrid).TimeOfDay)
            .Order()
            .ToList();
        Assert.Equal([new TimeSpan(16, 0, 0), new TimeSpan(18, 30, 0), new TimeSpan(21, 0, 0)], firstDay);

        // Later days are still seeded in full.
        Assert.Equal(4, starts.Count(s => LocalDay(s) == new DateOnly(2026, 12, 3)));
    }

    [Fact]
    public async Task Demo_movies_are_fictional_and_valid()
    {
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        var movies = await _db.Movies.ToListAsync(Ct);
        Assert.Equal(6, movies.Select(m => m.Title).Distinct().Count());
        Assert.All(movies, m =>
        {
            Assert.NotEmpty(m.Synopsis);
            Assert.False(string.IsNullOrWhiteSpace(m.TitleEs));
            Assert.False(string.IsNullOrWhiteSpace(m.SynopsisEs));
            Assert.NotEqual(m.Title, m.TitleEs);
            Assert.Equal(DemoCatalogSeeder.PosterPath(m.Title), m.PosterUrl);
            Assert.Matches(@"^/posters/[a-z0-9-]+\.svg$", m.PosterUrl!);
            Assert.Contains(m.AgeRating, new[] { "TP", "7", "12", "16", "18" });
            Assert.InRange(m.DurationMinutes, 90, 150);
        });
    }

    [Fact]
    public async Task Fills_missing_spanish_texts_of_seeded_movies_but_keeps_custom_ones()
    {
        var clock = ClockAt("2026-12-01T08:00:00Z");
        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);
        var movies = await _db.Movies.OrderBy(m => m.Title).ToListAsync(Ct);
        var expected = movies[0].TitleEs;
        movies[0].TitleEs = null;
        movies[0].SynopsisEs = null;
        movies[1].TitleEs = "Título propio";
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();

        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);

        var after = await _db.Movies.AsNoTracking().OrderBy(m => m.Title).ToListAsync(Ct);
        Assert.Equal(expected, after[0].TitleEs);
        Assert.False(string.IsNullOrWhiteSpace(after[0].SynopsisEs));
        Assert.Equal("Título propio", after[1].TitleEs);
    }

    [Fact]
    public async Task Seeds_screenings_for_the_past_seven_days_at_the_usual_slots()
    {
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2041-06-15T10:00:00Z"), Options, Ct);

        var starts = (await HallOneStartsAsync())
            .Select(s => TimeZoneInfo.ConvertTime(s, Madrid).DateTime)
            .ToList();
        TimeSpan[] slots = [new(16, 0, 0), new(18, 30, 0), new(21, 0, 0), new(23, 15, 0)];
        for (var back = 1; back <= DemoCatalogSeeder.DaysBack; back++)
        {
            var day = new DateOnly(2041, 6, 15).AddDays(-back);
            var times = starts.Where(s => DateOnly.FromDateTime(s) == day).Select(s => s.TimeOfDay).Order().ToList();
            Assert.Equal(slots, times);
        }

        Assert.Equal(7, DemoCatalogSeeder.DaysBack);
        Assert.Equal(new DateOnly(2041, 6, 8), DateOnly.FromDateTime(starts.Min()));
    }

    [Fact]
    public async Task Past_days_keep_wall_clock_slots_across_a_dst_change()
    {
        // Madrid leaves summer time on 27 Oct 2041, inside the week that is seeded backwards from 1 Nov.
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2041-11-01T10:00:00Z"), Options, Ct);

        var starts = await HallOneStartsAsync();
        Assert.Contains(starts, s => LocalDay(s) == new DateOnly(2041, 10, 26));
        Assert.Contains(starts, s => LocalDay(s) == new DateOnly(2041, 10, 28));
        TimeSpan[] slots = [new(16, 0, 0), new(18, 30, 0), new(21, 0, 0), new(23, 15, 0)];
        Assert.All(starts, s => Assert.Contains(TimeZoneInfo.ConvertTime(s, Madrid).TimeOfDay, slots));
    }

    [Fact]
    public async Task Fills_missing_posters_of_seeded_titles_only()
    {
        var clock = ClockAt("2041-06-15T10:00:00Z");
        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);
        var movies = await _db.Movies.OrderBy(m => m.Title).ToListAsync(Ct);
        var blank = movies[0];
        var custom = movies[1];
        blank.PosterUrl = null;
        custom.PosterUrl = "https://example.com/mine.jpg";
        _db.Movies.Add(new Movie
        {
            Title = "Admin Movie",
            Synopsis = "Added by hand.",
            DurationMinutes = 100,
            AgeRating = "12",
            PosterUrl = null,
            CreatedAt = clock.GetUtcNow(),
        });
        await _db.SaveChangesAsync(Ct);

        await DemoCatalogSeeder.SeedAsync(_db, clock, Options, Ct);

        _db.ChangeTracker.Clear();
        var after = await _db.Movies.ToDictionaryAsync(m => m.Title, m => m.PosterUrl, Ct);
        Assert.Equal(DemoCatalogSeeder.PosterPath(blank.Title), after[blank.Title]);
        Assert.NotNull(after[blank.Title]);
        Assert.Equal("https://example.com/mine.jpg", after[custom.Title]);
        Assert.Null(after["Admin Movie"]);
    }

    [Fact]
    public void Poster_paths_cover_the_six_seeded_titles_only()
    {
        Assert.Equal("/posters/lighthouse-cartographer.svg", DemoCatalogSeeder.PosterPath("The Lighthouse Cartographer"));
        Assert.Equal("/posters/midnight-tram.svg", DemoCatalogSeeder.PosterPath("Midnight Tram to Nowhere"));
        Assert.Equal("/posters/saffron-and-static.svg", DemoCatalogSeeder.PosterPath("Saffron and Static"));
        Assert.Equal("/posters/glass-orchard.svg", DemoCatalogSeeder.PosterPath("The Glass Orchard"));
        Assert.Equal("/posters/paper-moons.svg", DemoCatalogSeeder.PosterPath("Paper Moons over Valparo"));
        Assert.Equal("/posters/orbit-quiet-hour.svg", DemoCatalogSeeder.PosterPath("Orbit of the Last Quiet Hour"));
        Assert.Null(DemoCatalogSeeder.PosterPath("Some Other Film"));
    }

    [Fact]
    public async Task Renames_demo_accounts_only_while_they_have_the_old_names()
    {
        await SetDisplayNamesAsync(("customer@seatline.dev", "Demo Customer"), ("validator@seatline.dev", "Hand Edited"));
        try
        {
            await DatabaseInitializer.InitializeAsync(factory.Services, Ct);

            var names = await factory.WithDbAsync(db => db.Users
                .Where(u => u.Email!.EndsWith("@seatline.dev"))
                .ToDictionaryAsync(u => u.Email!, u => u.DisplayName, Ct));
            Assert.Equal("Lucía Ortega", names["customer@seatline.dev"]);
            Assert.Equal("Daniel Ruiz", names["admin@seatline.dev"]);
            Assert.Equal("Hand Edited", names["validator@seatline.dev"]);
        }
        finally
        {
            await SetDisplayNamesAsync(("validator@seatline.dev", "Sara Núñez"));
        }
    }

    private async Task SetDisplayNamesAsync(params (string Email, string Name)[] names)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        foreach (var (email, name) in names)
        {
            var user = (await users.FindByEmailAsync(email))!;
            user.DisplayName = name;
            Assert.True((await users.UpdateAsync(user)).Succeeded);
        }
    }

    [Fact]
    public async Task Admin_can_save_a_movie_with_a_site_relative_poster()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        MovieRequest With(string poster) => new(movie.Title, "A synopsis.", 100, "12", poster);

        var ok = await admin.PutAsJsonAsync($"/api/admin/movies/{movie.Id}", With("/posters/glass-orchard.svg"), Ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("/posters/glass-orchard.svg", (await ok.Content.ReadFromJsonAsync<MovieDto>(Ct))!.PosterUrl);

        foreach (var bad in new[] { "/etc/passwd", "javascript:x", "/posters/../x.svg", "//evil.example/posters/a.svg" })
        {
            var response = await admin.PutAsJsonAsync($"/api/admin/movies/{movie.Id}", With(bad), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }
}
