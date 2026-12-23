using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Sales;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// How often each seat sells. Every test makes its own halls and owns its days, so its figures are exact on the shared
/// database.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SeatSalesTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private const string Route = "/api/admin/overview/seats";
    private const string AdminEmail = "admin@seatline.dev";

    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    private readonly TestHalls _halls = new(factory);
    private readonly List<Guid> _screenings = [];
    private HttpClient _admin = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _halls.StartAsync();
        _admin = await factory.CreateClientAsAsync(AdminEmail);
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        // Orders hold their screening, so they go before the halls do.
        await factory.WithDbAsync(db =>
            db.Orders.Where(o => _screenings.Contains(o.ScreeningId)).ExecuteDeleteAsync(CancellationToken.None));
        await _halls.CleanAsync();
    }

    private static DateTimeOffset Local(DateOnly day, int hour, int minute = 0)
    {
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, Madrid.GetUtcOffset(local)).ToUniversalTime();
    }

    private async Task<Guid> ScreeningAsync(
        Guid hall, DateTimeOffset startsAt, ScreeningStatus status = ScreeningStatus.Scheduled)
    {
        var id = await _halls.AddScreeningAsync(hall, startsAt, startsAt.AddMinutes(100), status);
        _screenings.Add(id);
        return id;
    }

    /// <summary>The hall's seats, by line and column.</summary>
    private Task<List<Seat>> SeatsAsync(Guid hall) => factory.WithDbAsync(db => db.Seats.AsNoTracking()
        .Where(s => s.AuditoriumId == hall).OrderBy(s => s.Line).ThenBy(s => s.Column).ToListAsync(Ct));

    /// <summary>One order with a ticket for each of those seats.</summary>
    private async Task SellAsync(
        Guid screeningId,
        IReadOnlyList<Seat> seats,
        string provider = PaymentProviders.Simulated,
        OrderStatus status = OrderStatus.Paid,
        TicketStatus ticketStatus = TicketStatus.Valid)
    {
        var counter = provider == PaymentProviders.Counter;
        Guid? buyer = null;
        if (!counter)
        {
            var users = await TestUsers.CreateCustomersAsync(factory, 1);
            users[0].Client.Dispose();
            buyer = users[0].UserId;
        }

        await factory.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var order = new Order
            {
                Id = Guid.NewGuid(),
                UserId = buyer,
                SoldById = counter ? await db.Users.Where(u => u.Email == AdminEmail).Select(u => u.Id).SingleAsync(Ct) : null,
                PaymentMethod = counter ? PaymentMethods.Cash : null,
                ScreeningId = screeningId,
                HoldId = Guid.NewGuid(),
                Amount = seats.Count * 8.50m,
                Status = status,
                Provider = provider,
                CreatedAt = now,
                PaidAt = now,
            };
            db.Orders.Add(order);
            db.Tickets.AddRange(seats.Select(seat => new Ticket
            {
                Id = Guid.NewGuid(),
                OrderId = order.Id,
                ScreeningId = screeningId,
                SeatId = seat.Id,
                Row = seat.Row,
                Number = seat.Number,
                TicketTypeId = DefaultTicketTypes.GeneralId,
                PaidPrice = 8.50m,
                Status = ticketStatus,
                CreatedAt = now,
            }));
            await db.SaveChangesAsync(Ct);
        });
    }

    private static string Query(DateOnly from, DateOnly to, Guid? hall = null) =>
        $"{Route}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}" + (hall is null ? "" : $"&auditoriumId={hall}");

    private async Task<SeatSalesDto> GetAsync(DateOnly from, DateOnly to, Guid? hall = null)
    {
        var response = await _admin.GetAsync(Query(from, to, hall), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SeatSalesDto>(Ct))!;
    }

    [Fact]
    public async Task Each_seat_counts_the_screenings_it_sold_in()
    {
        var from = new DateOnly(2063, 1, 10);
        var hall = await _halls.AddAsync("Hall 901");
        var seats = await SeatsAsync(hall);
        var first = await ScreeningAsync(hall, Local(from, 18));
        var second = await ScreeningAsync(hall, Local(from.AddDays(1), 18));
        await SellAsync(first, [seats[0], seats[1]]);
        await SellAsync(second, [seats[0]]);

        var sales = await GetAsync(from, from.AddDays(6), hall);

        Assert.Equal((from, from.AddDays(6)), (sales.From, sales.To));
        Assert.Equal([new SeatSalesHallDto(hall, "Hall 901", 2)], sales.Halls);
        var map = sales.Hall!;
        Assert.Equal((hall, 2, 5, 2), (map.Id, map.Lines, map.Columns, map.Screenings));
        Assert.Equal(
            seats.Select((s, i) => new SeatSalesSeatDto(
                s.Id, s.Row, s.Number, s.Line, s.Column, s.Kind.ToString(), i == 0 ? 2 : i == 1 ? 1 : 0)),
            map.Seats);
        Assert.Contains(map.Seats, s => s.Kind == "Accessible");
    }

    [Fact]
    public async Task Only_sales_of_scheduled_screenings_count()
    {
        var day = new DateOnly(2063, 2, 10);
        var hall = await _halls.AddAsync("Hall 902");
        var seats = await SeatsAsync(hall);
        var screening = await ScreeningAsync(hall, Local(day, 18));
        await SellAsync(screening, [seats[0]], ticketStatus: TicketStatus.Cancelled);
        await SellAsync(screening, [seats[1]], status: OrderStatus.Refunded);
        await SellAsync(screening, [seats[2]], status: OrderStatus.Pending);
        await SellAsync(screening, [seats[3]], ticketStatus: TicketStatus.Used);
        await SellAsync(screening, [seats[4]], PaymentProviders.Counter);
        var cancelled = await ScreeningAsync(hall, Local(day, 21), ScreeningStatus.Cancelled);
        await SellAsync(cancelled, [seats[5]]);

        var sales = await GetAsync(day, day, hall);

        Assert.Equal(1, Assert.Single(sales.Halls).Screenings);
        Assert.Equal(1, sales.Hall!.Screenings);
        Assert.Equal([0, 0, 0, 1, 1, 0, 0, 0], sales.Hall.Seats.Select(s => s.Sold));
    }

    [Fact]
    public async Task The_range_is_in_cinema_days()
    {
        var from = new DateOnly(2063, 7, 10);
        var to = from.AddDays(2);
        var hall = await _halls.AddAsync("Hall 903");
        var seats = await SeatsAsync(hall);
        // 00:30 cinema time is still the day before in UTC.
        await SellAsync(await ScreeningAsync(hall, Local(from, 0, 30)), [seats[0]]);
        await SellAsync(await ScreeningAsync(hall, Local(to.AddDays(1), 0, 30)), [seats[1]]);

        var sales = await GetAsync(from, to, hall);

        Assert.Equal(1, sales.Hall!.Screenings);
        Assert.Equal([1, 0, 0, 0, 0, 0, 0, 0], sales.Hall.Seats.Select(s => s.Sold));
    }

    [Fact]
    public async Task All_halls_add_up_to_the_tickets_of_the_overview()
    {
        var from = new DateOnly(2063, 4, 10);
        var to = from.AddDays(6);
        var one = await _halls.AddAsync("Hall 904");
        var two = await _halls.AddAsync("Hall 905");
        var oneSeats = await SeatsAsync(one);
        var twoSeats = await SeatsAsync(two);
        var first = await ScreeningAsync(one, Local(from, 18));
        await SellAsync(first, [oneSeats[0], oneSeats[1]]);
        await SellAsync(first, [oneSeats[2]], PaymentProviders.Counter);
        await SellAsync(first, [oneSeats[3]], status: OrderStatus.Refunded);
        await SellAsync(await ScreeningAsync(one, Local(to, 21)), [oneSeats[0]]);
        await SellAsync(await ScreeningAsync(two, Local(from.AddDays(2), 18)), [twoSeats[0], twoSeats[7]]);
        await SellAsync(await ScreeningAsync(two, Local(from.AddDays(-1), 18)), [twoSeats[1]]);

        var overview = (await _admin.GetFromJsonAsync<OverviewDto>(
            $"/api/admin/overview?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", Ct))!;
        var total = 0;
        foreach (var hall in (await GetAsync(from, to)).Halls)
        {
            total += (await GetAsync(from, to, hall.Id)).Hall!.Seats.Sum(s => s.Sold);
        }

        Assert.Equal(6, overview.Totals.Tickets);
        Assert.Equal(overview.Totals.Tickets, total);
    }

    [Fact]
    public async Task Halls_with_screenings_come_in_natural_order()
    {
        var day = new DateOnly(2063, 5, 10);
        var ten = await _halls.AddAsync("Hall 910", active: false);
        var two = await _halls.AddAsync("Hall 92");
        var idle = await _halls.AddAsync("Hall 93");
        await ScreeningAsync(ten, Local(day, 18));
        await ScreeningAsync(two, Local(day, 18));
        await ScreeningAsync(two, Local(day, 21));
        await ScreeningAsync(idle, Local(day.AddDays(1), 18));
        await ScreeningAsync(idle, Local(day, 18), ScreeningStatus.Cancelled);

        var sales = await GetAsync(day, day);

        Assert.Equal(
            [new SeatSalesHallDto(two, "Hall 92", 2), new SeatSalesHallDto(ten, "Hall 910", 1)], sales.Halls);
    }

    [Fact]
    public async Task The_first_hall_answers_for_one_that_is_not_there()
    {
        var day = new DateOnly(2063, 6, 10);
        var second = await _halls.AddAsync("Hall 921");
        var first = await _halls.AddAsync("Hall 920");
        var idle = await _halls.AddAsync("Hall 919");
        await ScreeningAsync(second, Local(day, 18));
        await ScreeningAsync(first, Local(day, 18));

        Assert.Equal(second, (await GetAsync(day, day, second)).Hall!.Id);
        foreach (var asked in new Guid?[] { null, Guid.NewGuid(), idle })
        {
            Assert.Equal(first, (await GetAsync(day, day, asked)).Hall!.Id);
        }

        var empty = await GetAsync(day.AddDays(1), day.AddDays(1), first);
        Assert.Empty(empty.Halls);
        Assert.Null(empty.Hall);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task Only_the_box_office_sees_seat_sales(string? email, HttpStatusCode expected)
    {
        using var client = email is null ? factory.CreateClient() : await factory.CreateClientAsAsync(email);

        var response = await client.GetAsync(Query(new DateOnly(2063, 8, 1), new DateOnly(2063, 8, 7)), Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("from=2063-08-02&to=2063-08-01")]
    [InlineData("from=2063-01-01&to=2064-01-02")]
    [InlineData("to=2063-08-01")]
    [InlineData("from=2063-08-01")]
    public async Task A_bad_range_is_refused(string query)
    {
        var response = await _admin.GetAsync($"{Route}?{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
