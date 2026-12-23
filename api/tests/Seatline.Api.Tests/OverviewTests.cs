using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Sales;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>
/// The admin overview: period totals, per-day, per-film and per-time-band figures. Sales are written straight to the
/// database so any day can be used; each test owns a distinct range so its figures are exact on the shared database.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OverviewTests(SeatlineApiFactory factory)
{
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    private sealed record Film(Guid Id, string Title);

    private readonly Dictionary<Guid, int> _nextSeat = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Local(DateOnly day, int hour, int minute = 0) =>
        new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, minute)), Madrid.GetUtcOffset(day.ToDateTime(new TimeOnly(hour, minute))))
            .ToUniversalTime();

    private async Task<Film> NewMovieAsync(string? title = null)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var response = await admin.PostAsJsonAsync(
            "/api/admin/movies",
            new MovieRequest(title ?? $"Test movie {Guid.NewGuid():N}", "A synopsis.", 100, "12", null),
            Ct);
        response.EnsureSuccessStatusCode();
        var dto = (await response.Content.ReadFromJsonAsync<MovieDto>(Ct))!;
        return new Film(dto.Id, dto.Title);
    }

    private async Task<Guid> CustomerIdAsync()
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        users[0].Client.Dispose();
        return users[0].UserId;
    }

    private Task<Guid> AdminIdAsync() => factory.WithDbAsync(db =>
        db.Users.Where(u => u.Email == "admin@seatline.dev").Select(u => u.Id).SingleAsync(Ct));

    private async Task<Guid> NewScreeningAsync(
        Film movie, DateTimeOffset startsAt, ScreeningStatus status = ScreeningStatus.Scheduled, Guid? hall = null)
    {
        var screening = new Screening
        {
            Id = Guid.NewGuid(),
            MovieId = movie.Id,
            AuditoriumId = hall ?? HallLayout.AuditoriumId,
            StartsAt = startsAt,
            EndsAt = startsAt.AddMinutes(100),
            Price = 8.50m,
            Status = status,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Screenings.Add(screening);
            await db.SaveChangesAsync(Ct);
        });
        return screening.Id;
    }

    /// <summary>One order of <paramref name="count"/> tickets at <paramref name="price"/> each, on fresh seats.</summary>
    private async Task SellAsync(
        Guid screeningId,
        int count,
        decimal price,
        string provider = PaymentProviders.Simulated,
        OrderStatus status = OrderStatus.Paid,
        TicketStatus ticketStatus = TicketStatus.Valid)
    {
        var now = DateTimeOffset.UtcNow;
        var counter = provider == PaymentProviders.Counter;
        var order = new Order
        {
            Id = Guid.NewGuid(),
            UserId = counter ? null : await CustomerIdAsync(),
            SoldById = counter ? await AdminIdAsync() : null,
            PaymentMethod = counter ? PaymentMethods.Cash : null,
            ScreeningId = screeningId,
            HoldId = Guid.NewGuid(),
            Amount = count * price,
            Status = status,
            Provider = provider,
            CreatedAt = now,
            PaidAt = now,
        };
        var first = _nextSeat.GetValueOrDefault(screeningId);
        _nextSeat[screeningId] = first + count;
        var tickets = Enumerable.Range(first, count).Select(i => new Ticket
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            ScreeningId = screeningId,
            SeatId = HallLayout.SeatId(((char)('A' + i / HallLayout.SeatsPerRow)).ToString(), i % HallLayout.SeatsPerRow + 1),
            Row = ((char)('A' + i / HallLayout.SeatsPerRow)).ToString(),
            Number = i % HallLayout.SeatsPerRow + 1,
            TicketTypeId = DefaultTicketTypes.GeneralId,
            PaidPrice = price,
            Status = ticketStatus,
            CreatedAt = now,
        }).ToList();
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(order);
            db.Tickets.AddRange(tickets);
            await db.SaveChangesAsync(Ct);
        });
    }

    private async Task<OverviewDto> OverviewAsync(DateOnly from, DateOnly to)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var response = await admin.GetAsync($"/api/admin/overview?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OverviewDto>(Ct))!;
    }

    private static int Weekday(DateOnly day) => day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;

    [Fact]
    public async Task Totals_and_previous_follow_the_sale_rule()
    {
        var from = new DateOnly(2047, 3, 10);
        var to = from.AddDays(6);
        var movie = await NewMovieAsync();

        var s1 = await NewScreeningAsync(movie, Local(from, 18));
        var s2 = await NewScreeningAsync(movie, Local(from.AddDays(1), 21));
        await SellAsync(s1, 3, 8.50m);
        await SellAsync(s1, 1, 8.50m, PaymentProviders.Counter);
        await SellAsync(s1, 1, 8.50m, ticketStatus: TicketStatus.Cancelled);
        await SellAsync(s1, 2, 8.50m, status: OrderStatus.Refunded);
        await SellAsync(s2, 2, 7.00m, ticketStatus: TicketStatus.Used);
        var cancelled = await NewScreeningAsync(movie, Local(from.AddDays(2), 18), ScreeningStatus.Cancelled);
        await SellAsync(cancelled, 2, 8.50m);

        var p1 = await NewScreeningAsync(movie, Local(from.AddDays(-3), 18));
        await SellAsync(p1, 2, 8.50m);
        await SellAsync(p1, 1, 8.50m, PaymentProviders.Counter);

        var overview = await OverviewAsync(from, to);

        Assert.Equal(from, overview.From);
        Assert.Equal(to, overview.To);
        Assert.Equal(new PeriodTotalsDto(48m, 6, 400, 2, 8.50m, 1), overview.Totals);
        Assert.Equal(new PeriodTotalsDto(25.50m, 3, 200, 1, 8.50m, 1), overview.Previous);

        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var daily = 0m;
        foreach (var day in overview.Days)
        {
            var sales = await admin.GetFromJsonAsync<DaySalesDto>($"/api/admin/sales?date={day.Date:yyyy-MM-dd}", Ct);
            daily += sales!.Revenue;
            Assert.Equal(sales.Revenue, day.WebRevenue + day.CounterRevenue);
            Assert.Equal(sales.TicketsSold, day.Tickets);
            Assert.Equal(sales.Capacity, day.Capacity);
        }

        Assert.Equal(daily, overview.Totals.Revenue);
        Assert.Equal(new OverviewDayDto(from, 25.50m, 8.50m, 4, 200), overview.Days[0]);
        Assert.Equal(new OverviewDayDto(from.AddDays(1), 14m, 0m, 2, 200), overview.Days[1]);
    }

    [Fact]
    public async Task Capacity_is_the_number_of_seats()
    {
        var day = new DateOnly(2047, 10, 8);
        Assert.True(HallPlan.TryParse(
            ["__SSSSS__", "_SSSSSSS_", "SSSSSSSSS", "SSSSSSSSS", "SSSSSSSSS", "AA_SSS_AA"], out var plan, out var error), error);
        Assert.Equal((6, 9), (plan.Lines, plan.Columns));
        var hall = new Auditorium
        {
            Id = Guid.NewGuid(),
            Name = "Small hall",
            Lines = plan.Lines,
            Columns = plan.Columns,
            Capacity = plan.Capacity,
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
        try
        {
            var screening = await NewScreeningAsync(await NewMovieAsync(), Local(day, 18), hall: hall.Id);

            using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
            var occupancy = await admin.GetFromJsonAsync<OccupancyDto[]>($"/api/admin/occupancy?date={day:yyyy-MM-dd}", Ct);
            Assert.Equal((screening, 46), (Assert.Single(occupancy!).ScreeningId, occupancy![0].Capacity));

            var sales = (await admin.GetFromJsonAsync<DaySalesDto>($"/api/admin/sales?date={day:yyyy-MM-dd}", Ct))!;
            Assert.Equal((46, 46), (sales.Capacity, Assert.Single(sales.Screenings).Capacity));

            var overview = await OverviewAsync(day, day);
            Assert.Equal(46, overview.Totals.Capacity);
            Assert.Equal(46, Assert.Single(overview.Days).Capacity);
            Assert.Equal(46, Assert.Single(overview.Movies).Capacity);
            Assert.Equal(46, overview.Slots.Sum(s => s.Capacity));

            var csv = await admin.GetStringAsync($"/api/admin/sales.csv?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}", Ct);
            var line = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[1];
            Assert.Equal("46", line.Split(',')[3]);
        }
        finally
        {
            // Other tests on the shared database expect Hall 1 alone.
            await factory.WithDbAsync(async db =>
            {
                await db.Screenings.Where(s => s.AuditoriumId == hall.Id).ExecuteDeleteAsync(CancellationToken.None);
                await db.Auditoriums.Where(a => a.Id == hall.Id).ExecuteDeleteAsync(CancellationToken.None);
            });
        }
    }

    [Fact]
    public async Task Days_cover_every_day_of_the_range_including_empty_ones()
    {
        var from = new DateOnly(2047, 4, 7);
        var to = from.AddDays(6);
        var movie = await NewMovieAsync();
        var s1 = await NewScreeningAsync(movie, Local(from.AddDays(1), 18));
        var s2 = await NewScreeningAsync(movie, Local(from.AddDays(4), 21));
        await SellAsync(s1, 2, 8.50m);
        await SellAsync(s2, 1, 8.50m);

        var overview = await OverviewAsync(from, to);

        Assert.Equal(7, overview.Days.Count);
        Assert.Equal(Enumerable.Range(0, 7).Select(from.AddDays), overview.Days.Select(d => d.Date));
        Assert.Equal([0, 2, 0, 0, 1, 0, 0], overview.Days.Select(d => d.Tickets));
        Assert.Equal([0, 200, 0, 0, 200, 0, 0], overview.Days.Select(d => d.Capacity));
        Assert.All(
            overview.Days.Where(d => d.Capacity == 0),
            d => Assert.Equal(new OverviewDayDto(d.Date, 0m, 0m, 0, 0), d));
    }

    [Fact]
    public async Task Days_are_cinema_days_across_the_DST_change()
    {
        // Madrid leaves summer time at 03:00 on 2026-10-25, so that day has 25 hours.
        var from = new DateOnly(2026, 10, 24);
        var to = new DateOnly(2026, 10, 26);
        var movie = await NewMovieAsync();
        var early = await NewScreeningAsync(movie, Local(from, 18));
        var late = await NewScreeningAsync(movie, Local(from.AddDays(1), 23, 15));
        var after = await NewScreeningAsync(movie, Local(to, 1, 30));
        await SellAsync(early, 1, 8.50m);
        await SellAsync(late, 2, 8.50m);
        await SellAsync(after, 3, 8.50m);

        var overview = await OverviewAsync(from, to);

        Assert.Equal([from, from.AddDays(1), to], overview.Days.Select(d => d.Date));
        Assert.Equal([1, 2, 3], overview.Days.Select(d => d.Tickets));
        Assert.Equal(3, overview.Totals.Screenings);
        Assert.Contains(overview.Slots, s => s.Weekday == Weekday(from.AddDays(1)) && s.Band == 3);
        Assert.Contains(overview.Slots, s => s.Weekday == Weekday(to) && s.Band == 0);
    }

    [Fact]
    public async Task Band_boundaries()
    {
        Assert.Equal(0, OverviewQueries.Band(new TimeSpan(16, 59, 0)));
        Assert.Equal(1, OverviewQueries.Band(new TimeSpan(17, 0, 0)));
        Assert.Equal(1, OverviewQueries.Band(new TimeSpan(19, 59, 0)));
        Assert.Equal(2, OverviewQueries.Band(new TimeSpan(20, 0, 0)));
        Assert.Equal(2, OverviewQueries.Band(new TimeSpan(22, 29, 0)));
        Assert.Equal(3, OverviewQueries.Band(new TimeSpan(22, 30, 0)));

        var saturday = new DateOnly(2047, 6, 1);
        while (saturday.DayOfWeek != DayOfWeek.Saturday)
        {
            saturday = saturday.AddDays(1);
        }

        var movie = await NewMovieAsync();
        var screening = await NewScreeningAsync(movie, Local(saturday, 22, 30));
        await SellAsync(screening, 4, 8.50m);

        var overview = await OverviewAsync(saturday, saturday);

        var slot = Assert.Single(overview.Slots);
        Assert.Equal(new OverviewSlotDto(6, 3, 4, 200, 1), slot);
    }

    [Fact]
    public async Task Movies_are_sorted_fullest_first_and_films_without_screenings_are_absent()
    {
        var from = new DateOnly(2047, 7, 8);
        var to = from.AddDays(2);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var low = await NewMovieAsync($"{tag} Low");
        var tieB = await NewMovieAsync($"{tag} Bravo");
        var tieA = await NewMovieAsync($"{tag} Alpha");
        var high = await NewMovieAsync($"{tag} High");
        var none = await NewMovieAsync($"{tag} None");

        await SellAsync(await NewScreeningAsync(low, Local(from, 12)), 2, 8.50m);
        await SellAsync(await NewScreeningAsync(tieB, Local(from, 15)), 20, 8.50m);
        await SellAsync(await NewScreeningAsync(tieA, Local(from, 18)), 20, 8.50m);
        await SellAsync(await NewScreeningAsync(high, Local(from, 21)), 40, 8.50m);
        // Out of range, and cancelled: neither brings "None" into the range.
        await NewScreeningAsync(none, Local(from.AddDays(-5), 18));
        await NewScreeningAsync(none, Local(from.AddDays(1), 18), ScreeningStatus.Cancelled);

        var overview = await OverviewAsync(from, to);

        Assert.Equal(
            [high.Id, tieA.Id, tieB.Id, low.Id],
            overview.Movies.Select(m => m.MovieId));
        var first = overview.Movies[0];
        Assert.Equal($"{tag} High", first.Title);
        Assert.Equal(new OverviewMovieDto(high.Id, $"{tag} High", 40, 200, 340m), first);
    }

    [Fact]
    public async Task Empty_range_gives_zero_totals()
    {
        var from = new DateOnly(2047, 8, 1);

        var overview = await OverviewAsync(from, from.AddDays(2));

        var zero = new PeriodTotalsDto(0m, 0, 0, 0, 0m, 0);
        Assert.Equal(zero, overview.Totals);
        Assert.Equal(zero, overview.Previous);
        Assert.Equal(3, overview.Days.Count);
        Assert.All(overview.Days, d => Assert.Equal(new OverviewDayDto(d.Date, 0m, 0m, 0, 0), d));
        Assert.Empty(overview.Movies);
        Assert.Empty(overview.Slots);
    }

    [Fact]
    public async Task Invalid_ranges_are_400()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var from = new DateOnly(2047, 1, 1);

        var backwards = await admin.GetAsync(
            $"/api/admin/overview?from={from.AddDays(1):yyyy-MM-dd}&to={from:yyyy-MM-dd}", Ct);
        var tooLong = await admin.GetAsync(
            $"/api/admin/overview?from={from:yyyy-MM-dd}&to={from.AddDays(366):yyyy-MM-dd}", Ct);
        var longest = await admin.GetAsync(
            $"/api/admin/overview?from={from:yyyy-MM-dd}&to={from.AddDays(365):yyyy-MM-dd}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/overview", Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await admin.GetAsync("/api/admin/overview?from=0001-01-01&to=0001-01-02", Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await admin.GetAsync("/api/admin/overview?from=9999-12-30&to=9999-12-31", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var problem = await tooLong.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal(400, problem!.Status);
        Assert.Equal(HttpStatusCode.OK, longest.StatusCode);
        var overview = await longest.Content.ReadFromJsonAsync<OverviewDto>(Ct);
        Assert.Equal(366, overview!.Days.Count);
    }

    [Fact]
    public async Task Overview_requires_admin()
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var customer = users[0].Client;
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await customer.GetAsync("/api/admin/overview?from=2047-09-01&to=2047-09-02", Ct)).StatusCode);

        using var anonymous = factory.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/admin/overview?from=2047-09-01&to=2047-09-02", Ct)).StatusCode);
    }
}
