using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>The box office creates, edits, deactivates and deletes halls: each rule, its refusal and its activity.</summary>
[Collection(ApiCollection.Name)]
public sealed class AdminHallsTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private const string Route = "/api/admin/auditoriums";
    private const string AdminEmail = "admin@seatline.dev";

    private static readonly IReadOnlyList<string> OtherPlan = ["SSS", "___", "ASA"];

    private readonly TestHalls _halls = new(factory);
    private HttpClient _admin = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _halls.StartAsync();
        _admin = await factory.CreateClientAsAsync(AdminEmail);
    }

    public ValueTask DisposeAsync()
    {
        _admin.Dispose();
        return _halls.CleanAsync();
    }

    private static string Url(Guid id, string? action = null) => action is null ? $"{Route}/{id}" : $"{Route}/{id}/{action}";

    private Task<HttpResponseMessage> CreateAsync(string name, IReadOnlyList<string>? plan = null) =>
        _admin.PostAsJsonAsync(Route, new SaveHallRequest(name, plan ?? TestHalls.SmallPlan), Ct);

    private Task<HttpResponseMessage> SaveAsync(Guid id, string name, IReadOnlyList<string>? plan = null) =>
        _admin.PutAsJsonAsync(Url(id), new SaveHallRequest(name, plan ?? TestHalls.SmallPlan), Ct);

    private static async Task<HallDto> HallAsync(Task<HttpResponseMessage> request, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = await request;
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HallDto>(Ct))!;
    }

    private async Task<HallDto> GetAsync(Guid id) => (await _admin.GetFromJsonAsync<HallDto>(Url(id), Ct))!;

    private static void Same(HallDto expected, HallDto actual)
    {
        Assert.Equal(expected.Plan, actual.Plan);
        Assert.Equal(expected, actual with { Plan = expected.Plan });
    }

    /// <summary>Every hall, seat and hall entry of the activity log.</summary>
    private Task<List<string>> StoredAsync() => factory.WithDbAsync(db => db.Database.SqlQuery<string>($"""
        SELECT to_jsonb(a)::text AS "Value" FROM "Auditoriums" a
        UNION ALL SELECT to_jsonb(s)::text FROM "Seats" s
        UNION ALL SELECT to_jsonb(e)::text FROM "ActivityEntries" e WHERE e."Action" LIKE 'hall.%'
        ORDER BY 1
        """).ToListAsync(Ct));

    /// <summary>The request is refused with that reason and leaves everything as it was.</summary>
    private async Task RefusedAsync(string reason, Func<Task<HttpResponseMessage>> request)
    {
        var before = await StoredAsync();

        var response = await request();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(reason, problem.GetProperty("reason").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("detail").GetString()));
        Assert.Equal(before, await StoredAsync());
    }

    private Task<List<ActivityEntry>> EntriesAsync(Guid id) => factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
        .Where(e => e.SubjectId == id).ToListAsync(Ct));

    // --- Who ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task Only_the_box_office_manages_halls(string? email, HttpStatusCode expected)
    {
        using var client = email is null ? factory.CreateClient() : await factory.CreateClientAsAsync(email);
        var id = await _halls.AddAsync("Hall 401");
        var save = new SaveHallRequest("Hall 402", TestHalls.SmallPlan);
        var before = await StoredAsync();

        Assert.Equal(expected, (await client.GetAsync(Route, Ct)).StatusCode);
        Assert.Equal(expected, (await client.GetAsync(Url(id), Ct)).StatusCode);
        Assert.Equal(expected, (await client.PostAsJsonAsync(Route, save, Ct)).StatusCode);
        Assert.Equal(expected, (await client.PutAsJsonAsync(Url(id), save, Ct)).StatusCode);
        Assert.Equal(expected, (await client.PostAsync(Url(id, "deactivate"), null, Ct)).StatusCode);
        Assert.Equal(expected, (await client.PostAsync(Url(id, "activate"), null, Ct)).StatusCode);
        Assert.Equal(expected, (await client.DeleteAsync(Url(id), Ct)).StatusCode);
        Assert.Equal(before, await StoredAsync());
    }

    // --- Reading --------------------------------------------------------------------------------

    [Fact]
    public async Task The_list_is_in_natural_order_with_what_each_hall_allows()
    {
        var now = DateTimeOffset.UtcNow;
        var ten = await _halls.AddAsync("Hall 10");
        var two = await _halls.AddAsync("Hall 2", active: false);
        await _halls.AddScreeningAsync(two, now.AddDays(1), now.AddDays(1).AddHours(2));
        await _halls.AddScreeningAsync(two, now.AddHours(-1), now.AddHours(1)); // running
        await _halls.AddScreeningAsync(two, now.AddDays(2), now.AddDays(2).AddHours(2), ScreeningStatus.Cancelled);
        await _halls.AddScreeningAsync(two, now.AddDays(-1), now.AddDays(-1).AddHours(2));

        var listed = (await _admin.GetFromJsonAsync<HallDto[]>(Route, Ct))!;

        Assert.Equal(["Hall 1", "Hall 2", "Hall 10"], listed.Select(h => h.Name));
        Same(new HallDto(two, "Hall 2", TestHalls.SmallPlan, 8, false, 2, true), listed[1]);
        Same(new HallDto(ten, "Hall 10", TestHalls.SmallPlan, 8, true, 0, false), listed[2]);
        Assert.Equal(HallLayout.Plan.Capacity, listed[0].Capacity);
        Assert.Equal(HallLayout.Plan.ToLines(), listed[0].Plan);
        Same(listed[1], await GetAsync(two));
    }

    [Fact]
    public async Task A_hall_travels_with_these_names()
    {
        var id = await _halls.AddAsync("Hall 403");

        Assert.Equal(
            $$"""{"id":"{{id}}","name":"Hall 403","plan":["SS_SS","AS_SS"],"capacity":8,"active":true,"upcomingScreenings":0,"planLocked":false}""",
            await _admin.GetStringAsync(Url(id), Ct));
    }

    [Fact]
    public async Task An_unknown_hall_is_404()
    {
        var id = Guid.NewGuid();
        HttpResponseMessage[] answers =
        [
            await _admin.GetAsync(Url(id), Ct),
            await SaveAsync(id, "Hall 404"),
            await _admin.PostAsync(Url(id, "activate"), null, Ct),
            await _admin.PostAsync(Url(id, "deactivate"), null, Ct),
            await _admin.DeleteAsync(Url(id), Ct),
        ];

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.NotFound, a.StatusCode));
    }

    // --- Creating -------------------------------------------------------------------------------

    [Fact]
    public async Task Creating_trims_the_plan_names_the_seats_and_stores_the_name_one_way()
    {
        var response = await CreateAsync("  sala   0405 ", ["_____", "_S_AS", "_____", "_SSS_", "_____"]);

        var hall = await HallAsync(Task.FromResult(response), HttpStatusCode.Created);
        Assert.Equal($"{Route}/{hall.Id}", response.Headers.Location!.AbsolutePath);
        Same(new HallDto(hall.Id, "Hall 405", ["S_AS", "____", "SSS_"], 6, true, 0, false), hall);
        Same(hall, await GetAsync(hall.Id));
        var stored = await factory.WithDbAsync(db => db.Auditoriums.AsNoTracking().Include(a => a.Seats)
            .SingleAsync(a => a.Id == hall.Id, Ct));
        Assert.Equal((3, 4, 6), (stored.Lines, stored.Columns, stored.Capacity));
        Assert.Equal(
            ["A1 0,0 Standard", "A2 0,2 Accessible", "A3 0,3 Standard", "B1 2,0 Standard", "B2 2,1 Standard", "B3 2,2 Standard"],
            stored.Seats.OrderBy(s => s.Row).ThenBy(s => s.Number)
                .Select(s => $"{s.Row}{s.Number} {s.Line},{s.Column} {s.Kind}"));
    }

    [Theory]
    [InlineData("", "Name")]
    [InlineData("   ", "Name")]
    [InlineData("12345678901234567890123456789012345678901", "Name")]
    [InlineData("Hall\u0000", "Name")]
    [InlineData("\u200B", "Name")]
    [InlineData("Hall \u202E406", "Name")]
    [InlineData(null, "Name")]
    [InlineData("Hall 406", "Plan", "SX")]
    [InlineData("Hall 406", "Plan", "SS", "S")]
    [InlineData("Hall 406", "Plan", "___")]
    [InlineData("Hall 406", "Plan")]
    [InlineData("Hall 406", "Plan", "SSSSSSSSSSSSSSSSSSSSSSSSSSSSSSS")]
    [InlineData("Hall 406", "Plan", "S", null)]
    public async Task A_broken_rule_is_a_400_on_its_field(string? name, string field, params string?[] plan)
    {
        var id = await _halls.AddAsync("Hall 407");
        var body = new { name, plan = field == "Name" ? TestHalls.SmallPlan : (object)plan };
        var before = await StoredAsync();

        foreach (var response in new[]
        {
            await _admin.PostAsJsonAsync(Route, body, Ct),
            await _admin.PutAsJsonAsync(Url(id), body, Ct),
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!;
            Assert.Equal(field, Assert.Single(problem.Errors).Key);
        }

        Assert.Equal(before, await StoredAsync());
    }

    [Fact]
    public async Task An_invisible_character_does_not_make_a_twin()
    {
        await _halls.AddAsync("Hall 408");

        var response = await CreateAsync("Hall 408\u200B");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!;
        Assert.Equal("Name", Assert.Single(problem.Errors).Key);
    }

    [Fact]
    public async Task Half_a_character_is_a_400_and_not_a_500()
    {
        using var body = new StringContent(
            """{"name":"Hall \ud800","plan":["SS"]}""", System.Text.Encoding.UTF8, "application/json");

        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsync(Route, body, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_joined_emoji_is_part_of_a_name()
    {
        const string name = "Sala \U0001F468\u200D\U0001F469\u200D\U0001F467";

        Assert.Equal(name, (await HallAsync(CreateAsync(name), HttpStatusCode.Created)).Name);
    }

    [Fact]
    public async Task A_bad_name_and_a_bad_plan_are_reported_together()
    {
        var response = await CreateAsync(new string('x', 41), ["SX"]);

        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!;
        Assert.Equal(["Name", "Plan"], problem.Errors.Keys.Order());
    }

    [Fact]
    public async Task The_longest_name_counts_without_its_outer_spaces()
    {
        var name = new string('x', 40);

        Assert.Equal(name, (await HallAsync(CreateAsync($"  {name}  "), HttpStatusCode.Created)).Name);
    }

    [Theory]
    [InlineData("Hall 408", "sala 408")]
    [InlineData("Hall 408", " SALA  408 ")]
    [InlineData("Hall 408", "Hall 0408")]
    [InlineData("Café Ámbar", "CAFÉ ÁMBAR")]
    [InlineData("SALA ÑANDÚ", "Sala  ñandú")]
    [InlineData("Caf\u00E9", "Cafe\u0301")]
    public async Task A_name_another_hall_has_is_taken(string existing, string typed)
    {
        await _halls.AddAsync(existing);
        var other = await _halls.AddAsync("Hall 409");

        await RefusedAsync("name_taken", () => CreateAsync(typed));
        await RefusedAsync("name_taken", () => SaveAsync(other, typed));
    }

    [Fact]
    public async Task An_accent_typed_apart_is_stored_and_counted_as_one_letter()
    {
        var typed = string.Concat(Enumerable.Repeat("e\u0301", 40));

        Assert.Equal(new string('\u00E9', 40), (await HallAsync(CreateAsync(typed), HttpStatusCode.Created)).Name);
    }

    [Fact]
    public async Task Names_that_differ_in_an_accent_are_two_names()
    {
        await _halls.AddAsync("Sala Ámbar");

        await HallAsync(CreateAsync("Sala Ambar"), HttpStatusCode.Created);
    }

    [Fact]
    public async Task The_twenty_first_hall_is_refused()
    {
        await _halls.FillToAsync(19);
        await HallAsync(CreateAsync("Hall 410"), HttpStatusCode.Created);

        await RefusedAsync("too_many", () => CreateAsync("Hall 411"));
    }

    // --- Editing --------------------------------------------------------------------------------

    [Fact]
    public async Task Saving_a_new_plan_replaces_the_seats()
    {
        var id = await _halls.AddAsync("Hall 412");

        var saved = await HallAsync(SaveAsync(id, "Sala Azul", OtherPlan));

        Same(new HallDto(id, "Sala Azul", OtherPlan, 6, true, 0, false), saved);
        Same(saved, await GetAsync(id));
        Assert.Equal(6, await factory.WithDbAsync(db => db.Seats.CountAsync(s => s.AuditoriumId == id, Ct)));
    }

    [Fact]
    public async Task A_new_name_alone_keeps_the_seats()
    {
        var id = await _halls.AddAsync("sala azul");
        Task<List<Guid>> SeatsAsync() => factory.WithDbAsync(db =>
            db.Seats.Where(s => s.AuditoriumId == id).Select(s => s.Id).Order().ToListAsync(Ct));
        var seats = await SeatsAsync();

        Assert.Equal("Sala Azul", (await HallAsync(SaveAsync(id, "Sala Azul"))).Name); // its own name is not taken

        Assert.Equal(seats, await SeatsAsync());
    }

    [Fact]
    public async Task A_cancelled_past_screening_locks_the_plan_and_the_deletion_but_not_the_name()
    {
        var now = DateTimeOffset.UtcNow;
        var id = await _halls.AddAsync("Hall 413");
        await _halls.AddScreeningAsync(id, now.AddDays(-9), now.AddDays(-9).AddHours(2), ScreeningStatus.Cancelled);

        await RefusedAsync("has_screenings", () => SaveAsync(id, "Hall 413", OtherPlan));
        await RefusedAsync("has_screenings", () => SaveAsync(id, "Hall 414", OtherPlan)); // all or nothing
        await RefusedAsync("has_screenings", () => _admin.DeleteAsync(Url(id), Ct));

        // The same plan with empty cells around it is no change.
        var renamed = await HallAsync(SaveAsync(id, "Hall 414", ["______", "SS_SS_", "AS_SS_"]));
        Same(new HallDto(id, "Hall 414", TestHalls.SmallPlan, 8, true, 0, true), renamed);
    }

    [Theory]
    [InlineData(-60, 60, ScreeningStatus.Scheduled, true)] // running
    [InlineData(600, 700, ScreeningStatus.Scheduled, true)]
    [InlineData(600, 700, ScreeningStatus.Cancelled, false)]
    [InlineData(-120, -1, ScreeningStatus.Scheduled, false)]
    public async Task Only_a_screening_that_is_scheduled_and_not_over_locks_the_name(
        int startsIn, int endsIn, ScreeningStatus status, bool locked)
    {
        var now = DateTimeOffset.UtcNow;
        var id = await _halls.AddAsync("Hall 415");
        await _halls.AddScreeningAsync(id, now.AddMinutes(startsIn), now.AddMinutes(endsIn), status);

        if (locked)
        {
            await RefusedAsync("has_upcoming_screenings", () => SaveAsync(id, "Hall 416"));
            Same(
                new HallDto(id, "Hall 415", TestHalls.SmallPlan, 8, true, 1, true),
                await HallAsync(SaveAsync(id, "sala 415"))); // the same name, so nothing changes
        }
        else
        {
            Assert.Equal("Hall 416", (await HallAsync(SaveAsync(id, "Hall 416"))).Name);
        }
    }

    // --- Activating and deleting ----------------------------------------------------------------

    [Fact]
    public async Task A_hall_with_screenings_can_be_deactivated_and_activated()
    {
        var now = DateTimeOffset.UtcNow;
        var id = await _halls.AddAsync("Hall 417");
        await _halls.AddScreeningAsync(id, now.AddDays(1), now.AddDays(1).AddHours(2));

        Same(
            new HallDto(id, "Hall 417", TestHalls.SmallPlan, 8, false, 1, true),
            await HallAsync(_admin.PostAsync(Url(id, "deactivate"), null, Ct)));
        Assert.False((await GetAsync(id)).Active);
        Assert.True((await HallAsync(_admin.PostAsync(Url(id, "activate"), null, Ct))).Active);
        Assert.True((await GetAsync(id)).Active);
    }

    [Fact]
    public async Task The_last_active_hall_stays()
    {
        var last = await _halls.AddAsync("Hall 418");
        var closed = await _halls.AddAsync("Hall 419", active: false);
        await _halls.ActivateOnlyAsync(last);

        await RefusedAsync("last_active", () => _admin.PostAsync(Url(last, "deactivate"), null, Ct));
        await RefusedAsync("last_active", () => _admin.DeleteAsync(Url(last), Ct));

        // One that is not active is not the last one.
        Assert.False((await HallAsync(_admin.PostAsync(Url(closed, "deactivate"), null, Ct))).Active);
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync(Url(closed), Ct)).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_hall_takes_its_seats_with_it()
    {
        var id = await _halls.AddAsync("Hall 420");

        var response = await _admin.DeleteAsync(Url(id), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(Url(id), Ct)).StatusCode);
        Assert.False(await factory.WithDbAsync(db => db.Seats.AnyAsync(s => s.AuditoriumId == id, Ct)));
    }

    [Fact]
    public async Task A_seat_something_still_points_at_is_a_refusal_and_not_a_500()
    {
        // No writer does this: a reservation of this hall's seat for a screening of another hall.
        var id = await _halls.AddAsync("Hall 421");
        var other = await _halls.AddAsync("Hall 422");
        var start = DateTimeOffset.UtcNow.AddDays(3);
        var screening = await _halls.AddScreeningAsync(other, start, start.AddHours(2));
        await factory.WithDbAsync(async db =>
        {
            db.SeatReservations.Add(new SeatReservation
            {
                Id = Guid.NewGuid(),
                ScreeningId = screening,
                SeatId = await db.Seats.Where(s => s.AuditoriumId == id).Select(s => s.Id).FirstAsync(Ct),
                UserId = await db.Users.Where(u => u.Email == AdminEmail).Select(u => u.Id).SingleAsync(Ct),
                HoldId = Guid.NewGuid(),
                Status = ReservationStatus.Sold,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        });

        await RefusedAsync("has_screenings", () => SaveAsync(id, "Hall 421", OtherPlan));
        await RefusedAsync("has_screenings", () => _admin.DeleteAsync(Url(id), Ct));
    }

    // --- Activity -------------------------------------------------------------------------------

    [Fact]
    public async Task Each_change_writes_one_entry_and_a_save_without_changes_none()
    {
        var hall = await HallAsync(CreateAsync("Hall 423"), HttpStatusCode.Created);
        async Task SavedAsync(string name, IReadOnlyList<string> plan) => await HallAsync(SaveAsync(hall.Id, name, plan));
        async Task PostedAsync(string action) => await HallAsync(_admin.PostAsync(Url(hall.Id, action), null, Ct));

        await SavedAsync("sala 423", TestHalls.SmallPlan); // the same
        await PostedAsync("activate"); // it already is
        await SavedAsync("Sala Azul", TestHalls.SmallPlan);
        await SavedAsync("Sala Azul", OtherPlan);
        await SavedAsync("Sala Azul", ["SSS", "SSS"]); // another plan with as many seats
        await SavedAsync("Hall 424", TestHalls.SmallPlan);
        await PostedAsync("deactivate");
        await PostedAsync("deactivate");
        await PostedAsync("activate");
        await _admin.DeleteAsync(Url(hall.Id), Ct);

        // Compared without their order: the machine clock can step back between two changes.
        var entries = await EntriesAsync(hall.Id);
        Assert.Equal(
            new[]
            {
                """hall.created Hall 423 {"capacity": 8}""",
                """hall.updated Sala Azul {"capacity": 8, "fromName": "Hall 423"}""",
                """hall.updated Sala Azul {"capacity": 6, "planChanged": true, "fromCapacity": 8}""",
                """hall.updated Sala Azul {"capacity": 6, "planChanged": true}""",
                """hall.updated Hall 424 {"capacity": 8, "fromName": "Sala Azul", "planChanged": true, "fromCapacity": 6}""",
                """hall.deactivated Hall 424 {"capacity": 8}""",
                """hall.activated Hall 424 {"capacity": 8}""",
                """hall.deleted Hall 424 {"capacity": 8}""",
            }.Order(StringComparer.Ordinal),
            entries.Select(e => $"{e.Action} {e.SubjectLabel} {e.Data}").Order(StringComparer.Ordinal));
        Assert.All(entries, e => Assert.Equal("Daniel Ruiz", e.ActorName));
    }

    [Fact]
    public async Task A_change_whose_entry_cannot_be_written_is_not_made()
    {
        var active = await _halls.AddAsync("Hall 425");
        var closed = await _halls.AddAsync("Hall 426", active: false);
        var before = await StoredAsync();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            """
            CREATE FUNCTION test_refuse_entry() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN RAISE EXCEPTION 'refused by the test'; END $$;
            CREATE TRIGGER test_refuse_entry BEFORE INSERT ON "ActivityEntries"
                FOR EACH ROW EXECUTE FUNCTION test_refuse_entry();
            """, Ct));
        try
        {
            HttpResponseMessage[] answers =
            [
                await CreateAsync("Hall 427"),
                await SaveAsync(active, "Hall 428", OtherPlan),
                await _admin.PostAsync(Url(active, "deactivate"), null, Ct),
                await _admin.PostAsync(Url(closed, "activate"), null, Ct),
                await _admin.DeleteAsync(Url(active), Ct),
            ];
            Assert.All(answers, a => Assert.Equal(HttpStatusCode.InternalServerError, a.StatusCode));
        }
        finally
        {
            await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
                "DROP FUNCTION test_refuse_entry() CASCADE", CancellationToken.None));
        }

        Assert.Equal(before, await StoredAsync());
    }
}
