using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class HoldTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private static CreateHoldRequest Hold(params string[] labels) => new([.. labels.Select(S)]);

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    private static Task<HttpResponseMessage> PostHoldAsync(HttpClient client, Guid screeningId, CreateHoldRequest request) =>
        client.PostAsJsonAsync($"/api/screenings/{screeningId}/holds", request, Ct);

    private static async Task<HoldDto> HoldOkAsync(HttpClient client, Guid screeningId, params string[] labels)
    {
        var response = await PostHoldAsync(client, screeningId, Hold(labels));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
    }

    private static async Task<SeatMapDto> MapAsync(HttpClient client, Guid screeningId) =>
        (await client.GetFromJsonAsync<SeatMapDto>($"/api/screenings/{screeningId}/seats", Ct))!;

    private static SeatStateDto Seat(SeatMapDto map, string label) => map.Seats.Single(s => s.Id == S(label));

    private async Task<ConfirmOutcome> ConfirmAsync(Guid holdId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SeatReservationService>().ConfirmHoldAsync(holdId, Ct);
    }

    /// <summary>A test host whose seat changes are recorded instead of broadcast.</summary>
    private WebApplicationFactory<Program> WithNotifier(ISeatChangeNotifier notifier) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISeatChangeNotifier>();
            services.AddSingleton(notifier);
        }));

    private static HttpClient ClientOf(WebApplicationFactory<Program> host, HttpClient signedIn)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    private sealed class RecordingNotifier : ISeatChangeNotifier
    {
        private readonly ConcurrentQueue<(Guid ScreeningId, IReadOnlyList<SeatStateChange> Changes)> _calls = new();

        public IReadOnlyList<IReadOnlyList<SeatStateChange>> CallsFor(Guid screeningId) =>
            [.. _calls.Where(c => c.ScreeningId == screeningId).Select(c => c.Changes)];

        public Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes, CancellationToken ct)
        {
            _calls.Enqueue((screeningId, changes));
            return Task.CompletedTask;
        }
    }

    private sealed class FailingNotifier : ISeatChangeNotifier
    {
        public Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes, CancellationToken ct) =>
            throw new InvalidOperationException("Broadcast is down.");
    }

    private Task ExpireAsync(Guid holdId) => factory.WithDbAsync(db => db.SeatReservations
        .Where(r => r.HoldId == holdId)
        .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));

    [Fact]
    public async Task Customer_holds_seats_and_sees_them_as_held_by_me()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var me = users[0].Client;

        var response = await PostHoldAsync(me, screening.Id, Hold("A1", "A2"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var hold = (await response.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        Assert.Equal(screening.Id, hold.ScreeningId);
        Assert.Equal(["A1", "A2"], hold.Seats.Select(s => s.Row + s.Number));
        Assert.InRange(
            hold.ExpiresAt,
            DateTimeOffset.UtcNow.AddMinutes(10).AddSeconds(-30),
            DateTimeOffset.UtcNow.AddMinutes(10).AddSeconds(5));
        // The server's own clock, so the web countdown can ignore a wrong device clock.
        Assert.InRange(hold.ServerNow, DateTimeOffset.UtcNow.AddSeconds(-30), DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.InRange(hold.ExpiresAt - hold.ServerNow, TimeSpan.FromMinutes(10).Subtract(TimeSpan.FromSeconds(5)), TimeSpan.FromMinutes(10).Add(TimeSpan.FromSeconds(5)));

        var map = await MapAsync(me, screening.Id);
        Assert.Equal(screening.Id, map.ScreeningId);
        Assert.Equal(HallLayout.AuditoriumId, map.AuditoriumId);
        Assert.Equal((10, 21), (map.Lines, map.Columns));
        Assert.Equal(
            HallLayout.Seats().Select(s => (s.Id, s.Line, s.Column)), map.Seats.Select(s => (s.Id, s.Line, s.Column)));
        Assert.Equal(200, map.Seats.Count);
        foreach (var label in new[] { "A1", "A2" })
        {
            Assert.Equal("held", Seat(map, label).State);
            Assert.True(Seat(map, label).HeldByMe);
        }

        Assert.All(
            map.Seats.Where(s => s.Id != S("A1") && s.Id != S("A2")),
            s => Assert.Equal(("available", false), (s.State, s.HeldByMe)));
        Assert.Equal("Accessible", Seat(map, "J1").Kind);
    }

    [Fact]
    public async Task Other_users_see_held_seats_without_ownership()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        await HoldOkAsync(users[0].Client, screening.Id, "A1");

        var map = await MapAsync(users[1].Client, screening.Id);
        Assert.Equal(("held", false), (Seat(map, "A1").State, Seat(map, "A1").HeldByMe));

        using var anonymous = factory.CreateClient();
        var anonymousMap = await MapAsync(anonymous, screening.Id);
        Assert.Equal(("held", false), (Seat(anonymousMap, "A1").State, Seat(anonymousMap, "A1").HeldByMe));
    }

    [Fact]
    public async Task Seat_map_of_unknown_screening_is_404()
    {
        using var anonymous = factory.CreateClient();

        var response = await anonymous.GetAsync($"/api/screenings/{Guid.NewGuid()}/seats", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Holding_a_taken_seat_holds_nothing()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        await HoldOkAsync(users[0].Client, screening.Id, "A3");
        var previous = await HoldOkAsync(users[1].Client, screening.Id, "B1");

        var response = await PostHoldAsync(users[1].Client, screening.Id, Hold("A2", "A3", "A4"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Seat A3 is no longer available.", body.RootElement.GetProperty("detail").GetString());
        Assert.Equal(
            [S("A3")],
            body.RootElement.GetProperty("takenSeatIds").EnumerateArray().Select(e => e.GetGuid()));

        var map = await MapAsync(users[1].Client, screening.Id);
        Assert.Equal("available", Seat(map, "A2").State);
        Assert.Equal("available", Seat(map, "A4").State);
        Assert.Equal(("held", false), (Seat(map, "A3").State, Seat(map, "A3").HeldByMe));

        // The whole transaction rolled back: user 2's previous hold is untouched.
        Assert.Equal(("held", true), (Seat(map, "B1").State, Seat(map, "B1").HeldByMe));
        var stillHeld = await factory.WithDbAsync(db =>
            db.SeatReservations.CountAsync(r => r.HoldId == previous.HoldId, Ct));
        Assert.Equal(1, stillHeld);
    }

    [Fact]
    public async Task Conflict_detail_lists_every_taken_seat_in_order()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        await HoldOkAsync(users[0].Client, screening.Id, "A6", "A5");

        var response = await PostHoldAsync(users[1].Client, screening.Id, Hold("A6", "A4", "A5"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Seats A5, A6 are no longer available.", body.RootElement.GetProperty("detail").GetString());
        Assert.Equal(
            [S("A5"), S("A6")],
            body.RootElement.GetProperty("takenSeatIds").EnumerateArray().Select(e => e.GetGuid()));
    }

    [Fact]
    public async Task Concurrent_holds_of_the_same_seat_succeed_exactly_once()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 10);
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        string[][] orders = [["D5", "D6", "D7", "D8"], ["D8", "D7", "D6", "D5"], ["D6", "D8", "D5", "D7"]];

        var tasks = users.Select(async (user, i) =>
        {
            await barrier.Task;
            return await PostHoldAsync(user.Client, screening.Id, Hold(orders[i % orders.Length]));
        }).ToList();
        barrier.SetResult();
        var responses = await Task.WhenAll(tasks);

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var rows = await factory.WithDbAsync(db =>
            db.SeatReservations.Where(r => r.ScreeningId == screening.Id).Select(r => r.HoldId).Distinct().CountAsync(Ct));
        Assert.Equal(1, rows);
    }

    [Fact]
    public async Task Racing_seat_changes_never_fail_with_a_server_error()
    {
        // Users sit in a ring: user i holds E(i) and asks for E(i) plus the neighbour's E(i+1), while user i+1
        // does the same with E(i+1) and E(i+2). Each transaction deletes its own row and inserts over the
        // neighbour's, the textbook deadlock cycle without ordered locking. Every user keeps their own seat, so
        // every move gets 409 in practice; the test proves this lock pattern never produces a 5xx.
        var screening = await NewScreeningAsync();
        const int count = 8;
        var users = await TestUsers.CreateCustomersAsync(factory, count);

        for (var round = 1; round <= 10; round++)
        {
            await factory.WithDbAsync(db =>
                db.SeatReservations.Where(r => r.ScreeningId == screening.Id).ExecuteDeleteAsync(Ct));
            for (var i = 0; i < count; i++)
            {
                await HoldOkAsync(users[i].Client, screening.Id, $"E{i + 1}");
            }

            var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = users.Select(async (user, i) =>
            {
                await barrier.Task;
                return await PostHoldAsync(user.Client, screening.Id, Hold($"E{((i + 1) % count) + 1}", $"E{i + 1}"));
            }).ToList();
            barrier.SetResult();
            var responses = await Task.WhenAll(tasks);

            Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        }

        var holdsPerUser = await factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.ScreeningId == screening.Id)
            .GroupBy(r => r.UserId)
            .Select(g => g.Select(r => r.HoldId).Distinct().Count())
            .ToListAsync(Ct));
        Assert.All(holdsPerUser, n => Assert.Equal(1, n));
    }

    [Fact]
    public async Task Concurrent_holds_by_one_user_leave_a_single_hold()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(1, 6).Select(async n =>
        {
            await barrier.Task;
            return await PostHoldAsync(users[0].Client, screening.Id, Hold($"F{n}", $"F{n + 10}"));
        }).ToList();
        barrier.SetResult();
        var responses = await Task.WhenAll(tasks);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var rows = await factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.ScreeningId == screening.Id)
            .Select(r => r.HoldId)
            .ToListAsync(Ct));
        Assert.Equal(2, rows.Count);
        Assert.Single(rows.Distinct());
    }

    [Fact]
    public async Task Taking_a_seat_of_an_expired_hold_releases_the_whole_hold()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        var expired = await HoldOkAsync(users[0].Client, screening.Id, "G1", "G2");
        await ExpireAsync(expired.HoldId);

        await HoldOkAsync(users[1].Client, screening.Id, "G1");

        var left = await factory.WithDbAsync(db =>
            db.SeatReservations.CountAsync(r => r.HoldId == expired.HoldId, Ct));
        Assert.Equal(0, left);
        Assert.Equal(ConfirmOutcome.Gone, await ConfirmAsync(expired.HoldId));
        var map = await MapAsync(users[1].Client, screening.Id);
        Assert.Equal("available", Seat(map, "G2").State);
        Assert.Equal(("held", true), (Seat(map, "G1").State, Seat(map, "G1").HeldByMe));
    }

    public static TheoryData<string> InvalidHolds => new() { "none", "nine", "duplicate", "unknown seat" };

    [Theory]
    [MemberData(nameof(InvalidHolds))]
    public async Task Invalid_holds_are_rejected(string scenario)
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var request = scenario switch
        {
            "none" => Hold(),
            "nine" => Hold([.. Enumerable.Range(1, 9).Select(n => $"C{n}")]),
            "duplicate" => Hold("C1", "C1"),
            "unknown seat" => new CreateHoldRequest([S("C1"), Guid.NewGuid()]),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        var response = await PostHoldAsync(users[0].Client, screening.Id, request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var held = await factory.WithDbAsync(db =>
            db.SeatReservations.CountAsync(r => r.ScreeningId == screening.Id, Ct));
        Assert.Equal(0, held);
    }

    [Fact]
    public async Task Hold_on_unknown_screening_is_404()
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);

        var response = await PostHoldAsync(users[0].Client, Guid.NewGuid(), Hold("A1"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Hold_on_cancelled_or_started_screening_is_409()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var cancelled = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        (await admin.PostAsync($"/api/admin/screenings/{cancelled.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();

        var startedAt = factory.NextSlot().AddYears(-10);
        var started = new Screening
        {
            Id = Guid.NewGuid(),
            MovieId = movie.Id,
            AuditoriumId = HallLayout.AuditoriumId,
            StartsAt = startedAt,
            EndsAt = startedAt.AddMinutes(movie.DurationMinutes + 15),
            Price = 8.50m,
            Status = ScreeningStatus.Scheduled,
            CreatedAt = startedAt.AddDays(-1),
        };
        await factory.WithDbAsync(async db =>
        {
            db.Screenings.Add(started);
            await db.SaveChangesAsync(Ct);
        });
        var users = await TestUsers.CreateCustomersAsync(factory, 1);

        var onCancelled = await PostHoldAsync(users[0].Client, cancelled.Id, Hold("A1"));
        var onStarted = await PostHoldAsync(users[0].Client, started.Id, Hold("A1"));

        Assert.Equal(HttpStatusCode.Conflict, onCancelled.StatusCode);
        Assert.Contains("This screening is cancelled.", await onCancelled.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Conflict, onStarted.StatusCode);
        Assert.Contains("This screening has already started.", await onStarted.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task New_hold_replaces_my_previous_hold()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var first = await HoldOkAsync(users[0].Client, screening.Id, "A5", "A6");

        var second = await HoldOkAsync(users[0].Client, screening.Id, "A6", "A7");

        Assert.NotEqual(first.HoldId, second.HoldId);
        var map = await MapAsync(users[0].Client, screening.Id);
        Assert.Equal(("available", false), (Seat(map, "A5").State, Seat(map, "A5").HeldByMe));
        Assert.Equal(("held", true), (Seat(map, "A6").State, Seat(map, "A6").HeldByMe));
        Assert.Equal(("held", true), (Seat(map, "A7").State, Seat(map, "A7").HeldByMe));
        var rows = await factory.WithDbAsync(db =>
            db.SeatReservations.Where(r => r.ScreeningId == screening.Id).Select(r => r.HoldId).ToListAsync(Ct));
        Assert.Equal([second.HoldId, second.HoldId], rows);
    }

    [Fact]
    public async Task Releasing_a_hold_frees_its_seats()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "A8", "A9");

        var byOther = await users[1].Client.DeleteAsync($"/api/holds/{hold.HoldId}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, byOther.StatusCode);
        Assert.Equal("held", Seat(await MapAsync(users[0].Client, screening.Id), "A8").State);

        var byOwner = await users[0].Client.DeleteAsync($"/api/holds/{hold.HoldId}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, byOwner.StatusCode);

        var map = await MapAsync(users[0].Client, screening.Id);
        Assert.Equal("available", Seat(map, "A8").State);
        Assert.Equal("available", Seat(map, "A9").State);
        var again = await users[0].Client.DeleteAsync($"/api/holds/{hold.HoldId}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Expired_hold_seat_can_be_held_again()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "A10");
        await ExpireAsync(hold.HoldId);

        Assert.Equal("available", Seat(await MapAsync(users[1].Client, screening.Id), "A10").State);
        var response = await PostHoldAsync(users[1].Client, screening.Id, Hold("A10"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var map = await MapAsync(users[1].Client, screening.Id);
        Assert.Equal(("held", true), (Seat(map, "A10").State, Seat(map, "A10").HeldByMe));
    }

    [Fact]
    public async Task Confirmed_hold_shows_as_sold()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "A11", "A12");

        Assert.Equal(ConfirmOutcome.Sold, await ConfirmAsync(hold.HoldId));

        var map = await MapAsync(users[0].Client, screening.Id);
        Assert.Equal(("sold", false), (Seat(map, "A11").State, Seat(map, "A11").HeldByMe));
        Assert.Equal("sold", Seat(map, "A12").State);
        var rows = await factory.WithDbAsync(db =>
            db.SeatReservations.Where(r => r.HoldId == hold.HoldId).ToListAsync(Ct));
        Assert.All(rows, r => Assert.Equal((ReservationStatus.Sold, (DateTimeOffset?)null), (r.Status, r.ExpiresAt)));

        // A sold seat can never be held again, and a new hold of mine does not release it.
        var byOther = await PostHoldAsync(users[1].Client, screening.Id, Hold("A11"));
        Assert.Equal(HttpStatusCode.Conflict, byOther.StatusCode);
        await HoldOkAsync(users[0].Client, screening.Id, "A13");
        Assert.Equal("sold", Seat(await MapAsync(users[0].Client, screening.Id), "A12").State);
        Assert.Equal(ConfirmOutcome.AlreadySold, await ConfirmAsync(hold.HoldId));
    }

    [Fact]
    public async Task Expired_hold_cannot_be_confirmed()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "A14", "A15");
        await ExpireAsync(hold.HoldId);

        Assert.Equal(ConfirmOutcome.Gone, await ConfirmAsync(hold.HoldId));

        var sold = await factory.WithDbAsync(db => db.SeatReservations.CountAsync(
            r => r.ScreeningId == screening.Id && r.Status == ReservationStatus.Sold, Ct));
        Assert.Equal(0, sold);
        Assert.Equal(ConfirmOutcome.Gone, await ConfirmAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Cancelling_screening_with_sold_seats_keeps_them_sold()
    {
        // Sold seats no longer block a cancel (their Paid orders are refunded: ScreeningCancelRefundTests); the seats
        // stay sold, since nothing can be bought for a cancelled screening. This sale has no order.
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "B2");
        Assert.Equal(ConfirmOutcome.Sold, await ConfirmAsync(hold.HoldId));
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var response = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var status = await factory.WithDbAsync(db =>
            db.Screenings.Where(s => s.Id == screening.Id).Select(s => s.Status).SingleAsync(Ct));
        Assert.Equal(ScreeningStatus.Cancelled, status);
        var sold = await factory.WithDbAsync(db => db.SeatReservations.CountAsync(
            r => r.ScreeningId == screening.Id && r.Status == ReservationStatus.Sold, Ct));
        Assert.Equal(1, sold);
    }

    [Fact]
    public async Task Cancelling_screening_deletes_its_holds()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        await HoldOkAsync(users[0].Client, screening.Id, "B3", "B4");
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var cancel = await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var reservations = await factory.WithDbAsync(db =>
            db.SeatReservations.CountAsync(r => r.ScreeningId == screening.Id, Ct));
        Assert.Equal(0, reservations);

        var again = await PostHoldAsync(users[0].Client, screening.Id, Hold("B3"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("This screening is cancelled.", await again.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Hold_left_on_a_cancelled_screening_cannot_be_confirmed()
    {
        // Simulates the outcome of a hold racing a cancel: Held rows survive on a screening that is now
        // Cancelled. Confirming must sell nothing, and new holds must still be refused.
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "B5", "B6");
        await factory.WithDbAsync(db => db.Screenings
            .Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));

        Assert.Equal(ConfirmOutcome.Closed, await ConfirmAsync(hold.HoldId));

        var sold = await factory.WithDbAsync(db => db.SeatReservations.CountAsync(
            r => r.ScreeningId == screening.Id && r.Status == ReservationStatus.Sold, Ct));
        Assert.Equal(0, sold);
        var again = await PostHoldAsync(users[1].Client, screening.Id, Hold("B7"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("This screening is cancelled.", await again.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Holds_racing_a_cancel_never_survive_it()
    {
        // Every hold either commits before the cancel takes the screening row lock (and is deleted by it)
        // or waits for the cancel and is refused. Either way no Held row outlives the cancellation.
        for (var round = 1; round <= 5; round++)
        {
            var screening = await NewScreeningAsync();
            const int count = 8;
            var users = await TestUsers.CreateCustomersAsync(factory, count);
            using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
            var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var holds = users.Select(async (user, i) =>
            {
                await barrier.Task;
                return await PostHoldAsync(user.Client, screening.Id, Hold($"H{i + 1}"));
            }).ToList();
            var cancel = Task.Run(async () =>
            {
                await barrier.Task;
                return await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);
            }, Ct);
            barrier.SetResult();
            var responses = await Task.WhenAll(holds);

            Assert.Equal(HttpStatusCode.OK, (await cancel).StatusCode);
            Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
            var left = await factory.WithDbAsync(db =>
                db.SeatReservations.CountAsync(r => r.ScreeningId == screening.Id, Ct));
            Assert.Equal(0, left);
        }
    }

    [Fact]
    public async Task Confirming_the_same_hold_twice_returns_AlreadySold()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "C10", "C11");

        Assert.Equal(ConfirmOutcome.Sold, await ConfirmAsync(hold.HoldId));
        Assert.Equal(ConfirmOutcome.AlreadySold, await ConfirmAsync(hold.HoldId));

        var rows = await factory.WithDbAsync(db =>
            db.SeatReservations.Where(r => r.ScreeningId == screening.Id).ToListAsync(Ct));
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal((hold.HoldId, ReservationStatus.Sold), (r.HoldId, r.Status)));
    }

    [Fact]
    public async Task Confirming_an_expired_hold_returns_Gone()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "C12", "C13");
        var later = new FakeTimeProvider(hold.ExpiresAt.AddSeconds(1));

        await using var scope = factory.Services.CreateAsyncScope();
        var service = ActivatorUtilities.CreateInstance<SeatReservationService>(scope.ServiceProvider, later);

        Assert.Equal(ConfirmOutcome.Gone, await service.ConfirmHoldAsync(hold.HoldId, Ct));
        var sold = await factory.WithDbAsync(db => db.SeatReservations.CountAsync(
            r => r.ScreeningId == screening.Id && r.Status == ReservationStatus.Sold, Ct));
        Assert.Equal(0, sold);
    }

    [Fact]
    public async Task Confirming_a_hold_of_a_cancelled_screening_returns_Closed()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "C14");
        await factory.WithDbAsync(db => db.Screenings
            .Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));

        Assert.Equal(ConfirmOutcome.Closed, await ConfirmAsync(hold.HoldId));

        var status = await factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.HoldId == hold.HoldId)
            .Select(r => r.Status)
            .SingleAsync(Ct));
        Assert.Equal(ReservationStatus.Held, status);
    }

    [Fact]
    public async Task A_taken_seat_409_does_not_log_an_EF_error()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        await HoldOkAsync(users[0].Client, screening.Id, "C15");
        var before = factory.Logs.Entries.Count;

        var response = await PostHoldAsync(users[1].Client, screening.Id, Hold("C15"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var efErrors = factory.Logs.Entries.Skip(before)
            .Where(e => e.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                && e.Level >= LogLevel.Error)
            .ToList();
        Assert.Empty(efErrors);
    }

    [Fact]
    public async Task Hold_release_and_confirm_notify_the_changed_seats()
    {
        var notifier = new RecordingNotifier();
        await using var host = WithNotifier(notifier);
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var me = ClientOf(host, users[0].Client);

        var first = await HoldOkAsync(me, screening.Id, "A1");
        Assert.Equal(HttpStatusCode.NoContent, (await me.DeleteAsync($"/api/holds/{first.HoldId}", Ct)).StatusCode);
        await HoldOkAsync(me, screening.Id, "A2", "A3");
        var replaced = await HoldOkAsync(me, screening.Id, "A3", "A4");
        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(
                ConfirmOutcome.Sold,
                await scope.ServiceProvider.GetRequiredService<SeatReservationService>().ConfirmHoldAsync(replaced.HoldId, Ct));
        }

        static SeatStateChange C(string label, string state) => new(S(label), state);
        IReadOnlyList<SeatStateChange>[] expected =
        [
            [C("A1", SeatStates.Held)],
            [C("A1", SeatStates.Available)],
            [C("A2", SeatStates.Held), C("A3", SeatStates.Held)],
            [C("A4", SeatStates.Held), C("A2", SeatStates.Available)],
            [C("A3", SeatStates.Sold), C("A4", SeatStates.Sold)],
        ];
        var calls = notifier.CallsFor(screening.Id);
        Assert.Equal(expected.Length, calls.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].OrderBy(c => c.Id), calls[i].OrderBy(c => c.Id));
        }
    }

    [Fact]
    public async Task Seats_of_an_expired_hold_cleared_by_someone_else_are_not_reported_as_freed()
    {
        // A's expired hold covers I1 and I2. B asks for I1 and reads that hold before taking its seat locks.
        // While B waits for the I2 lock, someone else clears A's hold and C takes I2. B must not then broadcast
        // I2 as available: only rows its own deletes removed count as freed.
        var notifier = new RecordingNotifier();
        await using var host = WithNotifier(notifier);
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 3);
        var now = DateTimeOffset.UtcNow;
        var expiredHoldId = Guid.NewGuid();
        SeatReservation Row(int user, Guid holdId, string label, DateTimeOffset expiresAt) => new()
        {
            Id = Guid.NewGuid(),
            ScreeningId = screening.Id,
            SeatId = S(label),
            UserId = users[user].UserId,
            HoldId = holdId,
            Status = ReservationStatus.Held,
            ExpiresAt = expiresAt,
            CreatedAt = now.AddMinutes(-11),
        };
        await factory.WithDbAsync(async db =>
        {
            db.SeatReservations.AddRange(
                Row(0, expiredHoldId, "I1", now.AddMinutes(-1)), Row(0, expiredHoldId, "I2", now.AddMinutes(-1)));
            await db.SaveChangesAsync(Ct);
        });

        await using var blockerScope = factory.Services.CreateAsyncScope();
        var blocker = blockerScope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var blockerTransaction = await blocker.Database.BeginTransactionAsync(Ct);
        await AdvisoryLocks.AcquireAsync(blocker, AdvisoryLocks.Seat(screening.Id, S("I2")), Ct);

        using var b = ClientOf(host, users[1].Client);
        var holdByB = PostHoldAsync(b, screening.Id, Hold("I1"));
        await WaitForAdvisoryLockWaiterAsync();

        await blocker.SeatReservations.Where(r => r.HoldId == expiredHoldId).ExecuteDeleteAsync(Ct);
        blocker.SeatReservations.Add(Row(2, Guid.NewGuid(), "I2", now.AddMinutes(10)));
        await blocker.SaveChangesAsync(Ct);
        await blockerTransaction.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, (await holdByB).StatusCode);
        var calls = notifier.CallsFor(screening.Id);
        Assert.Equal([new SeatStateChange(S("I1"), SeatStates.Held)], Assert.Single(calls));
    }

    private async Task WaitForAdvisoryLockWaiterAsync()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var waiting = await factory.WithDbAsync(db => db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted")
                .SingleAsync(Ct));
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(25, Ct);
        }

        throw new TimeoutException("The hold never waited for the seat lock.");
    }

    [Fact]
    public async Task A_failing_notifier_does_not_fail_the_request()
    {
        await using var host = WithNotifier(new FailingNotifier());
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var me = ClientOf(host, users[0].Client);

        var first = await HoldOkAsync(me, screening.Id, "A5");
        Assert.Equal(HttpStatusCode.NoContent, (await me.DeleteAsync($"/api/holds/{first.HoldId}", Ct)).StatusCode);
        var second = await HoldOkAsync(me, screening.Id, "A6");
        await using var scope = host.Services.CreateAsyncScope();

        Assert.Equal(
            ConfirmOutcome.Sold,
            await scope.ServiceProvider.GetRequiredService<SeatReservationService>().ConfirmHoldAsync(second.HoldId, Ct));
    }

    [Fact]
    public async Task Holds_require_sign_in()
    {
        var screening = await NewScreeningAsync();
        using var anonymous = factory.CreateClient();

        var hold = await PostHoldAsync(anonymous, screening.Id, Hold("A1"));
        var release = await anonymous.DeleteAsync($"/api/holds/{Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, hold.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, release.StatusCode);
    }
}
