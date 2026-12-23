using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Sales;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>The sales CSV: the writer's format rules and the admin endpoint that serves a period's screenings.</summary>
[Collection(ApiCollection.Name)]
public sealed class SalesCsvTests(SeatlineApiFactory factory)
{
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScreeningSalesDto Row(
        string title = "Dune", int capacity = 80, int sold = 10, decimal revenue = 8.5m, string hall = "Hall 1") =>
        new(
            Guid.NewGuid(),
            title,
            new DateTimeOffset(2047, 3, 10, 18, 30, 0, TimeSpan.FromHours(1)).ToUniversalTime(),
            hall,
            capacity,
            sold,
            revenue,
            2,
            17m);

    private static string Text(byte[] csv) => Encoding.UTF8.GetString(csv).TrimStart('\uFEFF');

    [Fact]
    public void English_uses_commas_and_points()
    {
        var text = Text(SalesCsv.Write([Row()], spanish: false, Madrid));

        Assert.Equal(
            "Date,Start,Film,Seats,Tickets sold,Occupancy %,Revenue,Counter tickets,Counter revenue,Hall\r\n"
            + "2047-03-10,18:30,Dune,80,10,12.5,8.50,2,17.00,Hall 1\r\n",
            text);
    }

    [Fact]
    public void Spanish_uses_semicolons_and_decimal_commas()
    {
        var text = Text(SalesCsv.Write([Row()], spanish: true, Madrid));

        Assert.Equal(
            "Fecha;Hora;Película;Butacas;Entradas vendidas;Ocupación %;Ingresos;Entradas taquilla;Ingresos taquilla;Sala\r\n"
            + "2047-03-10;18:30;Dune;80;10;12,5;8,50;2;17,00;Sala 1\r\n",
            text);
    }

