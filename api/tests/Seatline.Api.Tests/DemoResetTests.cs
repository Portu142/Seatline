using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Controllers;
using Seatline.Api.Data;
using Seatline.Api.Demo;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Users;

namespace Seatline.Api.Tests;

/// <summary>
/// One public demo (database and host) for the whole class, because seeding one takes seconds. Its clock stands still
/// at the real time, so tokens stay valid: tests make a reset due by moving <c>LastResetAt</c> back instead. The timer
/// and the history seeding are left out of the host, so nothing resets or seeds behind a test's back.
/// </summary>
public sealed class DemoResetFixture(SeatlineApiFactory factory) : IAsyncLifetime
{
    public const string Key = "demo-reset-key-only-for-tests-0123456789";
    public const string WebOrigin = "https://web.seatline.test";

    private readonly string _database = $"reset_{Guid.NewGuid():N}";

    public DateTimeOffset Now { get; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    public SeatlineApiFactory Factory => factory;

    public string ConnectionString { get; private set; } = null!;

    public WebApplicationFactory<Program> Host { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var admin = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Pooling = false };
        await using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_database}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        ConnectionString = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = _database }
            .ConnectionString;
        Host = NewHost(("Demo:ResetKey", Key));
        using var client = Host.CreateClient(); // starts it
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    public WebApplicationFactory<Program> NewHost(params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", ConnectionString);
            builder.UseSetting("Demo:Public", "true");
            builder.UseSetting("Seed:DemoCatalog", "true");
            builder.UseSetting("Jwt:AccessTokenMinutes", "120");
            builder.UseSetting("Cors:AllowedOrigins:0", WebOrigin);
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
                foreach (var background in new[] { typeof(DemoHistoryService), typeof(DemoResetService) })
                {
                    services.Remove(services.Single(d =>
                        d.ServiceType == typeof(IHostedService) && d.ImplementationType == background));
                }
            });
        });
}

/// <summary>The reset of the public demo: what it erases, when, and what visitors get meanwhile.</summary>
[Collection(ApiCollection.Name)]
public sealed class DemoResetTests(DemoResetFixture demo) : IClassFixture<DemoResetFixture>, IAsyncLifetime
{
    private const string VisitorFilm = "A visitor's film";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DemoReset Reset => demo.Host.Services.GetRequiredService<DemoReset>();

    private DemoPause Pause => demo.Host.Services.GetRequiredService<DemoPause>();

