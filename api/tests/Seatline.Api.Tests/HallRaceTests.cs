using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>
/// Two changes at the same moment. The test holds the lock both need, lines the requests up behind it in a known order
/// (PostgreSQL grants it first come, first served) and lets go.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HallRaceTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private const string Route = "/api/admin/auditoriums";

    private static readonly IReadOnlyList<string> OtherPlan = ["SSS", "___", "ASA"];

    private readonly TestHalls _halls = new(factory);
    private HttpClient _admin = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _halls.StartAsync();
        _admin = await factory.CreateClientAsAsync("admin@seatline.dev");
    }

    public ValueTask DisposeAsync()
    {
        _admin.Dispose();
        return _halls.CleanAsync();
    }

    private Task<HttpResponseMessage> CreateAsync(string name) =>
        _admin.PostAsJsonAsync(Route, new SaveHallRequest(name, TestHalls.SmallPlan), Ct);

    private Task<HttpResponseMessage> SaveAsync(Guid id, string name, IReadOnlyList<string>? plan = null) =>
        _admin.PutAsJsonAsync($"{Route}/{id}", new SaveHallRequest(name, plan ?? TestHalls.SmallPlan), Ct);

    private Task<HttpResponseMessage> DeactivateAsync(Guid id) => _admin.PostAsync($"{Route}/{id}/deactivate", null, Ct);

    private Task<HttpResponseMessage> DeleteAsync(Guid id) => _admin.DeleteAsync($"{Route}/{id}", Ct);

    private async Task<Func<Task<HttpResponseMessage>>> FirstScreeningOfAsync(Guid hallId)
    {
        var movie = await CatalogApi.CreateMovieAsync(_admin);
        var startsAt = new DateTimeOffset(2052, 3, 7, 17, 0, 0, TimeSpan.Zero);
        return () => _admin.PostAsJsonAsync(
            "/api/admin/screenings", new CreateScreeningRequest(movie.Id, hallId, startsAt, 8.50m), Ct);
    }

    /// <summary>Sends the requests one after the other while the lock is held, and then lets them go.</summary>
    private Task<HttpResponseMessage[]> LineUpAsync(long key, params Func<Task<HttpResponseMessage>>[] requests) =>
        factory.WithDbAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await AdvisoryLocks.AcquireAsync(db, key, Ct);
            var sent = new List<Task<HttpResponseMessage>>();
            foreach (var request in requests)
            {
                sent.Add(request());
                await factory.WaitForAdvisoryWaitersAsync(key, sent.Count, [.. sent]);
            }

            await transaction.CommitAsync(Ct);
            return await Task.WhenAll(sent);
        });

    private static async Task AssertRefusedAsync(string reason, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(reason, problem.GetProperty("reason").GetString());
    }

    private static async Task AssertNoScreeningAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!;
        Assert.Equal("AuditoriumId", Assert.Single(problem.Errors).Key);
    }

    private static async Task AssertOneAsync(HttpStatusCode won, string reason, HttpResponseMessage[] answers)
    {
        Assert.Single(answers, a => a.StatusCode == won);
        await AssertRefusedAsync(reason, Assert.Single(answers, a => a.StatusCode != won));
    }

    private async Task<HallDto?> HallAsync(Guid id) =>
        (await _admin.GetFromJsonAsync<HallDto[]>(Route, Ct))!.SingleOrDefault(h => h.Id == id);

    // --- Against the first screening of the hall ------------------------------------------------

    [Fact]
    public async Task A_plan_saved_after_the_first_screening_is_refused()
    {
        var id = await _halls.AddAsync("Hall 501");
        var schedule = await FirstScreeningOfAsync(id);

        var answers = await LineUpAsync(
            AdvisoryLocks.AuditoriumSchedule(id), schedule, () => SaveAsync(id, "Hall 501", OtherPlan));

        Assert.Equal(HttpStatusCode.Created, answers[0].StatusCode);
        await AssertRefusedAsync("has_screenings", answers[1]);
        Assert.Equal(TestHalls.SmallPlan, (await HallAsync(id))!.Plan);
    }

    [Fact]
    public async Task A_name_saved_after_the_first_screening_is_refused()
    {
        var id = await _halls.AddAsync("Hall 502");
        var schedule = await FirstScreeningOfAsync(id);

        var answers = await LineUpAsync(
            AdvisoryLocks.AuditoriumSchedule(id), schedule, () => SaveAsync(id, "Hall 503"));

        Assert.Equal(HttpStatusCode.Created, answers[0].StatusCode);
        await AssertRefusedAsync("has_upcoming_screenings", answers[1]);
    }

    [Fact]
    public async Task The_first_screening_after_a_new_plan_and_name_has_both()
    {
        var id = await _halls.AddAsync("Hall 504");
        var schedule = await FirstScreeningOfAsync(id);

        var answers = await LineUpAsync(
            AdvisoryLocks.AuditoriumSchedule(id), () => SaveAsync(id, "Hall 505", OtherPlan), schedule);

        Assert.Equal(HttpStatusCode.OK, answers[0].StatusCode);
        Assert.Equal(HttpStatusCode.Created, answers[1].StatusCode);
        Assert.Equal("Hall 505", (await answers[1].Content.ReadFromJsonAsync<ScreeningDto>(Ct))!.HallName);
        var hall = (await HallAsync(id))!;
        Assert.Equal(OtherPlan, hall.Plan);
        Assert.True(hall.PlanLocked);
    }

    [Fact]
    public async Task A_deactivation_after_the_first_screening_leaves_it_scheduled()
    {
        var id = await _halls.AddAsync("Hall 506");
        var schedule = await FirstScreeningOfAsync(id);

        var answers = await LineUpAsync(AdvisoryLocks.AuditoriumSchedule(id), schedule, () => DeactivateAsync(id));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.OK], answers.Select(a => a.StatusCode));
        var answered = (await answers[1].Content.ReadFromJsonAsync<HallDto>(Ct))!;
        Assert.Equal((false, 1), (answered.Active, answered.UpcomingScreenings));
    }

    [Fact]
    public async Task No_first_screening_after_a_deactivation()
    {
        var id = await _halls.AddAsync("Hall 507");
        var schedule = await FirstScreeningOfAsync(id);

        var answers = await LineUpAsync(AdvisoryLocks.AuditoriumSchedule(id), () => DeactivateAsync(id), schedule);

        Assert.Equal(HttpStatusCode.OK, answers[0].StatusCode);
        await AssertNoScreeningAsync(answers[1]);
        Assert.False((await HallAsync(id))!.PlanLocked);
    }

    [Fact]
    public async Task A_deletion_after_the_first_screening_is_refused()
    {
        var id = await _halls.AddAsync("Hall 508");
        var schedule = await FirstScreeningOfAsync(id);

        var answers = await LineUpAsync(AdvisoryLocks.AuditoriumSchedule(id), schedule, () => DeleteAsync(id));

        Assert.Equal(HttpStatusCode.Created, answers[0].StatusCode);
        await AssertRefusedAsync("has_screenings", answers[1]);
        Assert.NotNull(await HallAsync(id));
    }

    [Fact]
    public async Task No_first_screening_after_a_deletion()
    {
        var id = await _halls.AddAsync("Hall 509");
        var schedule = await FirstScreeningOfAsync(id);

        var answers = await LineUpAsync(AdvisoryLocks.AuditoriumSchedule(id), () => DeleteAsync(id), schedule);

        Assert.Equal(HttpStatusCode.NoContent, answers[0].StatusCode);
        await AssertNoScreeningAsync(answers[1]);
        Assert.Null(await HallAsync(id));
    }

    // --- Rules about all the halls --------------------------------------------------------------

    [Fact]
    public async Task Of_the_last_two_active_halls_one_stays()
    {
        var first = await _halls.AddAsync("Hall 510");
        var second = await _halls.AddAsync("Hall 511");
        await _halls.ActivateOnlyAsync(first, second);

        var answers = await LineUpAsync(
            AdvisoryLocks.HallChanges(), () => DeactivateAsync(first), () => DeactivateAsync(second));

        await AssertOneAsync(HttpStatusCode.OK, "last_active", answers);
        Assert.Equal(1, await factory.WithDbAsync(db => db.Auditoriums.CountAsync(a => a.Active, Ct)));
    }

    [Fact]
    public async Task Of_two_twentieth_halls_one_is_created()
    {
        await _halls.FillToAsync(19);

        var answers = await LineUpAsync(
            AdvisoryLocks.HallChanges(), () => CreateAsync("Hall 512"), () => CreateAsync("Hall 513"));

        await AssertOneAsync(HttpStatusCode.Created, "too_many", answers);
        Assert.Equal(20, await factory.WithDbAsync(db => db.Auditoriums.CountAsync(Ct)));
    }

    [Fact]
    public async Task Of_two_halls_with_the_same_name_one_is_created()
    {
        var answers = await LineUpAsync(
            AdvisoryLocks.HallChanges(), () => CreateAsync("Sala Ñu"), () => CreateAsync("SALA ÑU"));

        await AssertOneAsync(HttpStatusCode.Created, "name_taken", answers);
    }

    // --- Against a writer that takes none of the locks ------------------------------------------

    /// <summary>Runs the request while an uncommitted write that took no advisory lock is in its way, then commits.</summary>
    private Task<HttpResponseMessage> AgainstAsync(Action<AppDbContext> write, Func<Task<HttpResponseMessage>> request) =>
        factory.WithDbAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            write(db);
            await db.SaveChangesAsync(Ct);
            var sent = request();
            await factory.WaitUntilBlockedByAsync(db, sent);
            await transaction.CommitAsync(Ct);
            return await sent;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_index_decides_a_name_that_was_not_there_yet(bool rename)
    {
        var id = await _halls.AddAsync("Hall 514");

        var answer = await AgainstAsync(
            db => db.Auditoriums.Add(TestHalls.New("Sala Única")),
            () => rename ? SaveAsync(id, "SALA ÚNICA") : CreateAsync("SALA ÚNICA"));

        await AssertRefusedAsync("name_taken", answer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_screening_being_added_without_the_schedule_lock_is_seen(bool delete)
    {
        var id = await _halls.AddAsync("Hall 515");
        var start = new DateTimeOffset(2052, 4, 7, 17, 0, 0, TimeSpan.Zero);

        var answer = await AgainstAsync(
            db => db.Screenings.Add(TestHalls.NewScreening(id, start, start.AddHours(2))),
            () => delete ? DeleteAsync(id) : SaveAsync(id, "Hall 515", OtherPlan));

        await AssertRefusedAsync("has_screenings", answer);
    }
}
