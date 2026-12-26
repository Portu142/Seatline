using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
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

/// <summary>Door validation: a ticket of the chosen screening is accepted exactly once.</summary>
[Collection(ApiCollection.Name)]
public sealed class DoorValidationTests(SeatlineApiFactory factory)
{
    private const string Validator = "validator@seatline.dev";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private WebApplicationFactory<Program> NewHost() => factory.WithPayments(services =>
    {
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
    });

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>A new customer buys the seats; returns the order's tickets (row, number order).</summary>
    private async Task<List<Ticket>> BuyAsync(WebApplicationFactory<Program> host, Guid screeningId, params string[] labels)
    {
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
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

    /// <summary>A new customer buys one seat per entry, each with its own ticket type; returns the tickets in seat order.</summary>
    private async Task<List<Ticket>> BuyTypedAsync(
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

    private string CodeOf(Guid ticketId) => factory.Services.GetRequiredService<TicketCodes>().Create(ticketId);

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, Guid screeningId, string code, Guid? scanId = null) =>
        await client.PostAsJsonAsync("/api/door/validate", new ValidateTicketRequest(screeningId, code, scanId), Ct);

    private static async Task<TicketVerdictDto> ValidateAsync(
        HttpClient client, Guid screeningId, string code, Guid? scanId = null)
    {
        var response = await PostAsync(client, screeningId, code, scanId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TicketVerdictDto>(Ct))!;
    }

    private Task<Ticket> TicketAsync(Guid id) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking().SingleAsync(t => t.Id == id, Ct));

