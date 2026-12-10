using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class QuoteTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync(decimal price = 8.50m)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot(), price);
    }

    private static async Task<HoldDto> HoldOkAsync(HttpClient client, Guid screeningId, params string[] labels)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
    }

    private static Task<HttpResponseMessage> QuoteAsync(HttpClient client, Guid holdId, PricingRequest request) =>
        client.PostAsJsonAsync($"/api/holds/{holdId}/quote", request, Ct);

    private static async Task<QuoteDto> QuoteOkAsync(HttpClient client, Guid holdId, PricingRequest request)
    {
        var response = await QuoteAsync(client, holdId, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteDto>(Ct))!;
    }

    private async Task<Coupon> AddCouponAsync(bool active = true)
    {
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "Q" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
            Kind = CouponKind.Percent,
            Value = 10,
            MaxUses = 10,
            Active = active,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Coupons.Add(coupon);
            await db.SaveChangesAsync(Ct);
        });
        return coupon;
    }

    private static PricingRequest Request(string? code, params (string Seat, Guid Type)[] seats) =>
        new([.. seats.Select(s => new SeatTypeChoice(S(s.Seat), s.Type))], code);

    [Fact]
    public async Task Quote_prices_each_seat_by_its_type()
    {
        var screening = await NewScreeningAsync(8.50m);
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D3", "D4");

        var quote = await QuoteOkAsync(user.Client, hold.HoldId,
            Request(null, ("D3", DefaultTicketTypes.GeneralId), ("D4", DefaultTicketTypes.ReducedId)));

        Assert.Equal([8.50m, 6.38m], quote.Lines.Select(l => l.ListPrice));
        Assert.Equal([8.50m, 6.38m], quote.Lines.Select(l => l.PaidPrice));
        Assert.Equal(["D3", "D4"], quote.Lines.Select(l => l.Row + l.Number));
        Assert.Equal(["General", "Reduced"], quote.Lines.Select(l => l.TicketTypeName));
        Assert.Equal(14.88m, quote.Subtotal);
        Assert.Equal(0m, quote.Discount);
        Assert.Equal(14.88m, quote.Total);
        Assert.Null(quote.CouponCode);
        Assert.Null(quote.CouponRejection);
    }

    [Fact]
    public async Task Quote_names_types_in_the_request_language()
    {
        var screening = await NewScreeningAsync();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D3");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/holds/{hold.HoldId}/quote")
        {
            Content = JsonContent.Create(Request(null, ("D3", DefaultTicketTypes.ReducedId))),
        };
        request.Headers.AcceptLanguage.ParseAdd("es");

        var response = await user.Client.SendAsync(request, Ct);

        var quote = (await response.Content.ReadFromJsonAsync<QuoteDto>(Ct))!;
        Assert.Equal("Reducida", quote.Lines[0].TicketTypeName);
    }

    [Fact]
    public async Task Quote_without_seats_prices_every_held_seat_as_general()
    {
        var screening = await NewScreeningAsync(8.50m);
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D3", "D4", "D5");

        var empty = await QuoteOkAsync(user.Client, hold.HoldId, new PricingRequest([], null));
        var missing = await QuoteOkAsync(user.Client, hold.HoldId, new PricingRequest(null, "  "));
        var partial = await QuoteOkAsync(user.Client, hold.HoldId, Request(null, ("D4", DefaultTicketTypes.ReducedId)));

        Assert.Equal(25.50m, empty.Total);
        Assert.All(empty.Lines, l => Assert.Equal(DefaultTicketTypes.GeneralId, l.TicketTypeId));
        Assert.Equal(25.50m, missing.Total);
        Assert.Null(missing.CouponCode);
        Assert.Null(missing.CouponRejection);
        Assert.Equal([8.50m, 6.38m, 8.50m], partial.Lines.Select(l => l.ListPrice));
    }

    [Fact]
    public async Task Quote_applies_a_valid_coupon_and_reserves_no_use()
    {
        var screening = await NewScreeningAsync(8.50m);
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D3", "D4");
        var coupon = await AddCouponAsync();
        var before = await ActiveUsesAsync();

        var quote = await QuoteOkAsync(user.Client, hold.HoldId,
            Request(" " + coupon.Code.ToLowerInvariant() + " ", ("D3", DefaultTicketTypes.GeneralId), ("D4", DefaultTicketTypes.ReducedId)));

        Assert.Equal(coupon.Code, quote.CouponCode);
        Assert.Null(quote.CouponRejection);
        Assert.Equal(14.88m, quote.Subtotal);
        Assert.Equal(1.49m, quote.Discount);
        Assert.Equal(13.39m, quote.Total);
        Assert.Equal(quote.Total, quote.Lines.Sum(l => l.PaidPrice));
        Assert.Equal(before, await ActiveUsesAsync());
        Assert.Equal(0, await factory.WithDbAsync(db => db.Orders.CountAsync(o => o.HoldId == hold.HoldId, Ct)));
    }

    [Fact]
    public async Task Quote_reports_a_rejected_coupon_and_prices_without_it()
    {
        var screening = await NewScreeningAsync(8.50m);
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D3");
        var inactive = await AddCouponAsync(active: false);

        var unknown = await QuoteOkAsync(user.Client, hold.HoldId, Request("nope-zzz", ("D3", DefaultTicketTypes.GeneralId)));
        var off = await QuoteOkAsync(user.Client, hold.HoldId, Request(inactive.Code, ("D3", DefaultTicketTypes.GeneralId)));

        Assert.Equal(CouponRejections.Unknown, unknown.CouponRejection);
        Assert.Equal("NOPE-ZZZ", unknown.CouponCode);
        Assert.Equal(0m, unknown.Discount);
        Assert.Equal(8.50m, unknown.Total);
        Assert.Equal(CouponRejections.Inactive, off.CouponRejection);
        Assert.Equal(8.50m, off.Total);
    }

    [Fact]
    public async Task Quote_refuses_a_seat_that_is_not_in_the_hold()
    {
        var screening = await NewScreeningAsync();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D3");

        var other = await QuoteAsync(user.Client, hold.HoldId, Request(null, ("D9", DefaultTicketTypes.GeneralId)));
        var twice = await QuoteAsync(user.Client, hold.HoldId,
            Request(null, ("D3", DefaultTicketTypes.GeneralId), ("D3", DefaultTicketTypes.ReducedId)));

        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Equal("Seat not in hold.", (await other.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(Ct))!.Title);
        Assert.Equal(HttpStatusCode.BadRequest, twice.StatusCode);
    }

    [Fact]
    public async Task Quote_refuses_an_inactive_or_unknown_type()
    {
        var screening = await NewScreeningAsync();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D3");
        var inactive = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.TicketTypes.Add(new TicketType
            {
                Id = inactive, Name = "Old", NameEs = "Viejo", DiscountPercent = 30, Active = false, CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        });

        var off = await QuoteAsync(user.Client, hold.HoldId, Request(null, ("D3", inactive)));
        var unknown = await QuoteAsync(user.Client, hold.HoldId, Request(null, ("D3", Guid.NewGuid())));

        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Equal("Ticket type not available.", (await off.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(Ct))!.Title);
        Assert.Equal(HttpStatusCode.Conflict, unknown.StatusCode);
    }

    [Fact]
    public async Task Quote_of_someone_elses_or_a_missing_hold_is_not_found()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        var hold = await HoldOkAsync(users[0].Client, screening.Id, "D3");
        var body = new PricingRequest(null, null);

        Assert.Equal(HttpStatusCode.NotFound, (await QuoteAsync(users[1].Client, hold.HoldId, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await QuoteAsync(users[0].Client, Guid.NewGuid(), body)).StatusCode);
    }

    [Theory]
    [InlineData("quote")]
    [InlineData("checkout")]
    public async Task A_null_seat_choice_is_a_seat_not_in_the_hold(string endpoint)
    {
        var screening = await NewScreeningAsync();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D8");
        using var body = new StringContent(
            "{\"language\":\"en\",\"seats\":[null],\"couponCode\":null}", System.Text.Encoding.UTF8, "application/json");

        var response = await user.Client.PostAsync($"/api/holds/{hold.HoldId}/{endpoint}", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(Ct);
        Assert.Equal("Seat not in hold.", problem!.Title);
    }

    [Theory]
    [InlineData("quote")]
    [InlineData("checkout")]
    public async Task A_coupon_code_longer_than_64_characters_is_a_bad_request(string endpoint)
    {
        var screening = await NewScreeningAsync();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        var hold = await HoldOkAsync(user.Client, screening.Id, "D9");
        var code = new string('A', 65);

        var response = endpoint == "quote"
            ? await QuoteAsync(user.Client, hold.HoldId, new PricingRequest(null, code))
            : await user.Client.PostAsJsonAsync(
                $"/api/holds/{hold.HoldId}/checkout", new CheckoutRequest("en", null, code), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await QuoteAsync(user.Client, hold.HoldId, new PricingRequest(null, new string('A', 64)))).StatusCode);
    }

    [Fact]
    public async Task Checkout_is_rate_limited_per_user_like_the_quote()
    {
        // Every rejected coupon is a 409 that says why, so checkout must not allow unlimited guessing.
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("RateLimiting:HoldRequestsPerMinute", "3"));
        var screening = await NewScreeningAsync();
        var user = (await TestUsers.CreateCustomersAsync(factory, 1))[0];
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = user.Client.DefaultRequestHeaders.Authorization;
        var hold = await HoldOkAsync(client, screening.Id, "D7"); // 1 of 3

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            var response = await client.PostAsJsonAsync(
                $"/api/holds/{hold.HoldId}/checkout", new CheckoutRequest("en", null, $"GUESS{i}"), Ct);
            statuses.Add(response.StatusCode);
        }

        Assert.Equal([HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task Quote_needs_a_signed_in_user()
    {
        using var anonymous = factory.CreateClient();

        var response = await QuoteAsync(anonymous, Guid.NewGuid(), new PricingRequest(null, null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private Task<int> ActiveUsesAsync() => factory.WithDbAsync(db => new CouponRules(
        db, TimeProvider.System, Options.Create(new ScreeningOptions())).ActiveUses().CountAsync(Ct));
}
