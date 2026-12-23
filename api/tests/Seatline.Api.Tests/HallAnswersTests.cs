using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Seatline.Api.Catalog;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Sales;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// With several halls every screening answer names its own, and halls do not get in each other's way. The extra halls
/// are deleted again: other tests on the shared database expect Hall 1 alone.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HallAnswersTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private const string AdminEmail = "admin@seatline.dev";

    private readonly List<Guid> _halls = [];
    private readonly List<Guid> _screenings = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() =>
        await factory.WithDbAsync(async db =>
        {
            var ct = CancellationToken.None;
            await db.Tickets.Where(t => _screenings.Contains(t.ScreeningId)).ExecuteDeleteAsync(ct);
            await db.Orders.Where(o => _screenings.Contains(o.ScreeningId)).ExecuteDeleteAsync(ct);
            await db.Screenings.Where(s => _screenings.Contains(s.Id) || _halls.Contains(s.AuditoriumId)).ExecuteDeleteAsync(ct);
            await db.Auditoriums.Where(a => _halls.Contains(a.Id)).ExecuteDeleteAsync(ct);
        });

    private async Task<Auditorium> NewHallAsync(string name, bool active = true)
    {
        Assert.True(HallPlan.TryParse(["SSS_SSS", "AS___SS"], out var plan, out var error), error);
        var hall = new Auditorium
        {
            Id = Guid.NewGuid(),
            Name = name,
            Lines = plan.Lines,
            Columns = plan.Columns,
            Capacity = plan.Capacity,
            Active = active,
            Seats =
            [
                .. plan.Seats.Select(s => new Seat
                {
                    Id = Guid.NewGuid(), Row = s.Row, Number = s.Number, Line = s.Line, Column = s.Column, Kind = s.Kind,
                }),
            ],
        };
        await factory.WithDbAsync(async db =>
        {
            db.Auditoriums.Add(hall);
            await db.SaveChangesAsync(Ct);
        });
        _halls.Add(hall.Id);
        return hall;
    }

    private async Task<HttpResponseMessage> PostScreeningAsync(
        HttpClient admin, Guid movieId, Guid hallId, DateTimeOffset startsAt) =>
        await admin.PostAsJsonAsync(
            "/api/admin/screenings", new CreateScreeningRequest(movieId, hallId, startsAt, 8.50m), Ct);

    private async Task<ScreeningDto> NewScreeningAsync(
        HttpClient admin, Guid movieId, Guid hallId, DateTimeOffset startsAt)
    {
        var response = await PostScreeningAsync(admin, movieId, hallId, startsAt);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var screening = (await response.Content.ReadFromJsonAsync<ScreeningDto>(Ct))!;
        _screenings.Add(screening.Id);
        return screening;
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<T>(url, Ct))!;

    [Fact]
    public async Task Every_screening_answer_names_its_own_hall()
    {
        var other = await NewHallAsync("Hall 31");
        var startsAt = new DateTimeOffset(2051, 3, 7, 17, 0, 0, TimeSpan.Zero);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);

        // The same time in both halls: they do not overlap each other.
        var first = await NewScreeningAsync(admin, movie.Id, HallLayout.AuditoriumId, startsAt);
        var second = await NewScreeningAsync(admin, movie.Id, other.Id, startsAt);
        Assert.Equal((HallLayout.Name, "Hall 31"), (first.HallName, second.HallName));

        Dictionary<Guid, string> expected = new() { [first.Id] = HallLayout.Name, [second.Id] = "Hall 31" };
        void Names<T>(IEnumerable<T> rows, Func<T, Guid> id, Func<T, string> hall) =>
            Assert.Equal(
                expected.OrderBy(e => e.Key),
                rows.Where(r => expected.ContainsKey(id(r)))
                    .Select(r => KeyValuePair.Create(id(r), hall(r)))
                    .OrderBy(e => e.Key));

        // The stored name, whatever the language: the web translates it.
        admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es");
        var listed = await GetAsync<ScreeningDto[]>(
            admin, "/api/screenings?from=2051-03-07T00:00:00Z&to=2051-03-08T00:00:00Z");
        Names(listed, s => s.Id, s => s.HallName);
        foreach (var (id, name) in expected)
        {
            Assert.Equal(name, (await GetAsync<ScreeningDetailDto>(admin, $"/api/screenings/{id}")).HallName);
        }

        var day = await GetAsync<AdminScreeningDto[]>(admin, "/api/admin/screenings?date=2051-03-07");
        Names(day, s => s.Id, s => s.HallName);
        Assert.Equal(200, Assert.Single(day, s => s.Id == first.Id).Capacity);
        Assert.Equal(other.Capacity, Assert.Single(day, s => s.Id == second.Id).Capacity);

        Names(await GetAsync<OccupancyDto[]>(admin, "/api/admin/occupancy?date=2051-03-07"), o => o.ScreeningId, o => o.HallName);
        var sales = await GetAsync<DaySalesDto>(admin, "/api/admin/sales?date=2051-03-07");
        Names(sales.Screenings, s => s.ScreeningId, s => s.HallName);

        var updated = await admin.PutAsJsonAsync(
            $"/api/admin/screenings/{second.Id}", new UpdateScreeningRequest(movie.Id, startsAt, 9m), Ct);
        Assert.Equal("Hall 31", (await updated.Content.ReadFromJsonAsync<UpdatedScreeningDto>(Ct))!.HallName);
        var unchanged = await admin.PutAsJsonAsync(
            $"/api/admin/screenings/{second.Id}", new UpdateScreeningRequest(movie.Id, startsAt, 9m), Ct);
        Assert.Equal("Hall 31", (await unchanged.Content.ReadFromJsonAsync<UpdatedScreeningDto>(Ct))!.HallName);

        // Cancelling, and cancelling again, which answers from another path.
        for (var i = 0; i < 2; i++)
        {
            var cancelled = await admin.PostAsync($"/api/admin/screenings/{second.Id}/cancel", null, Ct);
            Assert.Equal("Hall 31", (await cancelled.Content.ReadFromJsonAsync<CancelledScreeningDto>(Ct))!.HallName);
        }
    }

    /// <summary>Renames the hall as soon as the cancellation has committed, when the occupancy is notified.</summary>
    private sealed class RenamingNotifier(SeatlineApiFactory factory, Guid hallId) : IOccupancyNotifier
    {
        public Task NotifyAsync(Guid screeningId, CancellationToken ct) => factory.WithDbAsync(db => db.Auditoriums
            .Where(a => a.Id == hallId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Name, "Renamed since"), ct));
    }

    [Fact]
    public async Task Cancelling_reads_the_hall_before_it_commits()
    {
        var hall = await NewHallAsync("Hall 36");
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await NewScreeningAsync(
            admin, movie.Id, hall.Id, new DateTimeOffset(2051, 9, 7, 17, 0, 0, TimeSpan.Zero));
        await using var host = factory.WithPayments(services =>
            services.AddSingleton<IOccupancyNotifier>(new RenamingNotifier(factory, hall.Id)));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;

        var cancelled = await client.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);

        Assert.Equal("Hall 36", (await cancelled.Content.ReadFromJsonAsync<CancelledScreeningDto>(Ct))!.HallName);
        Assert.Equal("Renamed since", await factory.WithDbAsync(
            db => db.Auditoriums.Where(a => a.Id == hall.Id).Select(a => a.Name).SingleAsync(Ct)));
    }

    [Fact]
    public async Task The_door_names_the_hall_of_a_ticket_for_another_screening()
    {
        var other = await NewHallAsync("Sala Dorada");
        var startsAt = new DateTimeOffset(2051, 4, 7, 17, 0, 0, TimeSpan.Zero);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var here = await NewScreeningAsync(admin, movie.Id, HallLayout.AuditoriumId, startsAt);
        var there = await NewScreeningAsync(admin, movie.Id, other.Id, startsAt);
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        users[0].Client.Dispose();
        var now = DateTimeOffset.UtcNow;
        var order = new Order
        {
            Id = Guid.NewGuid(),
            UserId = users[0].UserId,
            ScreeningId = there.Id,
            HoldId = Guid.NewGuid(),
            Amount = 8.50m,
            Status = OrderStatus.Paid,
            Provider = PaymentProviders.Simulated,
            CreatedAt = now,
            PaidAt = now,
        };
        var seat = other.Seats[0];
        var ticket = new Ticket
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            ScreeningId = there.Id,
            SeatId = seat.Id,
            Row = seat.Row,
            Number = seat.Number,
            TicketTypeId = DefaultTicketTypes.GeneralId,
            PaidPrice = 8.50m,
            Status = TicketStatus.Valid,
            CreatedAt = now,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(order);
            db.Tickets.Add(ticket);
            await db.SaveChangesAsync(Ct);
        });
        using var door = await factory.CreateClientAsAsync("validator@seatline.dev");
        door.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es");
        var code = ((TicketCodes)factory.Services.GetService(typeof(TicketCodes))!).Create(ticket.Id);

        var response = await door.PostAsJsonAsync("/api/door/validate", new ValidateTicketRequest(here.Id, code), Ct);
        var verdict = (await response.Content.ReadFromJsonAsync<TicketVerdictDto>(Ct))!;

        Assert.Equal(NotValidReasons.OtherScreening, verdict.Reason);
        Assert.Equal("Sala Dorada", verdict.OtherScreening!.HallName);
    }

    [Theory]
    [InlineData("en", "Hall", "Hall 1", "Hall 32")]
    [InlineData("es", "Sala", "Sala 1", "Sala 32")]
    public async Task The_sales_csv_ends_with_the_shown_hall_name(string language, string header, string first, string second)
    {
        var other = await NewHallAsync("Hall 32");
        var startsAt = new DateTimeOffset(2051, 5, 7, 17, 0, 0, TimeSpan.Zero);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        await NewScreeningAsync(admin, movie.Id, HallLayout.AuditoriumId, startsAt);
        await NewScreeningAsync(admin, movie.Id, other.Id, startsAt.AddHours(1));
        admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);

        var bytes = await admin.GetByteArrayAsync("/api/admin/sales.csv?from=2051-05-07&to=2051-05-07", Ct);

        var separator = language == "es" ? ';' : ',';
        var lastCells = Encoding.UTF8.GetString(bytes)
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(separator)[^1]);
        Assert.Equal([header, first, second], lastCells);
    }

    [Fact]
    public async Task An_inactive_hall_takes_no_screening()
    {
        var closed = await NewHallAsync("Hall 33", active: false);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);

        var response = await PostScreeningAsync(
            admin, movie.Id, closed.Id, new DateTimeOffset(2051, 6, 7, 17, 0, 0, TimeSpan.Zero));

        await AssertInactiveAsync(response, closed.Id);
    }

    [Fact]
    public async Task A_hall_deactivated_while_the_creation_waits_for_its_schedule_lock_takes_no_screening()
    {
        var hall = await NewHallAsync("Hall 34");
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);

        var response = await factory.WithDbAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.AuditoriumSchedule(hall.Id), Ct);
            var creating = PostScreeningAsync(
                admin, movie.Id, hall.Id, new DateTimeOffset(2051, 7, 7, 17, 0, 0, TimeSpan.Zero));
            for (var i = 0; !await AdvisoryLockWaiterAsync(); i++)
            {
                Assert.True(i < 500 && !creating.IsCompleted, "The creation never waited for the hall's schedule lock.");
                await Task.Delay(20, Ct);
            }

            await db.Auditoriums.Where(a => a.Id == hall.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Active, false), Ct);
            await transaction.CommitAsync(Ct);
            return await creating;
        });

        await AssertInactiveAsync(response, hall.Id);
    }

    [Fact]
    public async Task One_hall_still_refuses_an_overlap()
    {
        var hall = await NewHallAsync("Hall 35");
        var startsAt = new DateTimeOffset(2051, 8, 7, 17, 0, 0, TimeSpan.Zero);
        using var admin = await factory.CreateClientAsAsync(AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        await NewScreeningAsync(admin, movie.Id, hall.Id, startsAt);

        var response = await PostScreeningAsync(admin, movie.Id, hall.Id, startsAt.AddMinutes(30));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.StartsWith("Hall 35 is busy", (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Detail);
    }

    [Fact]
    public async Task The_public_hall_list_is_in_natural_order_and_keeps_inactive_halls()
    {
        await NewHallAsync("Hall 10");
        await NewHallAsync("Hall 2", active: false);
        using var anonymous = factory.CreateClient();

        var halls = await GetAsync<AuditoriumDto[]>(anonymous, "/api/auditoriums");

        Assert.Equal(
            [("Hall 1", true), ("Hall 2", false), ("Hall 10", true)],
            halls.Where(h => h.Name is "Hall 1" or "Hall 2" or "Hall 10").Select(h => (h.Name, h.Active)));
    }

    private Task<bool> AdvisoryLockWaiterAsync() =>
        factory.WithDbAsync(async db => await db.Database
            .SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted""")
            .SingleAsync(Ct) > 0);

    private async Task AssertInactiveAsync(HttpResponseMessage response, Guid hallId)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!;
        Assert.Equal(nameof(CreateScreeningRequest.AuditoriumId), Assert.Single(problem.Errors).Key);
        Assert.False(await factory.WithDbAsync(db => db.Screenings.AnyAsync(s => s.AuditoriumId == hallId, Ct)));
    }
}