    private Task<string> DisplayNameAsync(Guid userId) =>
        factory.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName).SingleAsync(Ct));

    [Fact]
    public async Task Valid_ticket_is_accepted_and_marked_used()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "A1"))[0];
        var validator = await factory.LoginAsync(Validator);
        using var door = await factory.CreateClientAsAsync(Validator);
        var before = DateTimeOffset.UtcNow;

        var verdict = await ValidateAsync(door, screening.Id, CodeOf(ticket.Id));

        Assert.Equal("Valid", verdict.Result);
        Assert.Null(verdict.Reason);
        Assert.NotNull(verdict.Ticket);
        Assert.Equal("A", verdict.Ticket.Row);
        Assert.Equal(1, verdict.Ticket.Number);
        Assert.Null(verdict.OtherScreening);

        var stored = await TicketAsync(ticket.Id);
        Assert.Equal(TicketStatus.Used, stored.Status);
        Assert.NotNull(stored.UsedAt);
        Assert.InRange(stored.UsedAt.Value, before.AddSeconds(-5), DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal(validator.User.Id, stored.UsedByUserId);
    }

    [Fact]
    public async Task Before_the_door_opens_a_good_ticket_is_refused_with_the_opening_time()
    {
        // The real window: the door admits a screening from 45 minutes before it starts. Test screenings start years
        // ahead, so every scan here is early; the ticket stays valid and the other reasons still come first.
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Screenings:DoorOpensMinutesBefore", "45");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
            });
        });
        var screening = await NewScreeningAsync();
        var other = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "A3"))[0];
        using var door = host.CreateClient();
        door.DefaultRequestHeaders.Authorization =
            new("Bearer", (await factory.LoginAsync(Validator)).AccessToken);
        var opensAt = screening.StartsAt.AddMinutes(-45);

        var verdict = await ValidateAsync(door, screening.Id, CodeOf(ticket.Id));
        var elsewhere = await ValidateAsync(door, other.Id, CodeOf(ticket.Id));

        Assert.Equal("NotValid", verdict.Result);
        Assert.Equal("not_open_yet", verdict.Reason);
        Assert.Equal(opensAt, verdict.OpensAt);
        Assert.Equal("A", verdict.Ticket!.Row);
        Assert.Equal(3, verdict.Ticket.Number);
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(ticket.Id)).Status);
        Assert.Equal("other_screening", elsewhere.Reason);
        Assert.Null(elsewhere.OpensAt);
        Assert.Equal("forged", (await ValidateAsync(door, screening.Id, "SL1.nope")).Reason);

        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(screening.StartsAt, madrid).DateTime);
        var list = await door.GetFromJsonAsync<DoorScreeningDto[]>($"/api/door/screenings?date={day:yyyy-MM-dd}", Ct);
        Assert.Equal(opensAt, list!.Single(s => s.Id == screening.Id).OpensAt);
    }

    [Fact]
    public async Task Door_opens_exactly_the_configured_minutes_before_the_start()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var tickets = await BuyAsync(host, screening.Id, "A4", "A5");
        var staff = (await factory.LoginAsync(Validator)).User.Id;
        var window = Options.Create(new ScreeningOptions { DoorOpensMinutesBefore = 45 });
        var oneMinuteEarly = new FakeTimeProvider(screening.StartsAt.AddMinutes(-46));
        var onTheMinute = new FakeTimeProvider(screening.StartsAt.AddMinutes(-45));

        await using var scope = factory.Services.CreateAsyncScope();
        var early = ActivatorUtilities.CreateInstance<DoorValidation>(scope.ServiceProvider, oneMinuteEarly, window);
        var open = ActivatorUtilities.CreateInstance<DoorValidation>(scope.ServiceProvider, onTheMinute, window);

        var tooEarly = await early.ValidateAsync(screening.Id, CodeOf(tickets[0].Id), staff, Ct);
        var admitted = await open.ValidateAsync(screening.Id, CodeOf(tickets[1].Id), staff, Ct);

        Assert.Equal("not_open_yet", tooEarly!.Reason);
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(tickets[0].Id)).Status);
        Assert.Equal("Valid", admitted!.Result);
        Assert.Equal(TicketStatus.Used, (await TicketAsync(tickets[1].Id)).Status);
    }

    [Fact]
    public async Task Second_scan_is_already_used_with_time_and_staff()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "A2"))[0];
        var validator = await factory.LoginAsync(Validator);
        using var door = await factory.CreateClientAsAsync(Validator);
        await ValidateAsync(door, screening.Id, CodeOf(ticket.Id));
        var stored = await TicketAsync(ticket.Id);

        var verdict = await ValidateAsync(door, screening.Id, CodeOf(ticket.Id));

        Assert.Equal("AlreadyUsed", verdict.Result);
        Assert.Null(verdict.Reason);
        Assert.Equal(stored.UsedAt!.Value.ToUnixTimeMilliseconds(), verdict.UsedAt!.Value.ToUnixTimeMilliseconds());
        Assert.Equal(await DisplayNameAsync(validator.User.Id), verdict.UsedBy);
        Assert.False(string.IsNullOrWhiteSpace(verdict.UsedBy));
        Assert.Equal("A", verdict.Ticket!.Row);
        Assert.Equal(2, verdict.Ticket.Number);
        Assert.Equal(TicketStatus.Used, (await TicketAsync(ticket.Id)).Status);
    }

    [Fact]
    public async Task Parallel_scans_accept_exactly_once()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "A3"))[0];
        var code = CodeOf(ticket.Id);
        var clients = await Task.WhenAll(
            Enumerable.Range(0, 20).Select(_ => factory.CreateClientAsAsync(Validator)));
        try
        {
            var verdicts = await Task.WhenAll(
                clients.Select(c => Task.Run(() => ValidateAsync(c, screening.Id, code), Ct)));

            Assert.Equal(1, verdicts.Count(v => v.Result == "Valid"));
            Assert.Equal(19, verdicts.Count(v => v.Result == "AlreadyUsed"));
        }
        finally
        {
            foreach (var client in clients)
            {
                client.Dispose();
            }
        }
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("tampered")]
    public async Task Forged_or_tampered_codes_are_not_valid(string kind)
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, kind == "garbage" ? "A4" : "A5"))[0];
        var genuine = CodeOf(ticket.Id);
        // "SL1." then the id: one changed hex digit of the id no longer matches the signature.
        var code = kind == "garbage" ? "not-a-ticket" : genuine[..4] + (genuine[4] == 'a' ? 'b' : 'a') + genuine[5..];
        using var door = await factory.CreateClientAsAsync(Validator);

        var verdict = await ValidateAsync(door, screening.Id, code);

        Assert.Equal("NotValid", verdict.Result);
        Assert.Equal("forged", verdict.Reason);
        Assert.Null(verdict.Ticket);
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(ticket.Id)).Status);
    }

    [Fact]
    public async Task Validly_signed_unknown_ticket_is_not_valid()
    {
        var screening = await NewScreeningAsync();
        using var door = await factory.CreateClientAsAsync(Validator);

        var verdict = await ValidateAsync(door, screening.Id, CodeOf(Guid.NewGuid()));

        Assert.Equal("NotValid", verdict.Result);
        Assert.Equal("unknown", verdict.Reason);
        Assert.Null(verdict.Ticket);
    }

    [Fact]
    public async Task Cancelled_ticket_is_not_valid()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "A6"))[0];
        await factory.WithDbAsync(db => db.Tickets.Where(t => t.Id == ticket.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Cancelled), Ct));
        using var door = await factory.CreateClientAsAsync(Validator);

        var verdict = await ValidateAsync(door, screening.Id, CodeOf(ticket.Id));

        Assert.Equal("NotValid", verdict.Result);
        Assert.Equal("cancelled", verdict.Reason);
        Assert.Equal(TicketStatus.Cancelled, (await TicketAsync(ticket.Id)).Status);
    }

    [Fact]
    public async Task Ticket_of_another_screening_names_it()
    {
        using var host = NewHost();
        var chosen = await NewScreeningAsync();
        var other = await NewScreeningAsync();
        var tickets = await BuyAsync(host, other.Id, "A7", "A8");
        using var door = await factory.CreateClientAsAsync(Validator);
        var otherTitle = await factory.WithDbAsync(db => db.Movies
            .Where(m => m.Id == other.MovieId).Select(m => m.Title).SingleAsync(Ct));

        var verdict = await ValidateAsync(door, chosen.Id, CodeOf(tickets[0].Id));

        Assert.Equal("NotValid", verdict.Result);
        Assert.Equal("other_screening", verdict.Reason);
        Assert.NotNull(verdict.OtherScreening);
        Assert.Equal(otherTitle, verdict.OtherScreening.MovieTitle);
        Assert.Equal(other.StartsAt.ToUnixTimeSeconds(), verdict.OtherScreening.StartsAt.ToUnixTimeSeconds());
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(tickets[0].Id)).Status);

        // A used ticket of another screening still says "other screening", not "already used".
        Assert.Equal("Valid", (await ValidateAsync(door, other.Id, CodeOf(tickets[1].Id))).Result);
        var used = await ValidateAsync(door, chosen.Id, CodeOf(tickets[1].Id));
        Assert.Equal("NotValid", used.Result);
        Assert.Equal("other_screening", used.Reason);
        Assert.Equal(otherTitle, used.OtherScreening!.MovieTitle);
    }

    [Fact]
    public async Task Code_with_whitespace_is_trimmed()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "A9"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);

        var verdict = await ValidateAsync(door, screening.Id, $"  {CodeOf(ticket.Id)}\n");

        Assert.Equal("Valid", verdict.Result);
        Assert.Equal(TicketStatus.Used, (await TicketAsync(ticket.Id)).Status);
    }

    [Fact]
    public async Task Cancelled_or_unknown_screening_is_404()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "A10"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);

        var unknown = await PostAsync(door, Guid.NewGuid(), CodeOf(ticket.Id));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        // Set directly (a real cancel would refund the order) and restored afterwards: a Paid order left on a
        // Cancelled screening in the shared database would be refunded by the next sweep anywhere.
        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));
        try
        {
            var cancelled = await PostAsync(door, screening.Id, CodeOf(ticket.Id));
            Assert.Equal(HttpStatusCode.NotFound, cancelled.StatusCode);
            Assert.NotEqual(TicketStatus.Used, (await TicketAsync(ticket.Id)).Status);
        }
        finally
        {
            await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Scheduled)));
        }
    }

    [Fact]
    public async Task Malformed_body_is_400()
    {
        var screening = await NewScreeningAsync();
        using var door = await factory.CreateClientAsAsync(Validator);

        var missingCode = await door.PostAsJsonAsync("/api/door/validate", new { screeningId = screening.Id }, Ct);
        var emptyCode = await PostAsync(door, screening.Id, "");
        var missingScreening = await door.PostAsJsonAsync("/api/door/validate", new { code = CodeOf(Guid.NewGuid()) }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, missingCode.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, emptyCode.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingScreening.StatusCode);
    }

    [Fact]
    public async Task Customer_is_forbidden_and_anonymous_unauthorized()
    {
        var screening = await NewScreeningAsync();
        var code = CodeOf(Guid.NewGuid());
        using var customer = await factory.CreateClientAsAsync("customer@seatline.dev");
        using var anonymous = factory.CreateClient();
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(customer, screening.Id, code)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(anonymous, screening.Id, code)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, screening.Id, code)).StatusCode);
    }

    [Fact]
    public async Task A_valid_verdict_carries_the_ticket_type_and_whether_it_needs_proof()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var tickets = await BuyTypedAsync(
            host, screening.Id, ("J1", DefaultTicketTypes.GeneralId), ("J2", DefaultTicketTypes.ReducedId));
        using var door = await factory.CreateClientAsAsync(Validator);

        var general = await ValidateAsync(door, screening.Id, CodeOf(tickets[0].Id));
        var reduced = await ValidateAsync(door, screening.Id, CodeOf(tickets[1].Id));
        var again = await ValidateAsync(door, screening.Id, CodeOf(tickets[1].Id));

        Assert.Equal("Valid", general.Result);
        Assert.Equal(new VerdictTicketTypeDto("General", false), general.TicketType);
        Assert.Equal("Valid", reduced.Result);
        Assert.Equal(new VerdictTicketTypeDto("Reduced", true), reduced.TicketType);
        Assert.Equal("AlreadyUsed", again.Result);
        Assert.Null(again.TicketType);
    }

    [Fact]
    public async Task Verdicts_that_are_not_valid_carry_no_ticket_type()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var other = await NewScreeningAsync();
        var tickets = await BuyTypedAsync(host, other.Id, ("J3", DefaultTicketTypes.ReducedId));
        using var door = await factory.CreateClientAsAsync(Validator);

        var verdict = await ValidateAsync(door, screening.Id, CodeOf(tickets[0].Id));

        Assert.Equal("NotValid", verdict.Result);
        Assert.Null(verdict.TicketType);
    }

    [Fact]
    public async Task Repeating_a_scan_id_is_the_same_admission_and_any_other_scan_is_already_used()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyTypedAsync(host, screening.Id, ("C1", DefaultTicketTypes.ReducedId)))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var scan = Guid.NewGuid();

        var first = await ValidateAsync(door, screening.Id, CodeOf(ticket.Id), scan);
        var stored = await TicketAsync(ticket.Id);
        var again = await ValidateAsync(admin, screening.Id, CodeOf(ticket.Id), scan);
        var other = await ValidateAsync(door, screening.Id, CodeOf(ticket.Id), Guid.NewGuid());
        var without = await ValidateAsync(door, screening.Id, CodeOf(ticket.Id));

        Assert.Equal("Valid", first.Result);
        Assert.Equal(scan, stored.UsedScanId);
        Assert.Null(stored.UsedReportedBy);
        Assert.Equal(first, again);
        Assert.Equal(new VerdictTicketTypeDto("Reduced", true), again.TicketType);
        Assert.Equal("AlreadyUsed", other.Result);
        Assert.Equal("AlreadyUsed", without.Result);
        Assert.NotNull(other.UsedAt);

        var after = await TicketAsync(ticket.Id);
        Assert.Equal(stored.UsedAt, after.UsedAt);
        Assert.Equal(stored.UsedByUserId, after.UsedByUserId);
        Assert.Equal(scan, after.UsedScanId);
    }

    [Fact]
    public async Task A_ticket_used_without_a_scan_id_is_already_used_for_every_scan()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "C2"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);

        Assert.Equal("Valid", (await ValidateAsync(door, screening.Id, CodeOf(ticket.Id))).Result);

        Assert.Null((await TicketAsync(ticket.Id)).UsedScanId);
        Assert.Equal("AlreadyUsed", (await ValidateAsync(door, screening.Id, CodeOf(ticket.Id))).Result);
        Assert.Equal("AlreadyUsed", (await ValidateAsync(door, screening.Id, CodeOf(ticket.Id), Guid.NewGuid())).Result);
    }

    [Fact]
    public async Task A_scan_id_sent_with_another_ticket_is_another_scan()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var tickets = await BuyAsync(host, screening.Id, "C3", "C4", "C5");
        using var door = await factory.CreateClientAsAsync(Validator);
        var scan = Guid.NewGuid();
        await ValidateAsync(door, screening.Id, CodeOf(tickets[0].Id), scan);
        await ValidateAsync(door, screening.Id, CodeOf(tickets[2].Id), Guid.NewGuid());

        var fresh = await ValidateAsync(door, screening.Id, CodeOf(tickets[1].Id), scan);
        var used = await ValidateAsync(door, screening.Id, CodeOf(tickets[2].Id), scan);

        Assert.Equal("Valid", fresh.Result);
        Assert.Equal(4, fresh.Ticket!.Number);
        Assert.Equal("AlreadyUsed", used.Result);
    }

    [Fact]
    public async Task A_repeated_scan_id_does_not_come_before_cancelled_or_other_screening()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var other = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "C6"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        var scan = Guid.NewGuid();
        await ValidateAsync(door, screening.Id, CodeOf(ticket.Id), scan);

        Assert.Equal("other_screening", (await ValidateAsync(door, other.Id, CodeOf(ticket.Id), scan)).Reason);
        await factory.WithDbAsync(db => db.Tickets.Where(t => t.Id == ticket.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Cancelled), Ct));
        Assert.Equal("cancelled", (await ValidateAsync(door, screening.Id, CodeOf(ticket.Id), scan)).Reason);
    }

    [Fact]
    public async Task The_same_scan_sent_many_times_at_once_is_valid_every_time_and_counted_once()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "C7"))[0];
        var staff = (await factory.LoginAsync(Validator)).User.Id;
        var scan = Guid.NewGuid();
        var notified = new CountingNotifier();

        var verdicts = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(
            async () =>
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var validation = ActivatorUtilities.CreateInstance<DoorValidation>(scope.ServiceProvider, notified);
                return await validation.ValidateAsync(screening.Id, CodeOf(ticket.Id), staff, Ct, scan);
            },
            Ct)));

        Assert.All(verdicts, v => Assert.Equal("Valid", v!.Result));
        Assert.Equal(1, notified.Count);
    }

    [Fact]
    public async Task Already_used_names_who_the_phone_reported()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "C8"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        await ValidateAsync(door, screening.Id, CodeOf(ticket.Id));
        await factory.WithDbAsync(db => db.Tickets.Where(t => t.Id == ticket.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedReportedBy, "Somebody Else"), Ct));

        Assert.Equal("Somebody Else", (await ValidateAsync(door, screening.Id, CodeOf(ticket.Id))).UsedBy);
    }

    [Fact]
    public async Task An_admission_is_logged_and_notified_when_the_phone_hangs_up_right_after_it()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "D1"))[0];
        var staff = (await factory.LoginAsync(Validator)).User.Id;
        using var request = new CancellationTokenSource();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(factory.ConnectionString).AddInterceptors(new HangUpAfterUpdate(request)).Options);
        await using var scope = factory.Services.CreateAsyncScope();
        var notified = new CountingNotifier();
        var validation = ActivatorUtilities.CreateInstance<DoorValidation>(scope.ServiceProvider, db, notified);

        var failure = await Record.ExceptionAsync(
            () => validation.ValidateAsync(screening.Id, CodeOf(ticket.Id), staff, request.Token));

        Assert.True(request.IsCancellationRequested);
        Assert.Equal(TicketStatus.Used, (await TicketAsync(ticket.Id)).Status);
        Assert.Equal(1, notified.Count);
        Assert.Single(factory.Logs.Entries, e => e.Message.Contains($"Ticket {ticket.Id} admitted", StringComparison.Ordinal));
        Assert.Null(failure);
    }

    [Fact]
    public async Task A_repeated_scan_id_stays_valid_when_the_screening_is_moved_later()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var tickets = await BuyAsync(host, screening.Id, "D2", "D3");
        var staff = (await factory.LoginAsync(Validator)).User.Id;
        await using var scope = factory.Services.CreateAsyncScope();
        var validation = ActivatorUtilities.CreateInstance<DoorValidation>(
            scope.ServiceProvider,
            new FakeTimeProvider(screening.StartsAt.AddMinutes(-45)),
            Options.Create(new ScreeningOptions { DoorOpensMinutesBefore = 45 }));
        var scan = Guid.NewGuid();
        Assert.Equal("Valid", (await validation.ValidateAsync(screening.Id, CodeOf(tickets[0].Id), staff, Ct, scan))!.Result);

        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.StartsAt, x => x.StartsAt.AddHours(2)).SetProperty(x => x.EndsAt, x => x.EndsAt.AddHours(2)),
            Ct));

        var again = await validation.ValidateAsync(screening.Id, CodeOf(tickets[0].Id), staff, Ct, scan);
        var another = await validation.ValidateAsync(screening.Id, CodeOf(tickets[1].Id), staff, Ct, Guid.NewGuid());
        Assert.Equal("Valid", again!.Result);
        Assert.Equal("not_open_yet", another!.Reason); // the door is closed again for everybody else
    }

    [Fact]
    public async Task A_repeated_scan_id_of_a_cancelled_screening_is_404()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "D4"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        var scan = Guid.NewGuid();
        Assert.Equal("Valid", (await ValidateAsync(door, screening.Id, CodeOf(ticket.Id), scan)).Result);

        // Set directly and restored, for the same reason as in Cancelled_or_unknown_screening_is_404.
        await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));
        try
        {
            var again = await PostAsync(door, screening.Id, CodeOf(ticket.Id), scan);
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        }
        finally
        {
            await factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screening.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Scheduled)));
        }
    }

    [Fact]
    public async Task An_all_zero_scan_id_is_400_and_admits_nobody()
    {
        using var host = NewHost();
        var screening = await NewScreeningAsync();
        var ticket = (await BuyAsync(host, screening.Id, "D5"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);

        var response = await PostAsync(door, screening.Id, CodeOf(ticket.Id), Guid.Empty);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!;
        Assert.Equal("ScanId", Assert.Single(problem.Errors).Key);
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(ticket.Id)).Status);
    }

    /// <summary>Aborts the request once the update that admits the ticket is committed.</summary>
    private sealed class HangUpAfterUpdate(CancellationTokenSource request) : DbCommandInterceptor
    {
        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE \"Tickets\"", StringComparison.Ordinal))
            {
                await request.CancelAsync();
            }

            return result;
        }
    }

    private sealed class CountingNotifier : IOccupancyNotifier
    {
        private int _count;

        public int Count => _count;

        public Task NotifyAsync(Guid screeningId, CancellationToken ct)
        {
            Interlocked.Increment(ref _count);
            return Task.CompletedTask;
        }
    }
}