    [Fact]
    public void Starts_with_a_bom()
    {
        var bytes = SalesCsv.Write([], spanish: false, Madrid);

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));
    }

    [Fact]
    public void Quotes_separators_quotes_and_newlines()
    {
        const string title = "Say \"hi\"; then, leave\nnow";

        var english = Text(SalesCsv.Write([Row(title)], spanish: false, Madrid));
        var spanish = Text(SalesCsv.Write([Row(title)], spanish: true, Madrid));

        const string quoted = "\"Say \"\"hi\"\"; then, leave\nnow\"";
        Assert.Contains($",{quoted},", english);
        Assert.Contains($";{quoted};", spanish);
    }

    [Theory]
    [InlineData("=HYPERLINK(1)", "'=HYPERLINK(1)")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    public void Neutralises_formula_cells(string title, string expected)
    {
        var text = Text(SalesCsv.Write([Row(title)], spanish: false, Madrid));

        Assert.Contains($",{expected},", text);
    }

    [Theory]
    [InlineData(false, ",'=1+1\r\n")]
    [InlineData(true, ";'=1+1\r\n")]
    public void Neutralises_a_hall_named_like_a_formula(bool spanish, string ending)
    {
        var text = Text(SalesCsv.Write([Row(hall: "=1+1")], spanish, Madrid));

        Assert.EndsWith(ending, text);
    }

    [Fact]
    public void A_hall_without_seats_has_zero_occupancy()
    {
        var text = Text(SalesCsv.Write([Row(capacity: 0, sold: 0, revenue: 0m)], spanish: false, Madrid));

        Assert.Contains(",0,0,0.0,0.00,", text);
    }

    private async Task<Guid> NewMovieAsync(string title)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var response = await admin.PostAsJsonAsync(
            "/api/admin/movies", new MovieRequest(title, "A synopsis.", 100, "12", null), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<MovieDto>(Ct))!.Id;
    }

    private static DateTimeOffset Local(DateOnly day, int hour, int minute = 0)
    {
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, Madrid.GetUtcOffset(local)).ToUniversalTime();
    }

    private async Task<Guid> NewScreeningAsync(
        Guid movieId, DateTimeOffset startsAt, ScreeningStatus status = ScreeningStatus.Scheduled)
    {
        var screening = new Screening
        {
            Id = Guid.NewGuid(),
            MovieId = movieId,
            AuditoriumId = HallLayout.AuditoriumId,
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

    private async Task SellAsync(Guid screeningId, int count, decimal price, int firstSeat, OrderStatus status = OrderStatus.Paid)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        users[0].Client.Dispose();
        var now = DateTimeOffset.UtcNow;
        var order = new Order
        {
            Id = Guid.NewGuid(),
            UserId = users[0].UserId,
            ScreeningId = screeningId,
            HoldId = Guid.NewGuid(),
            Amount = count * price,
            Status = status,
            Provider = PaymentProviders.Simulated,
            CreatedAt = now,
            PaidAt = now,
        };
        var tickets = Enumerable.Range(firstSeat, count).Select(i => new Ticket
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            ScreeningId = screeningId,
            SeatId = HallLayout.Seats()[i].Id,
            Row = HallLayout.Seats()[i].Row,
            Number = HallLayout.Seats()[i].Number,
            TicketTypeId = DefaultTicketTypes.GeneralId,
            PaidPrice = price,
            Status = TicketStatus.Valid,
            CreatedAt = now,
        }).ToList();
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(order);
            db.Tickets.AddRange(tickets);
            await db.SaveChangesAsync(Ct);
        });
    }

    private async Task<HttpResponseMessage> GetCsvAsync(string query, string? language = null)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        if (language is not null)
        {
            admin.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        }

        return await admin.GetAsync($"/api/admin/sales.csv?{query}", Ct);
    }

    [Fact]
    public async Task Csv_lists_screenings_of_the_range_oldest_first_and_skips_cancelled()
    {
        var day = new DateOnly(2048, 5, 4);
        var early = await NewMovieAsync("Csv early film");
        var late = await NewMovieAsync("Csv late film");
        var gone = await NewMovieAsync("Csv cancelled film");
        var outside = await NewMovieAsync("Csv outside film");
        var lateScreening = await NewScreeningAsync(late, Local(day.AddDays(1), 21));
        var earlyScreening = await NewScreeningAsync(early, Local(day, 18, 30));
        var cancelled = await NewScreeningAsync(gone, Local(day, 20), ScreeningStatus.Cancelled);
        await NewScreeningAsync(outside, Local(day.AddDays(2), 18));
        await SellAsync(earlyScreening, 3, 8.50m, 0);
        await SellAsync(earlyScreening, 2, 8.50m, 3, OrderStatus.Refunded);
        await SellAsync(lateScreening, 1, 8.50m, 0);
        await SellAsync(cancelled, 1, 8.50m, 0);

        var response = await GetCsvAsync($"from={day:yyyy-MM-dd}&to={day.AddDays(1):yyyy-MM-dd}", "en");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        var lines = Text(await response.Content.ReadAsByteArrayAsync(Ct)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith($"{day:yyyy-MM-dd},18:30,Csv early film,{HallLayout.Plan.Capacity},3,", lines[1]);
        Assert.EndsWith(",25.50,0,0.00,Hall 1", lines[1]);
        Assert.StartsWith($"{day.AddDays(1):yyyy-MM-dd},21:00,Csv late film,", lines[2]);
        Assert.DoesNotContain("cancelled", string.Join('\n', lines));
        Assert.DoesNotContain("outside", string.Join('\n', lines));
    }

    [Fact]
    public async Task Csv_language_follows_Accept_Language()
    {
        var english = await GetCsvAsync("from=2048-06-01&to=2048-06-02", "en");
        var spanish = await GetCsvAsync("from=2048-06-01&to=2048-06-02", "es");

        Assert.StartsWith("Date,Start,Film,", Text(await english.Content.ReadAsByteArrayAsync(Ct)));
        Assert.StartsWith("Fecha;Hora;Película;", Text(await spanish.Content.ReadAsByteArrayAsync(Ct)));
    }

    [Fact]
    public async Task Csv_has_attachment_filename()
    {
        var response = await GetCsvAsync("from=2048-07-01&to=2048-07-31");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("seatline-sales-2048-07-01_2048-07-31.csv", response.Content.Headers.ContentDisposition.FileName);
    }

    [Theory]
    [InlineData("from=2048-07-02&to=2048-07-01")]
    [InlineData("from=2048-01-01&to=2049-01-02")]
    [InlineData("from=2048-07-01")]
    [InlineData("to=2048-07-01")]
    [InlineData("from=9999-12-30&to=9999-12-31")]
    public async Task Csv_invalid_range_is_400(string query)
    {
        var response = await GetCsvAsync(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Csv_requires_admin()
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var customer = users[0].Client;
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await customer.GetAsync("/api/admin/sales.csv?from=2048-09-01&to=2048-09-02", Ct)).StatusCode);

        using var anonymous = factory.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/admin/sales.csv?from=2048-09-01&to=2048-09-02", Ct)).StatusCode);
    }
}
