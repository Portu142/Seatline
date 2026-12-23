using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// The three halls of the demo cinema. Each test runs against a brand-new database that holds the demo accounts and
/// Hall 1 only, with a fake clock in 2041 (Wednesday 12 June, 12:00 in Madrid).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DemoHallTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ScreeningOptions Options = new();
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById(Options.TimeZone);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2041-06-12T10:00:00Z");
    private static readonly DateOnly Today = new(2041, 6, 12);

    private readonly string _database = $"halls_{Guid.NewGuid():N}";
    private readonly FakeTimeProvider _clock = new(Now);
    private WebApplicationFactory<Program> _host = null!;
    private AsyncServiceScope _scope;
    private AppDbContext _db = null!;
    private UserManager<AppUser> _users = null!;

    public async ValueTask InitializeAsync()
    {
        var admin = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Pooling = false };
        await using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_database}\"", connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        var fresh = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = _database };
        _host = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("ConnectionStrings:Default", fresh.ConnectionString));
        _scope = _host.Services.CreateAsyncScope(); // starts the host: migrations and demo accounts
        _db = _scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _users = _scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _host.DisposeAsync();
    }

    private Task<int> SellFortnightAsync() => DemoSalesSeeder.SeedAsync(
        _db,
        _users,
        _scope.ServiceProvider.GetRequiredService<TicketDocuments>(),
        _scope.ServiceProvider.GetRequiredService<TicketEmailComposer>(),
        _clock,
        Options,
        Ct);

    private Task<int> SellHistoryAsync() => DemoSalesSeeder.SeedHistoryAsync(_db, _users, _clock, Options, Ct);

    private static DateTimeOffset At(int offset, int hour, int minute) => new(
        TimeZoneInfo.ConvertTimeToUtc(Today.AddDays(offset).ToDateTime(new TimeOnly(hour, minute)), Madrid), TimeSpan.Zero);

    // --- Hall 1 sells what it always sold ------------------------------------------------------

    /// <summary>
    /// Sold seats of fixed Hall 1 screenings, recorded before the seeder knew other halls. Two of them are history
    /// (day -33), and among the rest are customer@'s, the cancelled ones and the one with the counter sales.
    /// </summary>
    private static readonly string[] HallOneSales =
    [
        "1: A13-15,17-18 B12-15,17-19 C3-7 D2-5,7-10,12-20 E1-7,9-10,12-20 F2-5,7-10,12-13,15-20 G2-20 H2-10,12-20",
        "2: A4-8,14-15 B1-9,11-14,16-18 C1-3,6-9,14-16 D1-7,9-19 E1-4,6-9,11-20 F1-11,13-20 G2-5,7-20 H1-10,13-20 I11-20 J1-2,8-10,12-13,15-17",
        "3: A1,5-8,11-13 C4-13 D1-20 E1-20 F1-2,4-19 G1-9,11-14,16-20 H2,4-7,9-16,18-20 I8-10,17-18 J12-14,18-19",
        "4: A3,11-20 B1-2,4-9,11-13,16-18 C1-2,5-6,9-10,12-17,19-20 D1-20 E1-20 F1-10,12-13,15-17,19-20 G2-3,5-8,10-20 H1-10,12-20 I2-4,6-9,11-20 J1-2,4-9,14-15",
        "5: D2,5-8,11-13,17-18 E1-10,13-18 F2-7,11-12,16-18 G6-7,12-14,17-18,20 H3-5,7-8,16-19",
        "6: A13-16,18-19 B9-10,13-15 D2-4,7-9,11-12,16-19 E1-5,8-17 F1-20 G2-13,16-18 H1-6,8-10,12-17,19-20 I17 J3-4",
        "7: D4-6,11-19 E6-10,12-18 F2-3,9-14,16-18 G2-6,8-12,15-16,18-19 H5-7,11-20 I4-7,11-13",
        "8: B16-17 C8-10,13-19 D1-3,5-17,19-20 E1-5,7-9,11-18,20 F2,4-10,13-14,16-20 G1-5,7-10,12-20 H1-9,11-17,19-20 I9-10,12-14,16-17 J3-4",
        "9: A6-9,13-18 B14-18 C15-20 D1-2,6-7,9-14,16-20 E1-5,7-19 F2-3,6-7,9-14,16-19 G1-2,4,6-8,10,12-20 H2-4,6-9,13-20 I1-2,12-17,19-20 J11-13,16-19",
        "10: A15-16 B1-3,5-7,12-15,17-19 C2-9,12-15,18-20 D1-20 E1-20 F1-20 G1-20 H2-3,5-9,11-20 I1-6,8-9,12-19 J3,5-6,8-10,13-17,19-20",
        "11: A3-4,6-7,9-10,12-15,17-18 B2-3,13-20 C3-5,7-9 D5-20 E1-20 F1-10,12-15,17-20 G1-20 H1-8,10-20 I6-9 J5-7",
        "12: A1-20 B1-19 C1-2,4-5,7-10 D1-20 E1-20 F1-20 G1-20 H1-20 I1-2,11-12,15-16,18-20 J3-4,6-8,12-20",
        "13: A1-4 C12-13 D10-12 E9-20 F1-6,8-9,12-13,15-18 G1-3,5-6,8-10,13-15,17,19-20 H1,3-4,6-9,12-18",
        "14: A3-8 C16-19 D1-20 E1-20 F1-6,8-9,11-20 G1-2,4-6,8-10,13-14,16,18-19 H1-7,9,12-20 I6-7 J3-6",
    ];

    private async Task AddHallOneScreeningsAsync()
    {
        var movie = new Movie
        {
            Title = "A pinned film", Synopsis = "Synopsis", DurationMinutes = 100, AgeRating = "12", CreatedAt = Now,
        };
        _db.Movies.Add(movie);
        var n = 0;
        foreach (var offset in new[] { -33, -4, -1, 1, 2, 3, 5 })
        {
            foreach (var startsAt in new[] { At(offset, 18, 30), At(offset, 21, 0) })
            {
                _db.Screenings.Add(new Screening
                {
                    Id = Guid.Parse($"5ea7c000-0000-0000-0000-{++n:D12}"),
                    MovieId = movie.Id,
                    AuditoriumId = HallLayout.AuditoriumId,
                    StartsAt = startsAt,
                    EndsAt = startsAt.AddMinutes(115),
                    Price = 8.50m,
                    Status = ScreeningStatus.Scheduled,
                    CreatedAt = Now,
                });
            }
        }

        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
    }

    /// <summary>One line per Hall 1 screening: its number and its sold seats, as "D1-4,7" per row.</summary>
    private async Task<List<string>> HallOneSoldAsync()
    {
        var sold = await _db.SeatReservations.AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Sold)
            .Join(_db.Seats.Where(s => s.AuditoriumId == HallLayout.AuditoriumId), r => r.SeatId, s => s.Id,
                (r, s) => new { r.ScreeningId, s.Row, s.Number })
            .ToListAsync(Ct);
        return
        [
            .. sold.GroupBy(s => s.ScreeningId).OrderBy(g => g.Key.ToString(), StringComparer.Ordinal).Select(screening =>
                $"{int.Parse(screening.Key.ToString()[^12..])}: " + string.Join(' ', screening
                    .GroupBy(s => s.Row).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(row => row.Key + Ranges(row.Select(s => s.Number))))),
        ];

        static string Ranges(IEnumerable<int> numbers) => string.Join(',', numbers
            .Order()
            .Select((number, i) => (number, run: number - i))
            .GroupBy(x => x.run, x => x.number)
            .Select(run => run.Count() == 1 ? $"{run.First()}" : $"{run.First()}-{run.Last()}"));
    }

    [Fact]
    public async Task Hall_1_sells_the_seats_it_always_sold()
    {
        await AddHallOneScreeningsAsync();

        await SellFortnightAsync();
        await SellHistoryAsync();

        Assert.Equal(HallOneSales, await HallOneSoldAsync());
    }

    [Fact]
    public async Task Hall_1_sells_the_same_with_the_other_halls_next_to_it()
    {
        await AddHallOneScreeningsAsync();
        await DemoHalls.EnsureAsync(_db, Now, Ct);
        var movie = await _db.Movies.Select(m => m.Id).SingleAsync(Ct);
        foreach (var hall in DemoHalls.Ids.Skip(1))
        {
            foreach (var offset in new[] { -33, -4, -1, 1, 2, 3, 4, 5 })
            {
                _db.Screenings.Add(new Screening
                {
                    MovieId = movie,
                    AuditoriumId = hall,
                    StartsAt = At(offset, 17, 0),
                    EndsAt = At(offset, 19, 0),
                    Price = 8.50m,
                    Status = ScreeningStatus.Scheduled,
                    CreatedAt = Now,
                });
            }
        }

        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();

        await SellFortnightAsync();
        await SellHistoryAsync();

        Assert.Equal(HallOneSales, await HallOneSoldAsync());
        var customer = (await _users.FindByEmailAsync("customer@seatline.dev"))!.Id;
        var seats = await _db.Orders.AsNoTracking().Where(o => o.UserId == customer)
            .SelectMany(o => o.Seats).Select(s => s.SeatId).ToListAsync(Ct);
        Assert.Equal(4, seats.Count);
        Assert.Equal(
            new[] { HallLayout.SeatId("F", 9), HallLayout.SeatId("F", 10) }.Order(), seats.Distinct().Order());
        Assert.Equal(16, await _db.Screenings.CountAsync(
            s => s.AuditoriumId != HallLayout.AuditoriumId && _db.Orders.Any(o => o.ScreeningId == s.Id), Ct));
    }

    // --- The halls -----------------------------------------------------------------------------

    private Task<List<Auditorium>> HallsAsync() => _db.Auditoriums.AsNoTracking()
        .Include(a => a.Seats).OrderBy(a => a.Name).ToListAsync(Ct);

    private async Task AddHallAsync(string name)
    {
        _db.Auditoriums.Add(new Auditorium
        {
            Id = Guid.NewGuid(),
            Name = name,
            Lines = 1,
            Columns = 1,
            Capacity = 1,
            Seats = [new Seat { Id = Guid.NewGuid(), Row = "A", Number = 1 }],
        });
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task A_cinema_with_one_hall_gets_the_other_two()
    {
        Assert.Equal(2, await DemoHalls.EnsureAsync(_db, Now, Ct));
        Assert.Equal(0, await DemoHalls.EnsureAsync(_db, Now, Ct));

        var halls = await HallsAsync();
        Assert.Equal(["Hall 1", "Hall 2", "Hall 3"], halls.Select(h => h.Name));
        Assert.Equal(DemoHalls.Ids, halls.Select(h => h.Id));
        Assert.Equal([200, 104, 46], halls.Select(h => h.Capacity));
        Assert.All(halls, h => Assert.True(h.Active));
        Assert.All(halls, h => Assert.Equal(h.Capacity, h.Seats.Count));
        Assert.All(halls.Zip(DemoHalls.All), pair =>
        {
            var (stored, demo) = pair;
            Assert.Equal(
                demo.Plan.ToLines(), HallPlan.FromSeats(stored.Lines, stored.Columns, stored.Seats).ToLines());
            Assert.Equal(demo.Seats.Select(s => s.Id).Order(), stored.Seats.Select(s => s.Id).Order());
        });
        Assert.Equal(
            [
                "____SSSSSSSS____", "SSS_SSSSSSSS_SSS", "SSS_SSSSSSSS_SSS", "SSS_SSSSSSSS_SSS", "________________",
                "SSS_SSSSSSSS_SSS", "SSS_SSSSSSSS_SSS", "SSS_SSSSSSSS_SSS", "AA__SSSSSSSS__AA",
            ],
            DemoHalls.All[1].Plan.ToLines());
        Assert.Equal(
            ["__SSSSS__", "_SSSSSSS_", "SSSSSSSSS", "SSSSSSSSS", "SSSSSSSSS", "AA_SSS_AA"],
            DemoHalls.All[2].Plan.ToLines());
        Assert.Equal(["H", "F"], halls.Skip(1).Select(h => h.Seats.Max(s => s.Row)));
    }

    [Fact]
    public async Task A_cinema_with_two_halls_is_left_alone()
    {
        await AddHallAsync("Sala Azul");

        Assert.Equal(0, await DemoHalls.EnsureAsync(_db, Now, Ct));

        Assert.Equal(["Hall 1", "Sala Azul"], (await HallsAsync()).Select(h => h.Name));
    }

    [Fact]
    public async Task A_hall_being_created_meanwhile_counts()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var other = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await other.Database.BeginTransactionAsync(Ct);
        await AdvisoryLocks.AcquireAsync(other, AdvisoryLocks.HallChanges(), Ct);

        var adding = DemoHalls.EnsureAsync(_db, Now, Ct);
        await DatabaseLocks.WaitForAdvisoryWaitersAsync(other, AdvisoryLocks.HallChanges(), 1, adding);
        other.Auditoriums.Add(TestHalls.New("Sala Azul"));
        await other.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal(0, await adding);
        Assert.Equal(["Hall 1", "Sala Azul"], (await HallsAsync()).Select(h => h.Name));
    }

    [Fact]
    public async Task A_demo_hall_whose_name_is_taken_is_not_added()
    {
        await _db.Auditoriums.ExecuteUpdateAsync(s => s.SetProperty(a => a.Name, "hall 2"), Ct);

        Assert.Equal(1, await DemoHalls.EnsureAsync(_db, Now, Ct));

        Assert.Equal([HallLayout.AuditoriumId, DemoHalls.Ids[2]], (await HallsAsync()).Select(h => h.Id).Order());
    }

    // --- The programme -------------------------------------------------------------------------

    private async Task SeedCatalogAsync(bool history = false)
    {
        await DemoCatalogSeeder.SeedAsync(_db, _clock, Options, Ct);
        if (history)
        {
            await DemoCatalogSeeder.SeedHistoryAsync(_db, _clock, Options, Ct);
        }

        _db.ChangeTracker.Clear();
    }

    private static DateOnly LocalDay(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Madrid).DateTime);

    /// <summary>A hall's screenings on each day from today + <paramref name="first"/> to today + <paramref name="last"/>.</summary>
    private async Task<List<int>> PerDayAsync(Guid hall, int first, int last, DateOnly? today = null)
    {
        var days = (await _db.Screenings.AsNoTracking().Where(s => s.AuditoriumId == hall)
            .Select(s => s.StartsAt).ToListAsync(Ct)).CountBy(LocalDay).ToDictionary();
        return
        [
            .. Enumerable.Range(first, last - first + 1).Select(offset => days.GetValueOrDefault((today ?? Today).AddDays(offset))),
        ];
    }

    [Theory]
    [InlineData("2041-06-12T10:00:00Z")]
    [InlineData("2041-11-13T11:00:00Z")] // the clocks went back within its history
    public async Task Every_day_has_four_two_and_two_screenings_and_no_film_in_two_halls_at_once(string at)
    {
        var now = DateTimeOffset.Parse(at);
        _clock.SetUtcNow(now);
        await SeedCatalogAsync(history: true);

        foreach (var (hall, perDay) in DemoHalls.Ids.Zip([4, 2, 2]))
        {
            Assert.All(
                await PerDayAsync(
                    hall, -7 * DemoCatalogSeeder.HistoryWeeks, DemoCatalogSeeder.DaysAhead - 1, LocalDay(now)),
                count => Assert.Equal(perDay, count));
        }

        var screenings = await _db.Screenings.AsNoTracking().ToListAsync(Ct);
        foreach (var film in screenings.GroupBy(s => s.MovieId))
        {
            var runs = film.OrderBy(s => s.StartsAt).ToList();
            Assert.All(runs.Zip(runs.Skip(1)), pair => Assert.True(
                pair.Second.StartsAt >= pair.First.EndsAt, $"{pair.First.StartsAt:u} and {pair.Second.StartsAt:u}"));
        }

        // Each hall has times of its own.
        Assert.Equal(8, screenings.Select(s => TimeZoneInfo.ConvertTime(s.StartsAt, Madrid).TimeOfDay).Distinct().Count());
    }

    [Fact]
    public async Task A_film_that_another_hall_is_showing_is_replaced_by_the_next_one()
    {
        await SeedCatalogAsync();
        var film = await _db.Screenings.Where(s => s.AuditoriumId == DemoHalls.Ids[1] && s.StartsAt > Now)
            .OrderBy(s => s.StartsAt).Select(s => new { s.MovieId, s.StartsAt, s.EndsAt }).FirstAsync(Ct);
        await _db.Screenings.ExecuteDeleteAsync(Ct);
        await AddHallAsync("Sala Azul");
        _db.Screenings.Add(new Screening
        {
            MovieId = film.MovieId,
            AuditoriumId = await _db.Auditoriums.Where(a => a.Name == "Sala Azul").Select(a => a.Id).SingleAsync(Ct),
            StartsAt = film.StartsAt,
            EndsAt = film.EndsAt,
            Price = 8.50m,
            Status = ScreeningStatus.Scheduled,
            CreatedAt = Now,
        });
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();

        await SeedCatalogAsync();

        var instead = await _db.Screenings.AsNoTracking()
            .SingleAsync(s => s.AuditoriumId == DemoHalls.Ids[1] && s.StartsAt == film.StartsAt, Ct);
        Assert.NotEqual(film.MovieId, instead.MovieId);
    }

    [Fact]
    public async Task An_inactive_hall_gets_only_its_past_screenings()
    {
        await DemoHalls.EnsureAsync(_db, Now, Ct);
        await _db.Auditoriums.Where(a => a.Id != DemoHalls.Ids[2])
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Active, false), Ct);

        await SeedCatalogAsync();
        await SellFortnightAsync();

        foreach (var (hall, perDay) in DemoHalls.Ids.Zip([4, 2, 2]))
        {
            Assert.All(await PerDayAsync(hall, -DemoCatalogSeeder.DaysBack, -1), count => Assert.Equal(perDay, count));
            Assert.All(
                await PerDayAsync(hall, 0, DemoCatalogSeeder.DaysAhead - 1),
                count => Assert.Equal(hall == DemoHalls.Ids[2] ? perDay : 0, count));
        }

        Assert.Equal(0, await _db.Screenings.CountAsync(s => !_db.Orders.Any(o => o.ScreeningId == s.Id), Ct));
    }

    // --- Their sales ---------------------------------------------------------------------------

    [Fact]
    public async Task Each_hall_sells_its_own_seats_in_groups_that_sit_together()
    {
        await SeedCatalogAsync();
        await SellFortnightAsync();

        var hallOf = await _db.Screenings.ToDictionaryAsync(s => s.Id, s => s.AuditoriumId, Ct);
        var orders = (await _db.Orders.AsNoTracking().Include(o => o.Seats).ToListAsync(Ct))
            .ToLookup(o => hallOf[o.ScreeningId], o => o.Seats);
        foreach (var hall in DemoHalls.All)
        {
            var seats = hall.Seats.ToDictionary(s => s.Id);
            Assert.All(orders[hall.Id].SelectMany(o => o), sold => Assert.Equal(
                (seats[sold.SeatId].Row, seats[sold.SeatId].Number), (sold.Row, sold.Number)));

            var groups = orders[hall.Id].Where(o => o.Count > 1)
                .Select(o => o.Select(s => seats[s.SeatId]).OrderBy(s => s.Row).ThenBy(s => s.Column).ToList()).ToList();
            var together = groups.Count(g => g[^1].Row == g[0].Row && g[^1].Column - g[0].Column == g.Count - 1);
            Assert.True(together >= groups.Count * 0.9, $"{hall.Name}: {together} of {groups.Count} groups sit together");

            // Usually in the middle rows.
            var (first, last) = hall.Plan.Capacity switch { 200 => ('D', 'H'), 104 => ('C', 'F'), _ => ('B', 'D') };
            var rows = orders[hall.Id].SelectMany(o => o).Select(s => s.Row[0]).ToList();
            var middle = rows.Count(row => row >= first && row <= last);
            Assert.True(middle > rows.Count / 2, $"{hall.Name}: {middle} of {rows.Count} seats in the middle rows");
        }
    }

    [Theory]
    [InlineData(200, 30)]
    [InlineData(104, 16)]
    [InlineData(46, 7)]
    [InlineData(1, 1)]
    public void Fifteen_percent_of_a_hall_stays_free_rounded_up(int capacity, int free) =>
        Assert.Equal(free, DemoSalesSeeder.FreeSeatsUpcoming(capacity));

    // --- Their creation in the activity log, and a database that is not new --------------------

    [Fact]
    public async Task A_cinema_with_the_history_of_Hall_1_gets_the_other_halls_filled_on_the_next_start()
    {
        // As the version with a single hall left it: Hall 1's fortnight and history, sold and logged.
        await SeedCatalogAsync(history: true);
        await _db.Screenings.Where(s => s.AuditoriumId != HallLayout.AuditoriumId).ExecuteDeleteAsync(Ct);
        await _db.Auditoriums.Where(a => a.Id != HallLayout.AuditoriumId).ExecuteDeleteAsync(Ct);
        await SellFortnightAsync();
        await SellHistoryAsync();
        await SeedActivityAsync();
        Assert.Equal(0, await _db.ActivityEntries.CountAsync(e => e.Action == ActivityActions.HallCreated, Ct));
        var before = await HallOneRowsAsync();

        for (var start = 0; start < 2; start++)
        {
            await SeedCatalogAsync(history: true);
            await SellFortnightAsync();
            await SellHistoryAsync();
            Assert.Equal(0, await SeedActivityAsync());

            Assert.Equal(before, await HallOneRowsAsync());
        }

        foreach (var hall in DemoHalls.Ids.Skip(1))
        {
            Assert.All(
                await PerDayAsync(hall, -7 * DemoCatalogSeeder.HistoryWeeks, DemoCatalogSeeder.DaysAhead - 1),
                count => Assert.Equal(2, count));
        }

        Assert.Equal(0, await _db.Screenings.CountAsync(s => !_db.Orders.Any(o => o.ScreeningId == s.Id), Ct));
        await AssertHallsLoggedAsync();
    }

    [Fact]
    public async Task The_seeded_activity_has_the_creation_of_halls_2_and_3()
    {
        await SeedCatalogAsync();
        Assert.Equal(0, await _db.ActivityEntries.CountAsync(Ct)); // an entry would count as "already seeded"

        await SeedActivityAsync();

        await AssertHallsLoggedAsync();
    }

    private async Task AssertHallsLoggedAsync()
    {
        var admin = (await _users.FindByEmailAsync("admin@seatline.dev"))!;
        var entries = await _db.ActivityEntries.AsNoTracking().Where(e => e.Action == ActivityActions.HallCreated)
            .OrderBy(e => e.SubjectLabel).ToListAsync(Ct);
        Assert.Equal(["Hall 2", "Hall 3"], entries.Select(e => e.SubjectLabel));
        Assert.Equal(DemoHalls.Ids.Skip(1), entries.Select(e => e.SubjectId!.Value));
        Assert.Equal(["""{"capacity":104}""", """{"capacity":46}"""], entries.Select(e => e.Data.Replace(" ", "")));
        Assert.All(entries, e => Assert.Equal((admin.Id, admin.DisplayName, Now), (e.ActorId, e.ActorName, e.At)));
    }

    private async Task<int> SeedActivityAsync()
    {
        var written = await DemoActivitySeeder.SeedAsync(
            _db,
            _scope.ServiceProvider.GetRequiredService<TicketDocuments>(),
            _scope.ServiceProvider.GetRequiredService<TicketEmailComposer>(),
            Now,
            Ct);
        _db.ChangeTracker.Clear();
        return written;
    }

    /// <summary>Every column of every screening, order, order seat, ticket and reservation of Hall 1.</summary>
    private async Task<List<string>> HallOneRowsAsync()
    {
        var rows = await _db.Database.SqlQuery<string>($"""
            WITH hall AS (SELECT * FROM "Screenings" WHERE "AuditoriumId" = {HallLayout.AuditoriumId})
            SELECT 'screening ' || to_jsonb(s)::text AS "Value" FROM hall s
            UNION ALL SELECT 'order ' || to_jsonb(o)::text FROM "Orders" o JOIN hall ON hall."Id" = o."ScreeningId"
            UNION ALL SELECT 'order seat ' || to_jsonb(os)::text FROM "OrderSeats" os
                JOIN "Orders" o ON o."Id" = os."OrderId" JOIN hall ON hall."Id" = o."ScreeningId"
            UNION ALL SELECT 'ticket ' || to_jsonb(t)::text FROM "Tickets" t JOIN hall ON hall."Id" = t."ScreeningId"
            UNION ALL SELECT 'reservation ' || to_jsonb(r)::text FROM "SeatReservations" r
                JOIN hall ON hall."Id" = r."ScreeningId"
            """).ToListAsync(Ct);
        Assert.Equal(
            ["order", "reservation", "screening", "ticket"],
            rows.Select(r => r.Split(' ')[0]).Distinct().Order(StringComparer.Ordinal));
        return [.. rows.Order(StringComparer.Ordinal)];
    }
}
