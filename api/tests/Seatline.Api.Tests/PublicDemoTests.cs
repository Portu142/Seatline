using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Demo;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>
/// The public demo switch and the mark that makes a database disposable. Each test runs against a brand-new database
/// with a fake clock. The background history seeding is left out: nothing here depends on it and every start would pay
/// for it.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PublicDemoTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2041-06-12T10:00:00Z");

    private readonly string _database = $"demo_{Guid.NewGuid():N}";
    private readonly FakeTimeProvider _clock = new(Now);
    private string _connectionString = null!;

    private sealed record Status(bool PublicDemo, int? ResetEveryHours, DateTimeOffset? NextResetAt);

    private sealed record Mark(int Id, DateTimeOffset LastResetAt, bool SeedingPending);

    public async ValueTask InitializeAsync()
    {
        var admin = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Pooling = false };
        await using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_database}\"", connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        _connectionString = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = _database }
            .ConnectionString;
    }

    public ValueTask DisposeAsync()
    {
        using var connection = new NpgsqlConnection(_connectionString);
        NpgsqlConnection.ClearPool(connection);
        return ValueTask.CompletedTask;
    }

    private WebApplicationFactory<Program> Host(params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", _connectionString);
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(_clock);
                services.Remove(services.Single(d =>
                    d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DemoHistoryService)));
            });
        });

    private WebApplicationFactory<Program> PublicHost(params (string Key, string Value)[] settings) =>
        Host([("Demo:Public", "true"), ("Seed:DemoCatalog", "true"), .. settings]);

    private async Task StartAsync(WebApplicationFactory<Program> host)
    {
        await using (host)
        {
            using var client = host.CreateClient();
        }
    }

    private static async Task<Status> StatusAsync(WebApplicationFactory<Program> host)
    {
        using var client = host.CreateClient();
        return (await client.GetFromJsonAsync<Status>("/api/demo", Ct))!;
    }

    private async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    private Task<List<Mark>> MarksAsync() => QueryAsync(
        """SELECT "Id", "LastResetAt", "SeedingPending" FROM "DemoState" """,
        r => new Mark(r.GetInt32(0), r.GetFieldValue<DateTimeOffset>(1), r.GetBoolean(2)));

    private async Task<long> CountAsync(string table) =>
        (await QueryAsync($"SELECT count(*) FROM \"{table}\"", r => r.GetInt64(0)))[0];

    private Task<List<string>> TablesAsync() => QueryAsync(
        "SELECT tablename FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename", r => r.GetString(0));

    /// <summary>Row count of every table, and what the demo accounts are called.</summary>
    private async Task<List<string>> SnapshotAsync()
    {
        var snapshot = new List<string>();
        foreach (var table in await TablesAsync())
        {
            snapshot.Add($"{table}: {await CountAsync(table)}");
        }

        snapshot.AddRange(await QueryAsync(
            """SELECT "Email" || ' ' || "DisplayName" FROM "AspNetUsers" ORDER BY "Email" """, r => r.GetString(0)));
        return snapshot;
    }

    [Fact]
    public async Task Off_by_default_and_the_status_says_so()
    {
        await using var host = Host();
        using var client = host.CreateClient();

        var body = await client.GetFromJsonAsync<JsonElement>("/api/demo", Ct);

        Assert.False(body.GetProperty("publicDemo").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("resetEveryHours").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("nextResetAt").ValueKind);
        Assert.Empty(await MarksAsync());
    }

    [Fact]
    public async Task An_empty_database_is_marked_on_first_start()
    {
        await using var host = PublicHost();

        var status = await StatusAsync(host);

        Assert.Equal(new Status(true, 24, Now.AddHours(24)), status);
        Assert.Equal(new Mark(1, Now, false), Assert.Single(await MarksAsync()));
        Assert.True(await CountAsync("AspNetUsers") >= DatabaseInitializer.DemoAccounts.Count);
        Assert.Equal(3, await CountAsync("Auditoriums"));
        Assert.True(await CountAsync("Screenings") > 0);
        Assert.True(await CountAsync("Orders") > 0);
    }

    [Fact]
    public async Task A_restart_keeps_the_mark_and_its_time()
    {
        await StartAsync(PublicHost());
        _clock.Advance(TimeSpan.FromHours(2));

        await using var host = PublicHost(("Demo:ResetHours", "6"), ("Demo:ResetKey", new string('k', 32)));
        var status = await StatusAsync(host);

        Assert.Equal(new Status(true, 6, Now.AddHours(6)), status);
        Assert.Equal(new Mark(1, Now, false), Assert.Single(await MarksAsync()));
    }

    [Fact]
    public async Task A_first_start_that_does_not_finish_seeding_stays_pending_until_one_does()
    {
        var failed = await Assert.ThrowsAnyAsync<Exception>(
            () => StartAsync(PublicHost(("Seed:DemoPassword", ""))));
        Assert.Contains("Seed:DemoPassword", failed.ToString());
        Assert.True(Assert.Single(await MarksAsync()).SeedingPending);

        await StartAsync(PublicHost());

        Assert.False(Assert.Single(await MarksAsync()).SeedingPending);
    }

    [Fact]
    public async Task A_database_with_data_and_no_mark_is_refused()
    {
        await using (var real = Host())
        {
            using var client = real.CreateClient();
            var registered = await client.PostAsJsonAsync(
                "/api/auth/register", new RegisterRequest("ana@example.com", "Sup3rSecret!", "Ana"), Ct);
            registered.EnsureSuccessStatusCode();
            await AddPaidOrderWithoutTicketsAsync(real, "ana@example.com");
        }

        var before = await SnapshotAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(PublicHost()));

        Assert.Contains("Demo:Public", refused.ToString());
        Assert.Equal(before, await SnapshotAsync());
        Assert.Empty(await MarksAsync());
    }

    /// <summary>A migrated database with no users, films or orders, as a start with every seed off leaves it.</summary>
    private Task MigrateAsync() => StartAsync(Host(("Seed:DemoUsers", "false")));

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private const string InsertFilm =
        """
        INSERT INTO "Movies" ("Id", "Title", "Synopsis", "DurationMinutes", "AgeRating", "CreatedAt")
        VALUES (gen_random_uuid(), 'A real film', 'Synopsis', 100, '12', now())
        """;

    private const string InsertUser =
        """
        INSERT INTO "AspNetUsers" ("Id", "DisplayName", "CreatedAt", "Email", "EmailConfirmed", "PhoneNumberConfirmed",
            "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
        VALUES (gen_random_uuid(), 'Ana', now(), 'ana@example.com', true, false, false, true, 0)
        """;

    private const string InsertHall =
        """
        INSERT INTO "Auditoriums" ("Id", "Name", "Lines", "Columns", "Capacity", "Active")
        VALUES (gen_random_uuid(), 'Sala Azul', 1, 1, 1, true)
        """;

    private const string RepaintSeat = """UPDATE "Seats" SET "Kind" = 'Accessible' WHERE "Row" = 'A' AND "Number" = 1""";

    [Theory]
    [InlineData(InsertFilm)]
    [InlineData(InsertUser)]
    [InlineData(InsertHall)]
    [InlineData("""UPDATE "Auditoriums" SET "Name" = 'Sala Azul'""")]
    [InlineData("""UPDATE "Auditoriums" SET "Active" = false""")]
    [InlineData("""DELETE FROM "Seats" WHERE "Row" = 'J'; UPDATE "Auditoriums" SET "Lines" = 9, "Capacity" = 180""")]
    [InlineData(RepaintSeat)]
    public async Task A_database_holding_only_films_a_user_or_a_hall_someone_made_is_refused(string change)
    {
        await MigrateAsync();
        await ExecuteAsync(change);
        var before = await SnapshotAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(PublicHost()));

        Assert.Contains("Demo:Public", refused.ToString());
        Assert.Equal(before, await SnapshotAsync());
        Assert.Empty(await MarksAsync());
    }

    [Theory]
    [InlineData("Movies", InsertFilm)]
    [InlineData("Auditoriums", InsertHall)]
    [InlineData("Seats", RepaintSeat)]
    public async Task A_change_being_made_while_the_database_is_checked_is_seen(string table, string change)
    {
        await MigrateAsync();
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var insert = new NpgsqlCommand(change, connection))
        {
            await insert.ExecuteNonQueryAsync(Ct);
        }

        var start = Task.Run(() => StartAsync(PublicHost()), Ct);
        var waiting = 0L;
        for (var i = 0; i < 400 && waiting == 0 && !start.IsCompleted; i++)
        {
            await Task.Delay(50, Ct);
            waiting = (await QueryAsync(
                $"SELECT count(*) FROM pg_locks WHERE NOT granted AND relation = '\"{table}\"'::regclass",
                r => r.GetInt64(0)))[0];
        }

        await transaction.CommitAsync(Ct);

        Assert.True(waiting > 0, "the start did not wait for the change");
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => start);
        Assert.Contains("Demo:Public", refused.ToString());
        Assert.Empty(await MarksAsync());
        Assert.Equal(table == "Movies" ? 1 : 0, await CountAsync("Movies"));
        Assert.Equal(0, await CountAsync("AspNetUsers"));
    }

    [Fact]
    public async Task A_hall_change_under_way_ends_before_the_database_is_checked()
    {
        await MigrateAsync();
        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HallChanges(), Ct);

        var start = Task.Run(() => StartAsync(PublicHost()), Ct);
        await DatabaseLocks.WaitForAdvisoryWaitersAsync(db, AdvisoryLocks.HallChanges(), 1, start);
        await db.Database.ExecuteSqlRawAsync(RepaintSeat, Ct); // the seats first: the check locks them last
        await db.Database.ExecuteSqlRawAsync(InsertHall, Ct);
        await transaction.CommitAsync(Ct);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => start);
        Assert.Contains("Demo:Public", refused.ToString());
        Assert.Empty(await MarksAsync());
    }

    [Fact]
    public async Task A_start_whose_catalogue_fails_serves_and_stays_pending_until_a_later_run_completes_it()
    {
        await MigrateAsync();
        await ExecuteAsync(
            """
            CREATE FUNCTION test_refuse() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN RAISE EXCEPTION 'refused by the test'; END $$;
            CREATE TRIGGER test_refuse BEFORE INSERT ON "Movies" FOR EACH ROW EXECUTE FUNCTION test_refuse();
            """);
        await StartAsync(Host(("Seed:DemoCatalog", "true"))); // not a public demo: logged, and it goes on
        await ExecuteAsync("""TRUNCATE "AspNetUsers" CASCADE""");

        await using var host = PublicHost();
        using var client = host.CreateClient();

        Assert.True(Assert.Single(await MarksAsync()).SeedingPending);
        await ExecuteAsync("DROP FUNCTION test_refuse() CASCADE");
        Assert.False(await host.Services.GetRequiredService<DemoReset>().RunIfDueAsync(Ct));
        Assert.Equal(new Mark(1, Now, false), Assert.Single(await MarksAsync()));
        Assert.Equal(6, await CountAsync("Movies"));
        Assert.True(await CountAsync("Orders") > 0);
    }

    private Task<List<string>> RolesAsync() => QueryAsync(
        """
        SELECT u."Email" || ' ' || r."Name" FROM "AspNetUsers" u
        JOIN "AspNetUserRoles" ur ON ur."UserId" = u."Id" JOIN "AspNetRoles" r ON r."Id" = ur."RoleId"
        WHERE u."Email" LIKE '%@seatline.dev' ORDER BY u."Email"
        """,
        r => r.GetString(0));

    private static readonly string[] DemoRoles =
        [.. DatabaseInitializer.DemoAccounts.Select(a => $"{a.Email} {a.Role}").Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_demo_account_is_never_left_without_its_role(bool publicDemo)
    {
        await MigrateAsync();
        await ExecuteAsync(
            """
            CREATE FUNCTION test_refuse() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN RAISE EXCEPTION 'refused by the test'; END $$;
            CREATE TRIGGER test_refuse BEFORE INSERT ON "AspNetUserRoles" FOR EACH ROW EXECUTE FUNCTION test_refuse();
            """);

        await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(publicDemo ? PublicHost() : Host()));

        Assert.Equal(0, await CountAsync("AspNetUsers"));
        await ExecuteAsync("DROP FUNCTION test_refuse() CASCADE");
        await StartAsync(publicDemo ? PublicHost() : Host());
        Assert.Equal(DemoRoles, await RolesAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_public_demo_gives_a_demo_account_its_missing_role_back(bool publicDemo)
    {
        await StartAsync(publicDemo ? PublicHost() : Host());
        await ExecuteAsync(
            """
            DELETE FROM "AspNetUserRoles" WHERE "UserId" = (SELECT "Id" FROM "AspNetUsers" WHERE "Email" = 'admin@seatline.dev')
            """);

        await StartAsync(publicDemo ? PublicHost() : Host());

        Assert.Equal(publicDemo ? DemoRoles : DemoRoles.Where(r => !r.StartsWith("admin@")), await RolesAsync());
    }

    /// <summary>
    /// What the startup backfill repairs, so a start that gets that far shows in the row counts. The demo customer also
    /// gets back the old name that the demo user seeding replaces.
    /// </summary>
    private static async Task AddPaidOrderWithoutTicketsAsync(WebApplicationFactory<Program> host, string email)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var customer = (await users.FindByEmailAsync(email))!;
        var demoCustomer = (await users.FindByEmailAsync("customer@seatline.dev"))!;
        demoCustomer.DisplayName = "Demo Customer";
        await users.UpdateAsync(demoCustomer);

        var movie = new Movie
        {
            Id = Guid.NewGuid(),
            Title = "A real film",
            Synopsis = "Synopsis",
            DurationMinutes = 100,
            AgeRating = "PG",
            CreatedAt = Now,
        };
        var screening = new Screening
        {
            Id = Guid.NewGuid(),
            MovieId = movie.Id,
            AuditoriumId = HallLayout.AuditoriumId,
            StartsAt = Now.AddDays(1),
            EndsAt = Now.AddDays(1).AddHours(2),
            Price = 9.50m,
            Status = ScreeningStatus.Scheduled,
            CreatedAt = Now,
        };
        var seat = await db.Seats.FirstAsync(Ct);
        var ticketType = await db.TicketTypes.FirstAsync(t => t.IsDefault, Ct);
        db.AddRange(movie, screening);
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            UserId = customer.Id,
            ScreeningId = screening.Id,
            HoldId = Guid.NewGuid(),
            Amount = 9.50m,
            Status = OrderStatus.Paid,
            Provider = PaymentProviders.Simulated,
            CreatedAt = Now,
            PaidAt = Now,
            Seats =
            [
                new OrderSeat
                {
                    SeatId = seat.Id,
                    Row = seat.Row,
                    Number = seat.Number,
                    TicketTypeId = ticketType.Id,
                    ListPrice = 9.50m,
                    PaidPrice = 9.50m,
                },
            ],
        });
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Turning_the_mode_off_removes_the_mark_and_turning_it_on_again_is_refused()
    {
        await StartAsync(PublicHost());
        Assert.Single(await MarksAsync());

        await StartAsync(Host());
        Assert.Empty(await MarksAsync());
        var before = await SnapshotAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(PublicHost()));

        Assert.Contains("Demo:Public", refused.ToString());
        Assert.Equal(before, await SnapshotAsync());
    }

    [Theory]
    [InlineData("Seed:DemoUsers", "false")]
    [InlineData("Seed:DemoCatalog", "false")]
    [InlineData("Email:Enabled", "true")]
    [InlineData("Stripe:SecretKey", "sk_test_x")]
    [InlineData("Demo:ResetHours", "0")]
    [InlineData("Demo:ResetHours", "169")]
    [InlineData("Demo:ResetKey", "0123456789012345678901234567890")]
    public async Task Unsafe_settings_are_refused(string setting, string value)
    {
        // The sender and the webhook secret are valid, so the demo rule is the only thing left to complain about.
        var host = PublicHost(
            ("Email:From", "tickets@seatline.dev"), ("Stripe:WebhookSecret", "whsec_x"), (setting, value));

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(host));

        Assert.Contains(setting, refused.ToString());
        Assert.Contains("Demo:Public", refused.ToString());
        Assert.Empty(await TablesAsync()); // refused before even the migrations
    }
}
