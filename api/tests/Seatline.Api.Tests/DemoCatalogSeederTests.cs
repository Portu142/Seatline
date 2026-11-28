using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>
/// Each test seeds a brand-new database on the shared Testcontainers server, so the demo week never
/// collides with the screenings other tests create in the shared database.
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

    private static DateOnly LocalDay(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Madrid).DateTime);

    [Fact]
    public async Task Seeds_six_movies_and_a_week_of_screenings()
    {
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        Assert.Equal(6, await _db.Movies.CountAsync(Ct));
        var starts = await _db.Screenings.Select(s => s.StartsAt).ToListAsync(Ct);
        Assert.Equal(7 * 4, starts.Count);
        Assert.Equal(7, starts.Select(LocalDay).Distinct().Count());
        Assert.Equal(new DateOnly(2026, 12, 1), starts.Select(LocalDay).Min());
        Assert.Equal(new DateOnly(2026, 12, 7), starts.Select(LocalDay).Max());
    }

    [Fact]
    public async Task Local_times_are_madrid_wall_clock()
    {
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        var first = await _db.Screenings.OrderBy(s => s.StartsAt).FirstAsync(Ct);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T15:00:00Z"), first.StartsAt);

        var locals = (await _db.Screenings.Select(s => s.StartsAt).ToListAsync(Ct))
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

        var today = (await _db.Screenings.Select(s => s.StartsAt).ToListAsync(Ct))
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

        var starts = await _db.Screenings.Select(s => s.StartsAt).ToListAsync(Ct);
        var perDay = starts.GroupBy(LocalDay).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new DateOnly(2026, 12, 9), perDay.Keys.Max());
        Assert.Equal(9, perDay.Count);
        Assert.All(perDay.Values, count => Assert.Equal(4, count));
        Assert.Equal(6, await _db.Movies.CountAsync(Ct));
    }

    [Fact]
    public async Task Seeded_screenings_never_overlap()
    {
        // The exclusion constraint would make SaveChanges throw; this also checks the end times by hand.
        await DemoCatalogSeeder.SeedAsync(_db, ClockAt("2026-12-01T08:00:00Z"), Options, Ct);

        var all = await _db.Screenings.OrderBy(s => s.StartsAt).ToListAsync(Ct);
        for (var i = 1; i < all.Count; i++)
        {
            Assert.True(all[i].StartsAt >= all[i - 1].EndsAt, $"Screening {i} overlaps the previous one");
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

        var starts = await _db.Screenings.Select(s => s.StartsAt).ToListAsync(Ct);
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
            Assert.Null(m.PosterUrl);
            Assert.Contains(m.AgeRating, new[] { "TP", "7", "12", "16", "18" });
            Assert.InRange(m.DurationMinutes, 90, 150);
        });
    }
}
