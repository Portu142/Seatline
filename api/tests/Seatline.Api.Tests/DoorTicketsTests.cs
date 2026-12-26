using System.Data.Common;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>The list a phone keeps to check a day's tickets without a connection.</summary>
[Collection(ApiCollection.Name)]
public sealed class DoorTicketsTests(SeatlineApiFactory factory)
{
    private const string Validator = "validator@seatline.dev";
    private const string Admin = "admin@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private WebApplicationFactory<Program> NewHost() => factory.WithPayments(services =>
    {
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
    });

    private async Task<ScreeningDto> NewScreeningAtAsync(DateTimeOffset startsAt)
    {
        using var admin = await factory.CreateClientAsAsync(Admin);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, startsAt);
    }

    /// <summary>A new customer buys one seat per entry; returns the tickets in seat order.</summary>
    private async Task<List<Ticket>> BuyAsync(
        WebApplicationFactory<Program> host, Guid screeningId, params (string Seat, Guid Type)[] seats)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. seats.Select(s => S(s.Seat))]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsJsonAsync(
            $"/api/holds/{hold.HoldId}/checkout",
            new CheckoutRequest("en", [.. seats.Select(s => new SeatTypeChoice(S(s.Seat), s.Type))]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(
                OrderStatus.Paid,
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        }

        return await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderBy(t => t.Row).ThenBy(t => t.Number).ToListAsync(Ct));
    }

    private Task<List<Ticket>> BuyGeneralAsync(
        WebApplicationFactory<Program> host, Guid screeningId, params string[] seats) =>
        BuyAsync(host, screeningId, [.. seats.Select(s => (s, DefaultTicketTypes.GeneralId))]);

    [Theory]
    [InlineData("http://localhost", null, "gzip")]
    [InlineData("http://localhost", null, "br")]
    [InlineData("https://localhost", null, "gzip")]
    // A proxy that ends the TLS, as nginx does.
    [InlineData("http://localhost", "https", "br")]
    public async Task The_list_is_sent_compressed_to_whom_accepts_it(string address, string? forwarded, string encoding)
    {
        using var door = await factory.CreateClientAsAsync(Validator);
        using var plain = await door.GetAsync("/api/door/tickets", Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{address}/api/door/tickets");
        request.Headers.Add("Accept-Encoding", encoding);
        if (forwarded is not null)
        {
            request.Headers.Add("X-Forwarded-Proto", forwarded);
        }

        using var response = await door.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([encoding], response.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        await using var body = await response.Content.ReadAsStreamAsync(Ct);
        await using Stream text = encoding == "br"
            ? new BrotliStream(body, CompressionMode.Decompress)
            : new GZipStream(body, CompressionMode.Decompress);
        var list = await JsonSerializer.DeserializeAsync<DoorTicketsDto>(text, JsonSerializerOptions.Web, Ct);
        Assert.NotNull(list);
        Assert.Empty(plain.Content.Headers.ContentEncoding);
        Assert.True(plain.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("/api/door/screenings")]
    [InlineData("/api/movies")]
    [InlineData("/api/auth/me")]
    [InlineData("/openapi/v1.json")]
    public async Task No_other_route_is_compressed(string path)
    {
        using var door = await factory.CreateClientAsAsync(Validator);
        door.DefaultRequestHeaders.Add("Accept-Encoding", "gzip, br");

        using var response = await door.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(response.Content.Headers.ContentEncoding);
        Assert.DoesNotContain("Accept-Encoding", response.Headers.Vary);
    }

    private string CodeOf(Ticket ticket) => factory.Services.GetRequiredService<TicketCodes>().Create(ticket.Id);

    private string HashOf(Ticket ticket) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CodeOf(ticket)))).ToLowerInvariant();

    private async Task AdmitAsync(HttpClient door, Ticket ticket, Guid? scanId = null)
    {
        var response = await door.PostAsJsonAsync(
            "/api/door/validate", new ValidateTicketRequest(ticket.ScreeningId, CodeOf(ticket), scanId), Ct);
        Assert.Equal("Valid", (await response.Content.ReadFromJsonAsync<TicketVerdictDto>(Ct))!.Result);
    }

    private static async Task<DoorTicketsDto> ListAsync(HttpClient door, string date)
    {
        var response = await door.GetAsync($"/api/door/tickets?date={date}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DoorTicketsDto>(Ct))!;
    }

    [Fact]
    public async Task List_has_the_days_tickets_of_every_status_and_no_other_day()
    {
        using var host = NewHost();
        // Madrid is UTC+1: 22:30 UTC on the 10th is still the 10th there, 23:30 UTC is already the 11th.
        var shown = await NewScreeningAtAsync(new DateTimeOffset(2044, 3, 10, 10, 0, 0, TimeSpan.Zero));
        var cancelled = await NewScreeningAtAsync(new DateTimeOffset(2044, 3, 10, 14, 0, 0, TimeSpan.Zero));
        var nextDay = await NewScreeningAtAsync(new DateTimeOffset(2044, 3, 10, 23, 30, 0, TimeSpan.Zero));
        var dayBefore = await NewScreeningAtAsync(new DateTimeOffset(2044, 3, 9, 20, 0, 0, TimeSpan.Zero));
        var tickets = await BuyAsync(
            host,
            shown.Id,
            ("A1", DefaultTicketTypes.GeneralId), ("A2", DefaultTicketTypes.ReducedId), ("A3", DefaultTicketTypes.GeneralId));
        var ofCancelled = (await BuyGeneralAsync(host, cancelled.Id, "B1"))[0];
        await BuyGeneralAsync(host, nextDay.Id, "C1");
        await BuyGeneralAsync(host, dayBefore.Id, "C2");
        using var door = await factory.CreateClientAsAsync(Validator);
        var scan = Guid.NewGuid();
        await AdmitAsync(door, tickets[1], scan);
        await factory.WithDbAsync(db => db.Tickets.Where(t => t.Id == tickets[2].Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Cancelled), Ct));
        using (var admin = host.CreateClient())
        {
            admin.DefaultRequestHeaders.Authorization = new("Bearer", (await factory.LoginAsync(Admin)).AccessToken);
            (await admin.PostAsync($"/api/admin/screenings/{cancelled.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();
        }

        // Its refunds, which cancel the tickets, run after the answer.
        var waited = Stopwatch.StartNew();
        while (await factory.WithDbAsync(db => db.Tickets.AnyAsync(
            t => t.Id == ofCancelled.Id && t.Status != TicketStatus.Cancelled, Ct)))
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), "The cancelled screening was not refunded.");
            await Task.Delay(50, Ct);
        }

        var before = DateTimeOffset.UtcNow;
        var list = await ListAsync(door, "2044-03-10");

        Assert.Equal(new DateOnly(2044, 3, 10), list.Date);
        Assert.InRange(list.AsOf, before.AddSeconds(-5), DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal([shown.Id, cancelled.Id], list.Screenings.Select(s => s.Id));
        Assert.Equal([false, true], list.Screenings.Select(s => s.Cancelled));
        Assert.Equal([2, 0], list.Screenings.Select(s => s.Sold));
        Assert.Equal([1, 0], list.Screenings.Select(s => s.Inside));

        var used = await factory.WithDbAsync(db => db.Tickets.AsNoTracking().SingleAsync(t => t.Id == tickets[1].Id, Ct));
        var sara = (await factory.LoginAsync(Validator)).User.DisplayName;
        DoorTicketDto Expected(Ticket t, string status, string type = "General", bool proof = false) =>
            new(HashOf(t), t.ScreeningId, t.SeatId, t.Row, t.Number, status, type, proof, null, null, null);
        Assert.Equal(
            new[]
            {
                Expected(tickets[0], "Valid"),
                Expected(tickets[1], "Used", "Reduced", true) with
                {
                    UsedAt = used.UsedAt, UsedBy = sara, UsedScanId = scan,
                },
                Expected(tickets[2], "Cancelled"),
                Expected(ofCancelled, "Cancelled"),
            },
            list.Tickets.OrderBy(t => t.Row).ThenBy(t => t.Number));

        // The selector's list still leaves the cancelled screening out.
        var selector = await door.GetFromJsonAsync<DoorScreeningDto[]>("/api/door/screenings?date=2044-03-10", Ct);
        Assert.Equal(list.Screenings[0], Assert.Single(selector!));
    }

    [Fact]
    public async Task List_carries_nothing_about_the_customer_the_order_or_the_price()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2044, 3, 14, 10, 0, 0, TimeSpan.Zero));
        var ticket = (await BuyGeneralAsync(host, screening.Id, "A1"))[0];
        var customer = await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == ticket.OrderId)
            .Join(db.Users, o => o.UserId, u => u.Id, (o, u) => new { u.Id, u.Email, u.DisplayName }).SingleAsync(Ct));
        using var door = await factory.CreateClientAsAsync(Validator);

        var json = await door.GetStringAsync("/api/door/tickets?date=2044-03-14", Ct);

        foreach (var secret in new[]
        {
            customer.Email!, customer.DisplayName, customer.Id.ToString(), CodeOf(ticket), "SL1.",
            ticket.Id.ToString(), ticket.Id.ToString("N"), ticket.OrderId.ToString(), ticket.OrderId.ToString("N"),
        })
        {
            Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }

        // Exactly these fields: a new one has to be thought about here.
        using var document = JsonDocument.Parse(json);
        static IEnumerable<string> Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name);
        Assert.Equal(["asOf", "date", "screenings", "tickets"], Names(document.RootElement));
        Assert.Equal(
            ["id", "movieTitle", "startsAt", "endsAt", "opensAt", "hallName", "sold", "inside", "cancelled"],
            Names(document.RootElement.GetProperty("screenings").EnumerateArray().Single()));
        Assert.Equal(
            [
                "codeHash", "screeningId", "seatId", "row", "number", "status", "typeName", "requiresProof", "usedAt",
                "usedBy", "usedScanId",
            ],
            Names(document.RootElement.GetProperty("tickets").EnumerateArray().Single()));
    }

    [Fact]
    public async Task Used_by_is_the_name_the_phone_reported_when_there_is_one()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2044, 3, 18, 10, 0, 0, TimeSpan.Zero));
        var ticket = (await BuyGeneralAsync(host, screening.Id, "A1"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        await AdmitAsync(door, ticket);
        await factory.WithDbAsync(db => db.Tickets.Where(t => t.Id == ticket.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedReportedBy, "Somebody Else"), Ct));

        var listed = Assert.Single((await ListAsync(door, "2044-03-18")).Tickets);

        Assert.Equal("Somebody Else", listed.UsedBy);
        Assert.Null(listed.UsedScanId);
    }

    [Fact]
    public async Task Names_are_in_the_request_language()
    {
        using var host = NewHost();
        var screening = await NewScreeningAtAsync(new DateTimeOffset(2044, 3, 22, 10, 0, 0, TimeSpan.Zero));
        await BuyAsync(host, screening.Id, ("A1", DefaultTicketTypes.ReducedId));
        using var door = await factory.CreateClientAsAsync(Validator);
        door.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es");

        Assert.Equal("Reducida", Assert.Single((await ListAsync(door, "2044-03-22")).Tickets).TypeName);
    }

    [Fact]
    public async Task Only_door_staff_and_admins_get_the_list()
    {
        using var anonymous = factory.CreateClient();
        using var customer = await factory.CreateClientAsAsync("customer@seatline.dev");
        using var admin = await factory.CreateClientAsAsync(Admin);
        using var door = await factory.CreateClientAsAsync(Validator);
        const string url = "/api/door/tickets?date=2044-01-01";

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(url, Ct)).StatusCode);
        var empty = await ListAsync(door, "2044-01-01");
        Assert.Empty(empty.Screenings);
        Assert.Empty(empty.Tickets);
    }

    [Fact]
    public async Task Without_a_date_it_is_today_in_madrid_with_what_is_still_running()
    {
        using var host = NewHost();
        // 23:15 in Madrid on 9 May (21:15 UTC, summer time); it is still running at 00:20 on the 10th.
        var late = await NewScreeningAtAsync(new DateTimeOffset(2044, 5, 9, 21, 15, 0, TimeSpan.Zero));
        var ticket = (await BuyGeneralAsync(host, late.Id, "A1"))[0];
        var now = new DateTimeOffset(2044, 5, 9, 22, 20, 0, TimeSpan.Zero);
        await using var scope = factory.Services.CreateAsyncScope();
        var tickets = ActivatorUtilities.CreateInstance<DoorTickets>(scope.ServiceProvider, new FakeTimeProvider(now));

        var today = await tickets.ListAsync(null, Ct);
        var tomorrow = await tickets.ListAsync(new DateOnly(2044, 5, 11), Ct);

        Assert.Equal(new DateOnly(2044, 5, 10), today.Date);
        Assert.Equal(now, today.AsOf);
        Assert.Equal(late.Id, Assert.Single(today.Screenings).Id);
        Assert.Equal(HashOf(ticket), Assert.Single(today.Tickets).CodeHash);
        Assert.Empty(tomorrow.Screenings);

        using var door = await factory.CreateClientAsAsync(Validator);
        var real = (await door.GetFromJsonAsync<DoorTicketsDto>("/api/door/tickets", Ct))!;
        Assert.Equal(
            CinemaDays.Today(real.AsOf, TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid")), real.Date);
    }

    [Fact]
    public async Task List_is_dated_before_it_is_read_and_takes_the_same_few_queries_for_any_number_of_tickets()
    {
        using var host = NewHost();
        var one = await NewScreeningAtAsync(new DateTimeOffset(2044, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var many = await NewScreeningAtAsync(new DateTimeOffset(2044, 6, 2, 10, 0, 0, TimeSpan.Zero));
        var more = await NewScreeningAtAsync(new DateTimeOffset(2044, 6, 2, 16, 0, 0, TimeSpan.Zero));
        await BuyGeneralAsync(host, one.Id, "A1");
        await BuyGeneralAsync(host, many.Id, "A1", "A2", "A3", "A4", "A5", "A6");
        await BuyGeneralAsync(host, more.Id, "A1", "A2", "A3");
        var start = new DateTimeOffset(2044, 6, 1, 8, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(start);
        var commands = new CommandClock(clock);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(factory.ConnectionString).AddInterceptors(commands).Options);
        await using var scope = factory.Services.CreateAsyncScope();
        var occupancy = ActivatorUtilities.CreateInstance<OccupancyQueries>(scope.ServiceProvider, db, clock);
        var tickets = ActivatorUtilities.CreateInstance<DoorTickets>(scope.ServiceProvider, db, occupancy, clock);

        var small = await tickets.ListAsync(new DateOnly(2044, 6, 1), Ct);
        var forOne = commands.Count;
        var large = await tickets.ListAsync(new DateOnly(2044, 6, 2), Ct);

        Assert.Single(small.Tickets);
        Assert.Equal(9, large.Tickets.Count);
        Assert.Equal(start, small.AsOf);
        Assert.Equal(3, forOne);
        Assert.Equal(forOne, commands.Count - forOne);
        Assert.Equal(start.AddMinutes(forOne), large.AsOf);
    }

    [Theory]
    [InlineData("/api/door/tickets")]
    [InlineData("/api/door/screenings")]
    public async Task The_first_and_last_day_of_the_calendar_are_400_and_the_ones_beside_them_are_not(string url)
    {
        using var admin = await factory.CreateClientAsAsync(Admin);

        foreach (var day in new[] { "0001-01-01", "9999-12-31" })
        {
            var response = await admin.GetAsync($"{url}?date={day}", Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!;
            Assert.Equal("date", Assert.Single(problem.Errors).Key);
        }

        foreach (var day in new[] { "0001-01-02", "9999-12-30" })
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{url}?date={day}", Ct)).StatusCode);
        }
    }

    /// <summary>Counts the queries, and lets a minute pass at each of them.</summary>
    private sealed class CommandClock(FakeTimeProvider clock) : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count++;
            clock.Advance(TimeSpan.FromMinutes(1));
            return ValueTask.FromResult(result);
        }
    }
}
