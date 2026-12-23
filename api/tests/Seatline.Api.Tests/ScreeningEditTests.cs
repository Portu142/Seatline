using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Controllers;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>
/// <c>PUT /api/admin/screenings/{id}</c>: what an admin may change under which state, the 409 reasons, the no-change
/// answer and the <c>screening.updated</c> entry. Screenings sit in a six-hour slot of their own (<c>NextSlot</c>);
/// every start used here stays within the first three hours of it, with one-hour films, so they never touch a neighbour.
/// Rules that depend on the clock call the action directly with a fake clock (a fake-clock host would break sign-in).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ScreeningEditTests(SeatlineApiFactory factory)
{
    private const string AdminEmail = "admin@seatline.dev";
    private const string Action = ActivityActions.ScreeningUpdated;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private sealed record Setup(ScreeningDto Screening, MovieDto Movie, DateTimeOffset Slot);

    /// <summary>A one-hour film and a screening of it <paramref name="offset"/> into a fresh slot.</summary>
    private async Task<Setup> NewScreeningAsync(TimeSpan offset = default, decimal price = 8.50m)
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin, 60);
        var slot = factory.NextSlot();
        return new Setup(await CatalogApi.CreateScreeningAsync(admin, movie.Id, slot + offset, price), movie, slot);
    }

    private async Task<MovieDto> NewMovieAsync(int minutes)
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        return await CatalogApi.CreateMovieAsync(admin, minutes);
    }

    private async Task<HttpResponseMessage> PutAsync(Guid id, Guid movieId, DateTimeOffset startsAt, decimal price)
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        return await admin.PutAsJsonAsync(
            $"/api/admin/screenings/{id}", new UpdateScreeningRequest(movieId, startsAt, price), Ct);
    }

    private Task<HttpResponseMessage> PutAsync(Setup s, Guid? movieId = null, DateTimeOffset? startsAt = null, decimal? price = null) =>
        PutAsync(s.Screening.Id, movieId ?? s.Screening.MovieId, startsAt ?? s.Screening.StartsAt, price ?? s.Screening.Price);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

    private static async Task<ScreeningDto> OkAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ScreeningDto>(Ct))!;
    }

    /// <summary>Asserts a 409 whose <c>reason</c> extension is <paramref name="reason"/>; returns the problem.</summary>
    private static async Task<JsonElement> ConflictAsync(HttpResponseMessage response, string reason)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal(reason, problem.GetProperty("reason").GetString());
        return problem;
    }

    private Task<List<ActivityEntry>> EntriesAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .Where(e => e.SubjectId == screeningId && e.Action == Action).OrderBy(e => e.At).ToListAsync(Ct));

    private Task<Screening> RowAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Screenings.AsNoTracking().SingleAsync(s => s.Id == screeningId, Ct));

    /// <summary>Calls the update action directly with <paramref name="clock"/>; returns status, reason and the screening.</summary>
    private async Task<(int Status, string? Reason, ScreeningDto? Screening)> UpdateAtAsync(
        TimeProvider clock, Setup s, DateTimeOffset startsAt, Guid? movieId = null, decimal? price = null)
    {
        var adminId = await factory.WithDbAsync(db =>
            db.Users.Where(u => u.Email == AdminEmail).Select(u => u.Id).SingleAsync(Ct));
        await using var scope = factory.Services.CreateAsyncScope();
        var controller = ActivatorUtilities.CreateInstance<AdminScreeningsController>(scope.ServiceProvider, clock);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(JwtRegisteredClaimNames.Sub, adminId.ToString())], "test")),
            },
        };
        var request = new UpdateScreeningRequest(
            movieId ?? s.Screening.MovieId, startsAt, price ?? s.Screening.Price);
        var result = await controller.Update(s.Screening.Id, request, Ct);
        if (result.Value is { } dto)
        {
            return (200, null, new ScreeningDto(
                dto.Id, dto.MovieId, dto.MovieTitle, dto.AuditoriumId, dto.HallName, dto.StartsAt, dto.EndsAt, dto.Price, dto.Status, dto.IsSpectatorDay));
        }

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result.Result);
        if (objectResult.Value is ScreeningDto ok)
        {
            return (200, null, ok);
        }

        var problem = Assert.IsAssignableFrom<ProblemDetails>(objectResult.Value);
        problem.Extensions.TryGetValue("reason", out var reason);
        return (problem.Status ?? 0, reason?.ToString(), null);
    }

    // -- buyers and holds ---------------------------------------------------------------------------------

    /// <summary>A new customer holds, checks out and pays for the seats; the order is Paid with its tickets.</summary>
    private async Task<Guid> BuyOnlineAsync(Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var body = new CheckoutRequest(
            "en", [.. labels.Select(l => new SeatTypeChoice(S(l), DefaultTicketTypes.GeneralId))], null);
        var checkoutResponse = await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", body, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using var scope = factory.Services.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
        Assert.Equal(OrderStatus.Paid, status);
        return orderId;
    }

    /// <summary>The admin sells the seat at the counter, with or without an address for the tickets.</summary>
    private async Task<Guid> SellAtCounterAsync(Guid screeningId, string label, string? email)
    {
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var holdResponse = await admin.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([S(label)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var sale = new CounterSaleRequest(
            hold.HoldId, [new SeatTypeChoice(S(label), DefaultTicketTypes.GeneralId)], null, PaymentMethods.Cash, email, null);
        var response = await admin.PostAsJsonAsync("/api/admin/counter-sales", sale, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CounterSaleDto>(Ct))!.OrderId;
    }

    private async Task HoldAsync(Guid screeningId, string label)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = users[0].Client;
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([S(label)]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // -- what can be edited -------------------------------------------------------------------------------

    [Fact]
    public async Task An_unsold_screening_changes_movie_time_and_price()
    {
        var s = await NewScreeningAsync();
        var longer = await NewMovieAsync(90);
        var newStart = s.Slot + TimeSpan.FromMinutes(90);

        var dto = await OkAsync(await PutAsync(s, longer.Id, newStart, 12.00m));

        Assert.Equal(s.Screening.Id, dto.Id);
        Assert.Equal(longer.Id, dto.MovieId);
        Assert.Equal(longer.Title, dto.MovieTitle);
        Assert.Equal(newStart, dto.StartsAt);
        Assert.Equal(12.00m, dto.Price);
        Assert.Equal("Scheduled", dto.Status);
        var row = await RowAsync(s.Screening.Id);
        Assert.Equal(longer.Id, row.MovieId);
        Assert.Equal(newStart, row.StartsAt);
        Assert.Equal(12.00m, row.Price);
        var cleaning = s.Screening.EndsAt - s.Screening.StartsAt - TimeSpan.FromMinutes(60);
        Assert.Equal(newStart + TimeSpan.FromMinutes(90) + cleaning, row.EndsAt);
    }

    [Fact]
    public async Task A_screening_with_a_buyer_cannot_change_its_movie()
    {
        var s = await NewScreeningAsync();
        await BuyOnlineAsync(s.Screening.Id, "A1");
        var other = await NewMovieAsync(60);

        await ConflictAsync(await PutAsync(s, movieId: other.Id), "has_sales");

        Assert.Equal(s.Movie.Id, (await RowAsync(s.Screening.Id)).MovieId);
        Assert.Empty(await EntriesAsync(s.Screening.Id));
    }

    [Fact]
    public async Task A_screening_with_a_buyer_changes_price_and_moves_when_far_from_now()
    {
        var s = await NewScreeningAsync(Hour);

        await BuyOnlineAsync(s.Screening.Id, "A1");

        var priced = await OkAsync(await PutAsync(s, price: 9.00m));
        Assert.Equal(9.00m, priced.Price);

        var moved = await OkAsync(await PutAsync(s, startsAt: s.Slot + 2 * Hour, price: 9.00m));
        Assert.Equal(s.Slot + 2 * Hour, moved.StartsAt);
        Assert.Equal(2, (await EntriesAsync(s.Screening.Id)).Count);
    }

    [Fact]
    public async Task A_move_with_buyers_to_a_start_within_the_window_is_refused()
    {
        var s = await NewScreeningAsync(3 * Hour);
        await BuyOnlineAsync(s.Screening.Id, "A1");
        var clock = new FakeTimeProvider(s.Slot - TimeSpan.FromMinutes(90));

        var (status, reason, _) = await UpdateAtAsync(clock, s, s.Slot);

        Assert.Equal(409, status);
        Assert.Equal("too_close", reason);
        Assert.Equal(s.Slot + 3 * Hour, (await RowAsync(s.Screening.Id)).StartsAt);
        Assert.Empty(await EntriesAsync(s.Screening.Id));
    }

    [Fact]
    public async Task A_move_with_buyers_of_a_screening_starting_within_the_window_is_refused()
    {
        var s = await NewScreeningAsync(Hour);
        await BuyOnlineAsync(s.Screening.Id, "A1");
        var clock = new FakeTimeProvider(s.Slot);

        var (status, reason, _) = await UpdateAtAsync(clock, s, s.Slot + 2 * Hour);

        Assert.Equal(409, status);
        Assert.Equal("too_close", reason);
        Assert.Empty(await EntriesAsync(s.Screening.Id));
    }

    [Fact]
    public async Task A_move_with_buyers_to_exactly_now_plus_the_window_is_allowed()
    {
        var s = await NewScreeningAsync(3 * Hour);
        await BuyOnlineAsync(s.Screening.Id, "A1");
        var clock = new FakeTimeProvider(s.Slot - 2 * Hour);

        var (status, _, screening) = await UpdateAtAsync(clock, s, s.Slot);

        Assert.Equal(200, status);
        Assert.Equal(s.Slot, screening!.StartsAt);
    }

    [Fact]
    public async Task A_screening_with_a_buyer_can_still_change_its_price_inside_the_window()
    {
        var s = await NewScreeningAsync(Hour);
        await BuyOnlineAsync(s.Screening.Id, "A1");
        var clock = new FakeTimeProvider(s.Slot);

        var (status, _, screening) = await UpdateAtAsync(clock, s, s.Screening.StartsAt, price: 7.00m);

        Assert.Equal(200, status);
        Assert.Equal(7.00m, screening!.Price);
    }

    [Fact]
    public async Task An_unsold_screening_inside_the_window_may_still_move_to_a_future_start()
    {
        var s = await NewScreeningAsync(Hour);
        var clock = new FakeTimeProvider(s.Slot);

        var (status, _, screening) = await UpdateAtAsync(clock, s, s.Slot + 2 * Hour);

        Assert.Equal(200, status);
        Assert.Equal(s.Slot + 2 * Hour, screening!.StartsAt);
    }

    [Fact]
    public async Task A_live_hold_blocks_a_movie_change_but_not_a_price_change()
    {
        var s = await NewScreeningAsync();
        await HoldAsync(s.Screening.Id, "B1");
        var other = await NewMovieAsync(60);

        await ConflictAsync(await PutAsync(s, movieId: other.Id), "has_sales");

        Assert.Equal(11.00m, (await OkAsync(await PutAsync(s, price: 11.00m))).Price);
    }

    [Fact]
    public async Task A_refunded_order_is_not_a_buyer()
    {
        var s = await NewScreeningAsync();
        var orderId = await BuyOnlineAsync(s.Screening.Id, "A1");
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var cancel = await admin.PostAsync($"/api/admin/orders/{orderId}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var status = await factory.WithDbAsync(db =>
            db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync(Ct));
        Assert.Equal(OrderStatus.Refunded, status);
        var other = await NewMovieAsync(60);

        var dto = await OkAsync(await PutAsync(s, movieId: other.Id));

        Assert.Equal(other.Id, dto.MovieId);
    }

    [Fact]
    public async Task A_sale_that_commits_after_the_list_was_read_is_seen_by_the_update()
    {
        var s = await NewScreeningAsync();
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var date = TimeZoneInfo.ConvertTime(s.Screening.StartsAt, TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid"));
        var list = await admin.GetFromJsonAsync<AdminScreeningDto[]>(
            $"/api/admin/screenings?date={date:yyyy-MM-dd}", Ct);
        Assert.Equal(0, list!.Single(x => x.Id == s.Screening.Id).PaidOrders);

        await BuyOnlineAsync(s.Screening.Id, "A1");
        var other = await NewMovieAsync(60);

        await ConflictAsync(await PutAsync(s, movieId: other.Id), "has_sales");
    }

    [Fact]
    public async Task The_list_counts_buyers_and_counter_buyers_without_an_address()
    {
        var s = await NewScreeningAsync();
        await BuyOnlineAsync(s.Screening.Id, "A1");
        await SellAtCounterAsync(s.Screening.Id, "A2", null);
        await SellAtCounterAsync(s.Screening.Id, "A3", "walk-in@test.seatline.dev");
        await SellAtCounterAsync(s.Screening.Id, "A4", null);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var date = TimeZoneInfo.ConvertTime(s.Screening.StartsAt, TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid"));

        var list = await admin.GetFromJsonAsync<AdminScreeningDto[]>(
            $"/api/admin/screenings?date={date:yyyy-MM-dd}", Ct);

        var row = list!.Single(x => x.Id == s.Screening.Id);
        Assert.Equal(4, row.PaidOrders);
        Assert.Equal(2, row.BuyersWithoutEmail);
    }

    // -- refusals -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_started_screening_cannot_be_edited()
    {
        var s = await NewScreeningAsync(Hour);
        var clock = new FakeTimeProvider(s.Slot + Hour);

        var (status, reason, _) = await UpdateAtAsync(clock, s, s.Slot + 2 * Hour, price: 9.00m);

        Assert.Equal(409, status);
        Assert.Equal("screening_started", reason);
        Assert.Empty(await EntriesAsync(s.Screening.Id));
    }

    [Fact]
    public async Task A_cancelled_screening_cannot_be_edited()
    {
        var s = await NewScreeningAsync();
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        Assert.Equal(
            HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/screenings/{s.Screening.Id}/cancel", null, Ct)).StatusCode);

        await ConflictAsync(await PutAsync(s, price: 9.00m), "screening_cancelled");
        Assert.Empty(await EntriesAsync(s.Screening.Id));
    }

    [Fact]
    public async Task A_move_onto_another_screening_is_a_409_naming_the_clash()
    {
        var s = await NewScreeningAsync(3 * Hour);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var neighbour = await CatalogApi.CreateScreeningAsync(admin, s.Movie.Id, s.Slot);

        var problem = await ConflictAsync(await PutAsync(s, startsAt: s.Slot + TimeSpan.FromMinutes(30)), "overlap");

        Assert.Equal("Screening overlaps another one.", problem.GetProperty("title").GetString());
        Assert.Contains("is busy from", problem.GetProperty("detail").GetString());
        Assert.Equal(s.Slot + 3 * Hour, (await RowAsync(s.Screening.Id)).StartsAt);
        Assert.NotEqual(neighbour.Id, s.Screening.Id);
        Assert.Empty(await EntriesAsync(s.Screening.Id));
    }

    [Fact]
    public async Task A_screening_moving_into_its_own_old_slot_is_not_an_overlap()
    {
        var s = await NewScreeningAsync(Hour);

        var dto = await OkAsync(await PutAsync(s, startsAt: s.Screening.StartsAt + TimeSpan.FromMinutes(10)));

        Assert.Equal(s.Screening.StartsAt + TimeSpan.FromMinutes(10), dto.StartsAt);
    }

    [Fact]
    public async Task An_unknown_screening_is_a_404()
    {
        var s = await NewScreeningAsync();

        var response = await PutAsync(Guid.NewGuid(), s.Movie.Id, s.Slot, 8.50m);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_input_is_a_400()
    {
        var s = await NewScreeningAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(s, price: 0.49m)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(s, price: 50.01m)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest, (await PutAsync(s, startsAt: DateTimeOffset.UtcNow.AddDays(-1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(s, movieId: Guid.NewGuid())).StatusCode);
        Assert.Empty(await EntriesAsync(s.Screening.Id));
    }

    // -- the activity entry -------------------------------------------------------------------------------

    [Fact]
    public async Task An_edit_that_changes_nothing_is_a_200_with_no_entry()
    {
        var s = await NewScreeningAsync();

        var dto = await OkAsync(await PutAsync(s));

        Assert.Equal(s.Screening.StartsAt, dto.StartsAt);
        Assert.Empty(await EntriesAsync(s.Screening.Id));
    }

    [Fact]
    public async Task Two_identical_requests_write_one_entry()
    {
        var s = await NewScreeningAsync();
        var newStart = s.Slot + Hour;

        await OkAsync(await PutAsync(s, startsAt: newStart, price: 10.00m));
        await OkAsync(await PutAsync(s, startsAt: newStart, price: 10.00m));

        Assert.Single(await EntriesAsync(s.Screening.Id));
    }

    [Fact]
    public async Task The_entry_lists_only_the_changed_fields()
    {
        var s = await NewScreeningAsync();
        var longer = await NewMovieAsync(90);
        var newStart = s.Slot + Hour;

        await OkAsync(await PutAsync(s, longer.Id, newStart, 8.50m));

        var entry = Assert.Single(await EntriesAsync(s.Screening.Id));
        Assert.Equal(longer.Title, entry.SubjectLabel);
        Assert.False(string.IsNullOrEmpty(entry.ActorName));
        var data = JsonDocument.Parse(entry.Data).RootElement;
        Assert.Equal(0, data.GetProperty("notified").GetInt32());
        Assert.Equal(s.Screening.StartsAt, data.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(s.Screening.HallName, data.GetProperty("auditorium").GetString());
        var changes = data.GetProperty("changes").EnumerateArray().ToDictionary(c => c.GetProperty("field").GetString()!);
        Assert.Equal(["movie", "startsAt"], changes.Keys.Order());
        Assert.Equal(s.Movie.Title, changes["movie"].GetProperty("before").GetString());
        Assert.Equal(longer.Title, changes["movie"].GetProperty("after").GetString());
        Assert.Equal(s.Screening.StartsAt, changes["startsAt"].GetProperty("before").GetDateTimeOffset());
        Assert.Equal(newStart, changes["startsAt"].GetProperty("after").GetDateTimeOffset());
    }

    [Fact]
    public async Task A_price_change_lists_numbers_and_notifies_nobody()
    {
        var s = await NewScreeningAsync(price: 8.50m);
        await BuyOnlineAsync(s.Screening.Id, "A1");

        await OkAsync(await PutAsync(s, price: 9.25m));

        var entry = Assert.Single(await EntriesAsync(s.Screening.Id));
        var data = JsonDocument.Parse(entry.Data).RootElement;
        Assert.Equal(0, data.GetProperty("notified").GetInt32());
        Assert.Equal(s.Screening.StartsAt, data.GetProperty("startsAt").GetDateTimeOffset());
        var change = Assert.Single(data.GetProperty("changes").EnumerateArray());
        Assert.Equal("price", change.GetProperty("field").GetString());
        Assert.Equal(8.50m, change.GetProperty("before").GetDecimal());
        Assert.Equal(9.25m, change.GetProperty("after").GetDecimal());
    }

    // -- fix round 1 --------------------------------------------------------------------------------------

    /// <summary>The state a sale leaves between confirming its seats (Sold) and the order becoming Paid.</summary>
    private async Task SeatSoldWithoutPaidOrderAsync(Guid screeningId, string label)
    {
        var adminId = await factory.WithDbAsync(db =>
            db.Users.Where(u => u.Email == AdminEmail).Select(u => u.Id).SingleAsync(Ct));
        await factory.WithDbAsync(async db =>
        {
            db.SeatReservations.Add(new SeatReservation
            {
                Id = Guid.NewGuid(),
                ScreeningId = screeningId,
                SeatId = S(label),
                UserId = adminId,
                HoldId = Guid.NewGuid(),
                Status = ReservationStatus.Sold,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        });
    }

    [Fact]
    public async Task A_time_change_while_a_sale_is_completing_is_refused_but_a_price_change_is_not()
    {
        var s = await NewScreeningAsync(Hour);
        await SeatSoldWithoutPaidOrderAsync(s.Screening.Id, "C1");

        // Far from the window and with no buyer yet: still refused, whatever the distance.
        await ConflictAsync(await PutAsync(s, startsAt: s.Slot + 2 * Hour), "sale_in_progress");

        var row = await RowAsync(s.Screening.Id);
        Assert.Equal(s.Screening.StartsAt, row.StartsAt);
        Assert.Equal(s.Screening.EndsAt, row.EndsAt);
        Assert.Empty(await EntriesAsync(s.Screening.Id));

        Assert.Equal(9.75m, (await OkAsync(await PutAsync(s, price: 9.75m))).Price);
    }

    [Fact]
    public async Task A_price_only_edit_keeps_ends_at_when_the_film_duration_changed()
    {
        var s = await NewScreeningAsync();
        await factory.WithDbAsync(db => db.Movies.Where(m => m.Id == s.Movie.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.DurationMinutes, 150), Ct));

        var dto = await OkAsync(await PutAsync(s, price: 9.00m));

        Assert.Equal(s.Screening.EndsAt, dto.EndsAt);
        Assert.Equal(s.Screening.EndsAt, (await RowAsync(s.Screening.Id)).EndsAt);
    }
}