    /// <summary>Every test starts on a complete demo whose last reset is now, whatever the one before did.</summary>
    public async ValueTask InitializeAsync()
    {
        await StopFailingAsync();
        await ExecuteAsync(
            """
            INSERT INTO "DemoState" ("Id", "LastResetAt", "SeedingPending") VALUES (1, now(), false)
            ON CONFLICT DO NOTHING
            """);
        if (await IsCleanAsync())
        {
            await SetLastResetAsync(TimeSpan.Zero);
        }
        else
        {
            await Reset.RunNowAsync(Ct);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // --- Database helpers ----------------------------------------------------------------------

    private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var scope = demo.Host.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(demo.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private Task SetLastResetAsync(TimeSpan ago) => WithDbAsync(db => db.DemoStates.ExecuteUpdateAsync(
        s => s.SetProperty(x => x.LastResetAt, demo.Now - ago).SetProperty(x => x.SeedingPending, false), Ct));

    private Task<DemoState?> MarkAsync() => WithDbAsync(db => db.DemoStates.AsNoTracking().SingleOrDefaultAsync(Ct));

    private Task<List<string>> TitlesAsync() =>
        WithDbAsync(db => db.Movies.OrderBy(m => m.Title).Select(m => m.Title).ToListAsync(Ct));

    /// <summary>Makes every insert into a table fail, like a constraint would.</summary>
    private Task FailInsertsAsync(string table) => ExecuteAsync(
        $"""
        CREATE OR REPLACE FUNCTION test_refuse() RETURNS trigger LANGUAGE plpgsql
            AS $$ BEGIN RAISE EXCEPTION 'refused by the test'; END $$;
        CREATE TRIGGER test_refuse BEFORE INSERT ON "{table}" FOR EACH ROW EXECUTE FUNCTION test_refuse();
        """);

    private Task StopFailingAsync() => ExecuteAsync(
        "DROP FUNCTION IF EXISTS test_refuse() CASCADE; DROP FUNCTION IF EXISTS test_visitor() CASCADE");

    /// <summary>Whether the background history is still owed.</summary>
    private Task<bool> HistoryPendingAsync() => WithDbAsync(async db => (await db.Database.SqlQueryRaw<bool>(
        """SELECT coalesce((to_jsonb(d) ->> 'HistoryPending')::boolean, false) AS "Value" FROM "DemoState" d""")
        .ToListAsync(Ct))[0]);

    /// <summary>A transaction of someone else that holds a table until the result is disposed.</summary>
    private async Task<NpgsqlConnection> HoldTableAsync(string table, string mode)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(demo.ConnectionString)
        {
            Pooling = false,
        }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"BEGIN; LOCK TABLE \"{table}\" IN {mode} MODE", connection);
        await command.ExecuteNonQueryAsync(Ct);
        return connection;
    }

    /// <summary>How many sessions of this database wait for a lock that matches the condition.</summary>
    private async Task<long> WaitingAsync(string condition)
    {
        await using var connection = new NpgsqlConnection(demo.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"""
            SELECT count(*) FROM pg_locks
            WHERE NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                AND {condition}
            """,
            connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private Task AddVisitorFilmAsync() => WithDbAsync(db =>
    {
        db.Movies.Add(new Movie
        {
            Title = VisitorFilm,
            Synopsis = "Synopsis",
            DurationMinutes = 100,
            AgeRating = "12",
            CreatedAt = demo.Now,
        });
        return db.SaveChangesAsync(Ct);
    });

    private async Task<Dictionary<string, long>> CountsAsync()
    {
        await using var connection = new NpgsqlConnection(demo.ConnectionString);
        await connection.OpenAsync(Ct);
        var counts = new Dictionary<string, long>();
        foreach (var table in DemoReset.ErasedTables.Concat(DemoReset.KeptTables))
        {
            await using var command = new NpgsqlCommand($"SELECT count(*) FROM \"{table}\"", connection);
            counts[table] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return counts;
    }

    private static readonly string[] OriginalTitles =
    [
        "Midnight Tram to Nowhere", "Orbit of the Last Quiet Hour", "Paper Moons over Valparo", "Saffron and Static",
        "The Glass Orchard", "The Lighthouse Cartographer",
    ];

    private static readonly string[] SeededEmails =
    [
        .. DatabaseInitializer.DemoAccounts.Select(a => a.Email)
            .Concat(Enumerable.Range(1, DemoSalesSeeder.AudienceCount).Select(DemoSalesSeeder.AudienceEmail))
            .Order(StringComparer.Ordinal),
    ];

    private Task<List<string?>> EmailsAsync() => WithDbAsync(db => db.Users.Select(u => u.Email).ToListAsync(Ct));

    private async Task<bool> IsCleanAsync() =>
        await MarkAsync() is { SeedingPending: false }
        && (await EmailsAsync()).Order(StringComparer.Ordinal).SequenceEqual(SeededEmails)
        && (await TitlesAsync()).Order(StringComparer.Ordinal).SequenceEqual(OriginalTitles)
        && (await HallsAsync()).SequenceEqual(OriginalHalls)
        && await WithDbAsync(db => db.Orders.AnyAsync(Ct));

    /// <summary>One line per hall and per seat, with everything that can be changed in them.</summary>
    private static List<string> Describe(IEnumerable<Auditorium> halls) =>
    [
        .. halls.OrderBy(h => h.Id).SelectMany(h => h.Seats
            .OrderBy(s => s.Id)
            .Select(s => $"{s.Id} {s.AuditoriumId} {s.Row}{s.Number} {s.Line} {s.Column} {s.Kind}")
            .Prepend($"{h.Id} {h.Name} {h.Lines} {h.Columns} {h.Capacity} {h.Active}")),
    ];

    private static readonly List<string> OriginalHalls = Describe(DemoHalls.All.Select(h => h.ToAuditorium()));

    private async Task<List<string>> HallsAsync() =>
        Describe(await WithDbAsync(db => db.Auditoriums.AsNoTracking().Include(h => h.Seats).ToListAsync(Ct)));

    /// <summary>Only what a first start seeds is there.</summary>
    private async Task AssertCleanDemoAsync()
    {
        Assert.Equal(SeededEmails, (await EmailsAsync()).Order(StringComparer.Ordinal));
        Assert.Equal(OriginalTitles, (await TitlesAsync()).Order(StringComparer.Ordinal));
        Assert.Equal(OriginalHalls, await HallsAsync());
        Assert.Equal(
            JsonSerializer.Serialize(DefaultTicketTypes.All()),
            JsonSerializer.Serialize(
                await WithDbAsync(db => db.TicketTypes.AsNoTracking().OrderBy(t => t.SortOrder).ToListAsync(Ct))));
        Assert.Equal(
            [DemoCatalogSeeder.DemoCouponCode], await WithDbAsync(db => db.Coupons.Select(c => c.Code).ToListAsync(Ct)));
        Assert.Equal(0, await WithDbAsync(db => db.Screenings.CountAsync(s => s.Status == ScreeningStatus.Cancelled, Ct)));
        Assert.True(await WithDbAsync(db => db.Screenings.CountAsync(s => s.StartsAt > demo.Now, Ct)) > 20);
        Assert.Equal(0, await WithDbAsync(db => db.SeatReservations.CountAsync(r => r.Status == ReservationStatus.Held, Ct)));
        Assert.Equal(0, await WithDbAsync(db => db.SeatReservations.CountAsync(
            r => !db.Users.Any(u => u.Id == r.UserId), Ct)));
        Assert.True(await WithDbAsync(db => db.Orders.AnyAsync(Ct)));
        Assert.Equal(0, await WithDbAsync(db => db.Orders.CountAsync(
            o => (o.UserId != null && !db.Users.Any(u => u.Id == o.UserId))
                || (o.SoldById != null && !db.Users.Any(u => u.Id == o.SoldById)), Ct)));
        Assert.False((await MarkAsync())!.SeedingPending);
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var waited = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(waited.Elapsed < Patience, $"Timed out waiting until {what}.");
            await Task.Delay(50, Ct);
        }
    }

    // --- HTTP helpers --------------------------------------------------------------------------

    private async Task<HttpClient> SignInAsync(string email)
    {
        var client = demo.Host.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(email, SeatlineApiFactory.DemoPassword), Ct);
        response.EnsureSuccessStatusCode();
        return Authorize(client, (await response.Content.ReadFromJsonAsync<AuthResponse>(Ct))!);
    }

    private async Task<HttpClient> RegisterAsync(string email)
    {
        var client = demo.Host.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/register", new RegisterRequest(email, SeatlineApiFactory.DemoPassword, "A visitor"), Ct);
        response.EnsureSuccessStatusCode();
        return Authorize(client, (await response.Content.ReadFromJsonAsync<AuthResponse>(Ct))!);
    }

    private static HttpClient Authorize(HttpClient client, AuthResponse auth)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private static async Task OkAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static HttpRequestMessage ResetRequest(string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/demo/reset");
        if (key is not null)
        {
            request.Headers.Add("X-Demo-Reset-Key", key);
        }

        return request;
    }

    private Task<List<Guid>> FreeSeatsAsync(Guid screeningId) => WithDbAsync(db => db.Seats
        .Where(s => db.Screenings.Any(x => x.Id == screeningId && x.AuditoriumId == s.AuditoriumId)
            && !db.SeatReservations.Any(r => r.ScreeningId == screeningId && r.SeatId == s.Id))
        .OrderBy(s => s.Row).ThenBy(s => s.Number)
        .Select(s => s.Id)
        .ToListAsync(Ct));

    private Task<List<Guid>> UpcomingScreeningsAsync() => WithDbAsync(db => db.Screenings
        .Where(s => s.StartsAt > demo.Now.AddDays(1)).OrderBy(s => s.StartsAt).Select(s => s.Id).ToListAsync(Ct));

    /// <summary>The first upcoming screening with at least <paramref name="count"/> free seats, and those seats.</summary>
    private async Task<(Guid Screening, List<Guid> Seats)> ScreeningWithFreeSeatsAsync(int count)
    {
        foreach (var screening in await UpcomingScreeningsAsync())
        {
            var seats = await FreeSeatsAsync(screening);
            if (seats.Count >= count)
            {
                return (screening, seats);
            }
        }

        throw new InvalidOperationException($"No upcoming screening has {count} free seats.");
    }

    // --- What is erased ------------------------------------------------------------------------

    [Fact]
    public async Task Every_table_is_either_erased_or_kept()
    {
        var model = await WithDbAsync(db => Task.FromResult(
            db.Model.GetEntityTypes().Select(t => t.GetTableName()!).Distinct().ToList()));

        Assert.Empty(DemoReset.ErasedTables.Intersect(DemoReset.KeptTables));
        Assert.Equal(
            model.Order(StringComparer.Ordinal),
            DemoReset.ErasedTables.Concat(DemoReset.KeptTables).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["AspNetRoleClaims", "AspNetRoles", "DemoState"],
            DemoReset.KeptTables.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_reset_undoes_what_a_visitor_did()
    {
        using var admin = await SignInAsync("admin@seatline.dev");
        using var visitor = await RegisterAsync("visitor@example.com");
        var film = await WithDbAsync(db => db.Movies.AsNoTracking().FirstAsync(Ct));
        var screenings = await UpcomingScreeningsAsync();
        await OkAsync(admin.PostAsJsonAsync(
            "/api/admin/users", new CreateStaffRequest("boss@example.com", "Sup3rSecret!", "Boss", Roles.Admin), Ct));
        await OkAsync(admin.PutAsJsonAsync(
            $"/api/admin/movies/{film.Id}", new MovieRequest("Renamed", "Changed", film.DurationMinutes, "18", null), Ct));
        await OkAsync(admin.PostAsJsonAsync($"/api/admin/screenings/{screenings[0]}/cancel", new { }, Ct));
        await OkAsync(admin.PutAsJsonAsync(
            $"/api/admin/ticket-types/{DefaultTicketTypes.ReducedId}", new TicketTypeRequest("Cheap", "Barata", 90, false, 7), Ct));
        await OkAsync(admin.PostAsync($"/api/admin/ticket-types/{DefaultTicketTypes.ReducedId}/deactivate", null, Ct));
        await OkAsync(admin.PostAsJsonAsync(
            "/api/admin/ticket-types", new TicketTypeRequest("Students", "Estudiantes", 40, true, 3), Ct));
        await OkAsync(admin.PostAsJsonAsync(
            "/api/admin/coupons", new CouponRequest("VISITOR1", "Percent", 20m, 5, null), Ct));
        var seats = await FreeSeatsAsync(screenings[1]);
        var held = await admin.PostAsJsonAsync($"/api/screenings/{screenings[1]}/holds", new CreateHoldRequest([seats[0]]), Ct);
        var hold = (await held.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        await OkAsync(admin.PostAsJsonAsync(
            "/api/admin/counter-sales",
            new CounterSaleRequest(hold.HoldId, [], null, PaymentMethods.Cash, "someone@example.com", null), Ct));
        await ExecuteAsync(
            """
            INSERT INTO "OfflineConflicts" ("Id", "TicketId", "ScreeningId", "Kind", "ScannedAt", "ScannedBy", "SentByUserId", "ReceivedAt")
                SELECT gen_random_uuid(), "Id", "ScreeningId", 'repeated', now(), 'Sara', gen_random_uuid(), now() FROM "Tickets" LIMIT 1
            """);
        Assert.Equal(1, await WithDbAsync(db => db.OfflineConflicts.CountAsync(Ct)));

        await Reset.RunNowAsync(Ct);

        await AssertCleanDemoAsync();
        Assert.Equal(0, await WithDbAsync(db => db.ActivityEntries.CountAsync(Ct)));
        Assert.Equal(0, await WithDbAsync(db => db.OfflineConflicts.CountAsync(Ct)));
        Assert.Equal(demo.Now, (await MarkAsync())!.LastResetAt);
        using var again = await SignInAsync("admin@seatline.dev");
        await OkAsync(again.GetAsync("/api/admin/users", Ct));
    }

    [Fact]
    public async Task A_visitors_hall_goes_and_the_demo_halls_are_as_at_first()
    {
        await ExecuteAsync(
            $"""
            INSERT INTO "Auditoriums" ("Id", "Name", "Lines", "Columns", "Capacity", "Active")
                VALUES ('5ea7a000-0000-0000-0000-000000000099', 'A visitor''s hall', 1, 1, 1, true);
            INSERT INTO "Seats" ("Id", "AuditoriumId", "Row", "Number", "Line", "Column", "Kind")
                VALUES (gen_random_uuid(), '5ea7a000-0000-0000-0000-000000000099', 'A', 1, 0, 0, 'Standard');
            UPDATE "Auditoriums" SET "Name" = 'Renamed' WHERE "Id" = '{HallLayout.AuditoriumId}';
            UPDATE "Auditoriums" SET "Active" = false WHERE "Id" = '{DemoHalls.Ids[1]}';
            UPDATE "Auditoriums" SET "Columns" = 29 WHERE "Id" = '{DemoHalls.Ids[2]}';
            UPDATE "Seats" SET "Column" = "Column" + 20, "Kind" = 'Accessible' WHERE "AuditoriumId" = '{DemoHalls.Ids[2]}';
            """);
        Assert.NotEqual(OriginalHalls, await HallsAsync());

        await Reset.RunNowAsync(Ct);

        await AssertCleanDemoAsync();
        Assert.Equal(DemoHalls.Ids, await WithDbAsync(db => db.Screenings
            .Select(s => s.AuditoriumId).Distinct().OrderBy(id => id).ToListAsync(Ct)));
    }

    [Theory]
    [InlineData("Auditoriums")]
    [InlineData("Seats")]
    public async Task A_reset_that_cannot_put_the_halls_back_erases_nothing(string table)
    {
        await AddVisitorFilmAsync();
        await FailInsertsAsync(table);
        var before = await CountsAsync();

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => Reset.RunNowAsync(Ct));

        Assert.Equal(before, await CountsAsync());
        Assert.False(Pause.IsOn);
        await StopFailingAsync();
        Assert.True(await Reset.RunIfDueAsync(Ct)); // still owed
        await AssertCleanDemoAsync();
    }

    [Fact]
    public async Task The_history_and_the_activity_log_come_back()
    {
        using var history = ActivatorUtilities.CreateInstance<DemoHistoryService>(demo.Host.Services);
        Task<bool> HasHistoryAsync() => WithDbAsync(async db =>
            await db.ActivityEntries.AnyAsync(Ct)
            && await db.Orders.AnyAsync(
                o => db.Screenings.Any(s => s.Id == o.ScreeningId && s.StartsAt < demo.Now.AddDays(-100)), Ct));
        await history.StartAsync(Ct);
        await UntilAsync(
            () => WithDbAsync(db => db.Screenings.AnyAsync(s => s.StartsAt < demo.Now.AddDays(-100), Ct)),
            "the history seeding is under way");

        await Reset.RunNowAsync(Ct); // it has to wait for the seeding that is running

        Assert.False(history.ExecuteTask!.IsCompleted);
        await AssertCleanDemoAsync();
        await UntilAsync(HasHistoryAsync, "the history is back after the reset");
        await history.StopAsync(Ct);
    }

    [Fact]
    public async Task What_a_visitor_does_before_the_history_ends_is_logged_once_and_the_activity_is_still_seeded()
    {
        await Reset.RunNowAsync(Ct);
        Assert.True(await HistoryPendingAsync());
        using var admin = await SignInAsync("admin@seatline.dev");
        using var customer = await SignInAsync("customer@seatline.dev");
        await OkAsync(admin.PostAsJsonAsync(
            "/api/admin/coupons", new CouponRequest("VISITOR1", "Percent", 20m, 5, null), Ct));
        await OkAsync(admin.PostAsJsonAsync(
            "/api/admin/ticket-types", new TicketTypeRequest("Students", "Estudiantes", 40, true, 3), Ct));
        await OkAsync(admin.PostAsJsonAsync(
            "/api/admin/movies", new MovieRequest(VisitorFilm, "Synopsis", 100, "12", null), Ct));
        var screening = (await UpcomingScreeningsAsync())[1];
        var held = await admin.PostAsJsonAsync(
            $"/api/screenings/{screening}/holds", new CreateHoldRequest([(await FreeSeatsAsync(screening))[0]]), Ct);
        var hold = (await held.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var sale = await admin.PostAsJsonAsync(
            "/api/admin/counter-sales", new CounterSaleRequest(hold.HoldId, [], null, PaymentMethods.Cash, null, null), Ct);
        var sold = (await sale.Content.ReadFromJsonAsync<CounterSaleDto>(Ct))!.OrderId;
        var customerId = await WithDbAsync(db => db.Users
            .Where(u => u.Email == "customer@seatline.dev").Select(u => u.Id).SingleAsync(Ct));
        Task<Guid> SeededOrderAsync(bool ofCustomer) => WithDbAsync(db => db.Orders
            .Where(o => o.Status == OrderStatus.Paid && o.Provider == PaymentProviders.Simulated
                && (o.UserId == customerId) == ofCustomer
                && !db.Refunds.Any(r => r.OrderId == o.Id)
                && db.Screenings.Any(s => s.Id == o.ScreeningId && s.StartsAt > demo.Now.AddDays(1)))
            .OrderBy(o => o.Id).Select(o => o.Id).FirstAsync(Ct));
        var cancelled = await SeededOrderAsync(ofCustomer: false);
        var byCustomer = await SeededOrderAsync(ofCustomer: true);
        await OkAsync(admin.PostAsJsonAsync($"/api/admin/orders/{cancelled}/cancel", new CancelOrderRequest(null), Ct));
        await OkAsync(customer.PostAsJsonAsync($"/api/orders/{byCustomer}/cancel", new CancelOrderRequest(null), Ct));

        using var history = ActivatorUtilities.CreateInstance<DemoHistoryService>(demo.Host.Services);
        await history.SeedAsync(Ct);

        var entries = await WithDbAsync(db => db.ActivityEntries.AsNoTracking().ToListAsync(Ct));
        Assert.All(entries.GroupBy(e => (e.Action, e.SubjectId)), g => Assert.Single(g));
        Assert.Single(entries, e => e.Action == ActivityActions.CouponCreated && e.SubjectLabel == "VISITOR1");
        Assert.Single(entries, e => e.Action == ActivityActions.TariffCreated && e.SubjectLabel == "Students");
        Assert.Single(entries, e => e.Action == ActivityActions.MovieCreated && e.SubjectLabel == VisitorFilm);
        Assert.Single(entries, e => e.Action == ActivityActions.CounterSold && e.SubjectId == sold);
        Assert.Single(entries, e => e.Action == ActivityActions.OrderCancelled && e.SubjectId == cancelled);
        Assert.Single(entries, e => e.Action == ActivityActions.CouponCreated && e.SubjectLabel == DemoCatalogSeeder.DemoCouponCode);
        Assert.Equal(3, entries.Count(e => e.Action == ActivityActions.TariffCreated));
        Assert.Equal(
            DemoHalls.Ids.Skip(1).Cast<Guid?>(),
            entries.Where(e => e.Action == ActivityActions.HallCreated).Select(e => e.SubjectId).Order());
        Assert.True(entries.Count(e => e.Action == ActivityActions.CounterSold) > 5);
        Assert.Single(entries, e => e.Action == ActivityActions.OrderAutoCancelled);
        var failed = await WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .Where(e => e.Status == OutgoingEmailStatus.Failed)
            .Join(db.Orders, e => e.OrderId, o => o.Id, (e, o) => new { e.Kind, o.UserId })
            .ToListAsync(Ct));
        Assert.Equal(
            [OutgoingEmailKind.Cancellation, OutgoingEmailKind.Confirmation], failed.Select(f => f.Kind).OrderBy(k => k.ToString()));
        Assert.All(failed, f => Assert.NotEqual(customerId, f.UserId));
        Assert.False(await HistoryPendingAsync());

        await history.SeedAsync(Ct); // as on a restart: nothing is owed, so nothing more is logged
        Assert.Equal(entries.Count, await WithDbAsync(db => db.ActivityEntries.CountAsync(Ct)));
    }

    [Fact]
    public async Task A_history_that_failed_is_retried_without_pausing_requests()
    {
        await Reset.RunNowAsync(Ct);
        await FailInsertsAsync("Screenings");
        var logs = new LogCapture();
        using var history = ActivatorUtilities.CreateInstance<DemoHistoryService>(
            demo.Host.Services, new Logger<DemoHistoryService>(new LoggerFactory([logs])));
        await history.StartAsync(Ct);
        // The start and the reset each ask for the history once; let both fail before anything is repaired.
        await UntilAsync(() => Task.FromResult(logs.Entries.Count >= 2), "the history has failed");
        Assert.True(await HistoryPendingAsync());
        await StopFailingAsync();

        Assert.False(await Reset.RunIfDueAsync(Ct));

        await UntilAsync(
            async () =>
            {
                Assert.False(Pause.IsOn);
                return !await HistoryPendingAsync();
            },
            "the history has been retried");
        Assert.True(await WithDbAsync(db => db.ActivityEntries.AnyAsync(Ct)));
        Assert.True(await WithDbAsync(db => db.Orders.AnyAsync(
            o => db.Screenings.Any(s => s.Id == o.ScreeningId && s.StartsAt < demo.Now.AddDays(-100)), Ct)));
        await history.StopAsync(Ct);
    }

    [Fact]
    public async Task A_reset_waits_for_the_history_seeding_before_it_pauses_anything()
    {
        using var history = ActivatorUtilities.CreateInstance<DemoHistoryService>(demo.Host.Services);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task seeding, reset;
        await using (await HoldTableAsync("Movies", "ACCESS EXCLUSIVE"))
        {
            seeding = history.SeedAsync(stop.Token); // stuck reading the films, so it is certainly running
            await UntilAsync(
                async () => await WaitingAsync("""relation = '"Movies"'::regclass""") == 1, "the history seeding is stuck");

            reset = Reset.RunNowAsync(Ct);
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);

            Assert.False(Pause.IsOn);
            Assert.False(reset.IsCompleted);
            await stop.CancelAsync();
        }

        await Assert.ThrowsAnyAsync<Exception>(() => seeding);
        await reset.WaitAsync(Patience, Ct);
        await AssertCleanDemoAsync();
    }

    [Fact]
    public async Task Old_sessions_end()
    {
        using var customer = await SignInAsync("customer@seatline.dev");
        await OkAsync(customer.GetAsync("/api/auth/me", Ct));

        await Reset.RunNowAsync(Ct);

        using var refused = await customer.GetAsync("/api/auth/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    // --- When ----------------------------------------------------------------------------------

    [Fact]
    public async Task A_film_and_a_coupon_that_slip_in_after_the_erase_do_not_replace_the_seeded_ones()
    {
        // Written in the erase itself, which is what a request that was waiting for its locks amounts to.
        await ExecuteAsync(
            $"""
            CREATE FUNCTION test_visitor() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
                INSERT INTO "Movies" ("Id", "Title", "Synopsis", "DurationMinutes", "AgeRating", "CreatedAt")
                    VALUES (gen_random_uuid(), 'A visitor''s film', 'Synopsis', 100, '12', now());
                INSERT INTO "Coupons" ("Id", "Code", "Kind", "Value", "MaxUses", "Active", "CreatedAt")
                    VALUES (gen_random_uuid(), 'VISITOR1', 'Percent', 5, 1, true, now());
                RETURN NULL;
            END $$;
            CREATE TRIGGER test_visitor AFTER TRUNCATE ON "Movies" FOR EACH STATEMENT EXECUTE FUNCTION test_visitor();
            """);

        await Reset.RunNowAsync(Ct);

        Assert.Equal(
            OriginalTitles.Append(VisitorFilm).Order(StringComparer.Ordinal),
            (await TitlesAsync()).Order(StringComparer.Ordinal));
        Assert.Equal(
            [DemoCatalogSeeder.DemoCouponCode, "VISITOR1"],
            await WithDbAsync(db => db.Coupons.OrderBy(c => c.Code).Select(c => c.Code).ToListAsync(Ct)));
        Assert.Equal(
            OriginalTitles,
            (await WithDbAsync(db => db.Screenings.Select(s => s.Movie.Title).Distinct().ToListAsync(Ct)))
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_film_and_a_coupon_a_visitor_renamed_do_not_come_back_at_a_restart()
    {
        await ExecuteAsync(
            $"""
            UPDATE "Movies" SET "Title" = 'Renamed' WHERE "Title" = '{OriginalTitles[0]}';
            UPDATE "Coupons" SET "Code" = 'RENAMED';
            """);

        await using var host = demo.NewHost();
        using var client = host.CreateClient();

        Assert.DoesNotContain(OriginalTitles[0], await TitlesAsync());
        Assert.Equal(6, (await TitlesAsync()).Count);
        Assert.Equal(["RENAMED"], await WithDbAsync(db => db.Coupons.Select(c => c.Code).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Nothing_happens_before_it_is_due()
    {
        await AddVisitorFilmAsync();
        await SetLastResetAsync(new TimeSpan(23, 59, 0));

        Assert.False(await Reset.RunIfDueAsync(Ct));
        Assert.Contains(VisitorFilm, await TitlesAsync());

        await SetLastResetAsync(TimeSpan.FromHours(24));
        Assert.True(await Reset.RunIfDueAsync(Ct));
        await AssertCleanDemoAsync();
        Assert.Equal(demo.Now, (await MarkAsync())!.LastResetAt);
        Assert.False(await Reset.RunIfDueAsync(Ct));
    }

    [Fact]
    public async Task A_start_after_the_time_resets_before_serving()
    {
        await AddVisitorFilmAsync();
        await SetLastResetAsync(TimeSpan.FromHours(24));

        await using var host = demo.NewHost();
        using var client = host.CreateClient();

        await AssertCleanDemoAsync();
        await OkAsync(client.GetAsync("/api/movies", Ct));
    }

    [Fact]
    public async Task A_start_before_the_time_keeps_the_data()
    {
        await AddVisitorFilmAsync();
        await SetLastResetAsync(new TimeSpan(23, 59, 0));

        await using var host = demo.NewHost();
        using var client = host.CreateClient();

        Assert.Contains(VisitorFilm, await TitlesAsync());
        Assert.Equal(demo.Now - new TimeSpan(23, 59, 0), (await MarkAsync())!.LastResetAt);
    }

    [Fact]
    public async Task A_start_that_cannot_erase_serves_the_old_data_and_leaves_the_reset_due()
    {
        await AddVisitorFilmAsync();
        await SetLastResetAsync(TimeSpan.FromHours(24));
        await FailInsertsAsync("TicketTypes"); // the erase puts the two default tariffs back

        await using var host = demo.NewHost();
        using var client = host.CreateClient();

        Assert.Contains(VisitorFilm, await TitlesAsync());
        await StopFailingAsync();
        Assert.True(await host.Services.GetRequiredService<DemoReset>().RunIfDueAsync(Ct));
        await AssertCleanDemoAsync();
    }

    // --- When it must not ----------------------------------------------------------------------

    [Fact]
    public async Task A_reset_without_the_mark_erases_nothing()
    {
        await AddVisitorFilmAsync();
        await ExecuteAsync("""DELETE FROM "DemoState" """);
        var before = await CountsAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Reset.RunNowAsync(Ct));
        Assert.False(await Reset.RunIfDueAsync(Ct));

        Assert.Equal(before, await CountsAsync());
        Assert.False(Pause.IsOn);
    }

    [Fact]
    public async Task A_reset_with_the_mode_off_erases_nothing()
    {
        await AddVisitorFilmAsync();
        await SetLastResetAsync(TimeSpan.FromHours(48));
        var before = await CountsAsync();
        var off = ActivatorUtilities.CreateInstance<DemoReset>(demo.Host.Services, Options.Create(new DemoOptions()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => off.RunNowAsync(Ct));
        Assert.False(await off.RunIfDueAsync(Ct));

        Assert.Equal(before, await CountsAsync());
    }

    // --- When it fails -------------------------------------------------------------------------

    [Fact]
    public async Task A_seeding_that_failed_is_retried()
    {
        await WithDbAsync(db =>
        {
            db.Coupons.Add(new Coupon { Code = "VISITOR1", Kind = CouponKind.Percent, Value = 5m, MaxUses = 1, CreatedAt = demo.Now });
            return db.SaveChangesAsync(Ct);
        });
        // As if the API had stopped right after the erase; the coupon shows that nothing is erased again.
        var emptied = DemoReset.ErasedTables
            .Except(["Coupons", "TicketTypes", "Auditoriums", "Seats"]) // the erase itself puts back all but the coupon
            .Select(t => $"\"{t}\"");
        await ExecuteAsync(
            $"""TRUNCATE {string.Join(", ", emptied)}; UPDATE "DemoState" SET "SeedingPending" = true""");
        var lastReset = (await MarkAsync())!.LastResetAt;

        Assert.False(await Reset.RunIfDueAsync(Ct)); // it seeds, but that is not a reset

        Assert.Equal(SeededEmails, (await EmailsAsync()).Order(StringComparer.Ordinal));
        Assert.Equal(OriginalTitles, (await TitlesAsync()).Order(StringComparer.Ordinal));
        Assert.True(await WithDbAsync(db => db.Coupons.AnyAsync(c => c.Code == "VISITOR1", Ct)));
        var mark = (await MarkAsync())!;
        Assert.False(mark.SeedingPending);
        Assert.Equal(lastReset, mark.LastResetAt);
        await ExecuteAsync("""UPDATE "DemoState" SET "SeedingPending" = true"""); // so the next test starts clean
    }

    [Fact]
    public async Task A_top_up_that_failed_at_an_ordinary_start_is_completed_by_the_next_run()
    {
        // The end of the week is missing, as after some days without a start.
        var from = demo.Now.AddDays(DemoCatalogSeeder.DaysAhead - 3);
        Task<int> ScreeningsAheadAsync() => WithDbAsync(db => db.Screenings.CountAsync(s => s.StartsAt > from, Ct));
        await ExecuteAsync(
            $"""
            DELETE FROM "Orders" WHERE "ScreeningId" IN (SELECT "Id" FROM "Screenings" WHERE "StartsAt" > '{from:O}');
            DELETE FROM "Screenings" WHERE "StartsAt" > '{from:O}';
            """);
        await FailInsertsAsync("Screenings");
        var lastReset = (await MarkAsync())!.LastResetAt;
        await using (var host = demo.NewHost())
        {
            using var client = host.CreateClient();
        }

        Assert.True((await MarkAsync())!.SeedingPending);
        Assert.Equal(0, await ScreeningsAheadAsync());
        await StopFailingAsync();

        Assert.False(await Reset.RunIfDueAsync(Ct));

        Assert.True(await ScreeningsAheadAsync() > 0);
        var mark = (await MarkAsync())!;
        Assert.False(mark.SeedingPending);
        Assert.Equal(lastReset, mark.LastResetAt);
    }

    [Theory]
    [InlineData("Screenings")]
    [InlineData("Orders")]
    public async Task A_catalogue_or_sales_seeding_that_failed_is_completed_by_the_next_run(string table)
    {
        await FailInsertsAsync(table);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Reset.RunNowAsync(Ct));

        Assert.True((await MarkAsync())!.SeedingPending);
        Assert.False(Pause.IsOn);
        await StopFailingAsync();
        Assert.False(await Reset.RunIfDueAsync(Ct));
        await AssertCleanDemoAsync();
    }

    /// <summary>Says when a timer exists, so a test never moves the time before there is one to fire.</summary>
    private sealed class TimerClock : FakeTimeProvider
    {
        private readonly TaskCompletionSource _created = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task TimerCreated => _created.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _created.TrySetResult();
            return timer;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reset_that_failed_changes_nothing_and_the_timer_retries_it(bool onDemand)
    {
        await AddVisitorFilmAsync();
        await SetLastResetAsync(TimeSpan.FromHours(onDemand ? 1 : 24));
        await FailInsertsAsync("TicketTypes");
        var before = await CountsAsync();
        if (onDemand)
        {
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => Reset.RunNowAsync(Ct));
        }

        var clock = new TimerClock();
        var logs = new LogCapture();
        using var timer = new DemoResetService(
            Reset, demo.Host.Services.GetRequiredService<IOptions<DemoOptions>>(), clock,
            new Logger<DemoResetService>(new LoggerFactory([logs])));
        await timer.StartAsync(Ct);
        await clock.TimerCreated.WaitAsync(Patience, Ct); // the service starts in the background
        clock.Advance(TimeSpan.FromMinutes(1));
        await UntilAsync(() => Task.FromResult(logs.Entries.Count > 0), "the first tick has failed");

        Assert.Equal(before, await CountsAsync());
        Assert.False(Pause.IsOn);
        using (var client = demo.Host.CreateClient())
        {
            await OkAsync(client.GetAsync("/api/movies", Ct));
        }

        await StopFailingAsync();
        clock.Advance(TimeSpan.FromMinutes(1));
        await UntilAsync(IsCleanAsync, "the next tick has reset the demo");
        Assert.False(timer.ExecuteTask!.IsCompleted);
        await timer.StopAsync(Ct);
        Assert.False(await Reset.RunIfDueAsync(Ct)); // nothing is owed any more
    }

    [Fact]
    public async Task A_reset_that_cannot_get_its_locks_gives_up_after_ten_seconds()
    {
        await using var connection = new NpgsqlConnection(demo.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("""LOCK TABLE "Movies" IN ROW EXCLUSIVE MODE""", connection))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        var waited = Stopwatch.StartNew();
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => Reset.RunNowAsync(Ct).WaitAsync(Patience, Ct));

        Assert.Contains(PostgresErrorCodes.LockNotAvailable, failure.ToString());
        Assert.InRange(waited.Elapsed.TotalSeconds, 9, 20);
        Assert.False(Pause.IsOn);
        await transaction.RollbackAsync(Ct);
        Assert.True(await Reset.RunIfDueAsync(Ct)); // still owed
    }

    // --- Together with others ------------------------------------------------------------------

    [Fact]
    public async Task Two_resets_at_once_run_one_after_the_other_and_leave_one_clean_demo()
    {
        await AddVisitorFilmAsync();

        Task first, second;
        await using (await HoldTableAsync("Movies", "ROW EXCLUSIVE"))
        {
            first = Reset.RunNowAsync(Ct);
            second = Reset.RunNowAsync(Ct);
            await UntilAsync(
                async () => await WaitingAsync("""relation = '"Movies"'::regclass""") == 1, "one of them is erasing");
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);

            // The other has not even reached the database, where it would be waiting for the advisory lock.
            Assert.Equal(0, await WaitingAsync("locktype = 'advisory'"));
        }

        await Task.WhenAll(first, second).WaitAsync(Patience, Ct);

        await AssertCleanDemoAsync();
        Assert.False(Pause.IsOn);
    }

    [Fact]
    public async Task A_reset_during_purchases_leaves_a_clean_demo()
    {
        const int Buyers = 20;
        // The demo sells some screenings nearly out, and which one comes first depends on the day.
        var (screening, seats) = await ScreeningWithFreeSeatsAsync(Buyers);
        var clients = new List<HttpClient>();
        for (var i = 0; i < Buyers; i++)
        {
            clients.Add(await RegisterAsync($"buyer-{i}@example.com"));
        }

        var resetting = false;
        var answers = new ConcurrentBag<HttpStatusCode>();
        var buying = clients.Select((client, i) => Task.Run(async () =>
        {
            // Holding again and again, so some holds are inside their transaction when the erase asks for its locks.
            while (!Volatile.Read(ref resetting) || !Pause.IsOn)
            {
                using var response = await client.PostAsJsonAsync(
                    $"/api/screenings/{screening}/holds", new CreateHoldRequest([seats[i]]), Ct);
                answers.Add(response.StatusCode);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound)
                {
                    return; // the reset is over: the account and the screening are gone
                }
            }

            using var last = await client.PostAsJsonAsync(
                $"/api/screenings/{screening}/holds", new CreateHoldRequest([seats[i]]), Ct);
            answers.Add(last.StatusCode);
        }, Ct)).ToList();
        await UntilAsync(() => Task.FromResult(answers.Count >= Buyers), "people are buying");

        // The erase takes the accounts last, so it stays half-way until a purchase has run into it: turned away by the
        // pause, or waiting for a table the erase has already locked.
        Task reset;
        await using (await HoldTableAsync("AspNetUsers", "ROW EXCLUSIVE"))
        {
            Volatile.Write(ref resetting, true);
            reset = Reset.RunNowAsync(Ct);
            await UntilAsync(
                async () => answers.Contains(HttpStatusCode.ServiceUnavailable)
                    || await WaitingAsync("""relation = '"SeatReservations"'::regclass AND mode <> 'AccessExclusiveLock'""") > 0,
                "a purchase has run into the reset");
            Assert.False(reset.IsCompleted);
        }

        await reset.WaitAsync(Patience, Ct);
        await Task.WhenAll(buying).WaitAsync(Patience, Ct);

        Assert.Contains(HttpStatusCode.Created, answers);
        TestContext.Current.TestOutputHelper?.WriteLine(
            string.Join(", ", answers.GroupBy(a => a).Select(g => $"{(int)g.Key}: {g.Count()}")));
        await AssertCleanDemoAsync();
        using var visitor = demo.Host.CreateClient();
        await OkAsync(visitor.GetAsync("/api/movies", Ct));
        clients.ForEach(c => c.Dispose());
    }

    [Fact]
    public async Task A_deadlock_with_a_running_request_is_tried_again()
    {
        await AddVisitorFilmAsync();
        await using var connection = new NpgsqlConnection(demo.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        // This side looks for deadlocks later than the reset does, so the reset is the one PostgreSQL ends.
        await RunAsync("SET LOCAL deadlock_timeout = '30s'");
        await RunAsync("""LOCK TABLE "SeatReservations" IN ROW EXCLUSIVE MODE""");
        var reset = Reset.RunNowAsync(Ct);
        await UntilAsync(
            () => WithDbAsync(async db => (await db.Database.SqlQueryRaw<long>(
                """
                SELECT count(*) AS "Value" FROM pg_locks
                WHERE NOT granted AND relation = '"SeatReservations"'::regclass
                """).ToListAsync(Ct))[0] > 0),
            "the reset waits for this transaction");
        await RunAsync("""LOCK TABLE "Orders" IN ROW EXCLUSIVE MODE""");
        await transaction.CommitAsync(Ct);

        await reset.WaitAsync(Patience, Ct);

        Assert.Contains(demo.Factory.Logs.Entries, e => e.Message.Contains("collided with a running request"));
        await AssertCleanDemoAsync();
        Assert.False(Pause.IsOn);
    }

    [Fact]
    public async Task A_hall_change_under_way_ends_before_the_reset_locks_anything()
    {
        int Collisions() => demo.Factory.Logs.Entries.Count(e => e.Message.Contains("collided with a running request"));
        var collisions = Collisions();
        await using var scope = demo.Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HallChanges(), Ct);

        var reset = Reset.RunNowAsync(Ct);
        await DatabaseLocks.WaitForAdvisoryWaitersAsync(db, AdvisoryLocks.HallChanges(), 1, reset);
        db.Auditoriums.Add(TestHalls.New("A visitor's hall"));
        await db.SaveChangesAsync(Ct);
        ActivityLog.Add(db, ActivityActor.System, ActivityActions.HallCreated, null, "A visitor's hall", null, demo.Now);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        await reset.WaitAsync(Patience, Ct);

        Assert.Equal(collisions, Collisions());
        await AssertCleanDemoAsync();
    }

    [Fact]
    public async Task Requests_wait_outside_while_it_resets()
    {
        using var client = demo.Host.CreateClient();
        await using var connection = new NpgsqlConnection(demo.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("""LOCK TABLE "Movies" IN ROW EXCLUSIVE MODE""", connection))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        var reset = Reset.RunNowAsync(Ct); // stays inside the erase until the lock is gone
        await UntilAsync(() => Task.FromResult(Pause.IsOn), "requests are paused");

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/movies");
        request.Headers.Add("Origin", DemoResetFixture.WebOrigin);
        using var refused = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(10), refused.Headers.RetryAfter!.Delta);
        Assert.Equal([DemoResetFixture.WebOrigin], refused.Headers.GetValues("Access-Control-Allow-Origin"));
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType!.MediaType);
        Assert.Equal(
            "Demo restarting", (await refused.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString());
        await OkAsync(client.GetAsync("/health", Ct));
        await OkAsync(client.GetAsync("/api/demo", Ct));

        await transaction.RollbackAsync(Ct);
        await reset.WaitAsync(Patience, Ct);
        await OkAsync(client.GetAsync("/api/movies", Ct));
    }

    // --- On demand -----------------------------------------------------------------------------

    [Theory]
    [InlineData("mode off", DemoResetFixture.Key, HttpStatusCode.NotFound)]
    [InlineData("no key set", DemoResetFixture.Key, HttpStatusCode.NotFound)]
    [InlineData("key set", null, HttpStatusCode.Unauthorized)]
    [InlineData("key set", "demo-reset-key-only-for-tests-9876543210", HttpStatusCode.Unauthorized)]
    [InlineData("key set", DemoResetFixture.Key, HttpStatusCode.NoContent)]
    public async Task The_key_is_required(string setup, string? key, HttpStatusCode expected)
    {
        await AddVisitorFilmAsync();
        await using var own = setup switch
        {
            "mode off" => demo.Factory.WithWebHostBuilder(b => b.UseSetting("Demo:ResetKey", DemoResetFixture.Key)),
            "no key set" => demo.NewHost(),
            _ => null,
        };
        using var client = (own ?? demo.Host).CreateClient();

        using var request = ResetRequest(key);
        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected != HttpStatusCode.NoContent, (await TitlesAsync()).Contains(VisitorFilm));
        Assert.DoesNotContain(demo.Factory.Logs.Entries, e => e.Message.Contains(DemoResetFixture.Key));
        Assert.False(key is not null && demo.Factory.Logs.Entries.Any(e => e.Message.Contains(key)));
    }

    [Fact]
    public void The_reset_endpoint_uses_the_auth_rate_limit()
    {
        var endpoint = demo.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "api/demo/reset");

        Assert.Equal(
            AuthConstants.AuthRateLimitPolicy, endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName);
    }

    [Fact]
    public async Task A_caller_that_hangs_up_while_the_reset_waits_does_not_stop_it()
    {
        await AddVisitorFilmAsync();
        using var client = demo.Host.CreateClient();
        using var request = ResetRequest(DemoResetFixture.Key);
        using var hangUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var historyEnds = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var history = Reset.RunAloneAsync(() => historyEnds.Task, Ct);
        Task<HttpResponseMessage> call;
        try
        {
            call = client.SendAsync(request, hangUp.Token);
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            Assert.False(call.IsCompleted);
            await hangUp.CancelAsync();
            Assert.Contains(VisitorFilm, await TitlesAsync());
        }
        finally
        {
            historyEnds.SetResult(true);
        }

        await history;
        await Assert.ThrowsAnyAsync<Exception>(() => call.WaitAsync(Patience, Ct)); // told only when the server is done
        await AssertCleanDemoAsync();
    }
}
