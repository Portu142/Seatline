using System.Net;
using System.Net.Http.Json;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class CouponAdminTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewCode() => "T" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private static CouponRequest Valid(string? code = null) => new(code ?? NewCode(), "Percent", 15, 10, null);

    private async Task<AdminCouponDto> CreateAsync(HttpClient admin, CouponRequest request)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/coupons", request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdminCouponDto>(Ct))!;
    }

    private async Task AddOrderAsync(Guid couponId, Guid userId, OrderStatus status)
    {
        var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(new Order
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                ScreeningId = screening.Id,
                HoldId = Guid.NewGuid(),
                CouponId = couponId,
                Amount = 8.50m,
                Status = status,
                Provider = PaymentProviders.Simulated,
                CreatedAt = DateTimeOffset.UtcNow,
                Seats = [new OrderSeat
                {
                    SeatId = HallLayout.SeatId("A", 1),
                    Row = "A",
                    Number = 1,
                    TicketTypeId = DefaultTicketTypes.GeneralId,
                    ListPrice = 8.50m,
                    PaidPrice = 8.50m,
                }],
            });
            await db.SaveChangesAsync(Ct);
        });
    }

    [Fact]
    public async Task Admin_creates_a_coupon_with_an_upper_case_code()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var code = NewCode();

        var coupon = await CreateAsync(admin, Valid("  " + code.ToLowerInvariant() + " "));

        Assert.Equal(code, coupon.Code);
        Assert.Equal("Percent", coupon.Kind);
        Assert.Equal(15, coupon.Value);
        Assert.Equal(0, coupon.Uses);
        Assert.True(coupon.Active);
        var all = (await admin.GetFromJsonAsync<AdminCouponDto[]>("/api/admin/coupons", Ct))!;
        Assert.Contains(all, c => c.Id == coupon.Id);
    }

    [Fact]
    public async Task Estreno10_example_is_stored_upper_case()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var response = await admin.PostAsJsonAsync("/api/admin/coupons", new CouponRequest("estreno10", "Percent", 10, 5, null), Ct);

        // The demo seeder may already own ESTRENO10; either way the lower-case spelling must not create a second one.
        Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            Assert.Equal("ESTRENO10", (await response.Content.ReadFromJsonAsync<AdminCouponDto>(Ct))!.Code);
        }
    }

    [Fact]
    public async Task Duplicate_code_is_a_conflict_whatever_the_case()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var first = await CreateAsync(admin, Valid());

        var again = await admin.PostAsJsonAsync("/api/admin/coupons", Valid(first.Code.ToLowerInvariant()), Ct);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("Coupon code already exists.", await again.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Renaming_onto_another_code_is_a_conflict()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var one = await CreateAsync(admin, Valid());
        var two = await CreateAsync(admin, Valid());

        var response = await admin.PutAsJsonAsync($"/api/admin/coupons/{two.Id}", Valid(one.Code), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    public static TheoryData<string, string, string, decimal, int> InvalidCoupons => new()
    {
        { "short code", "AB", "Percent", 10, 5 },
        { "long code", new string('A', 21), "Percent", 10, 5 },
        { "bad characters", "ABC_123", "Percent", 10, 5 },
        { "inner space", "AB CD", "Percent", 10, 5 },
        { "empty code", "", "Percent", 10, 5 },
        { "unknown kind", "VALID1", "Fixed", 10, 5 },
        { "numeric kind", "VALID1", "0", 10, 5 },
        { "kind list", "VALID1", "Percent,Amount", 10, 5 },
        { "percent fraction", "VALID1", "Percent", 12.5m, 5 },
        { "percent zero", "VALID1", "Percent", 0, 5 },
        { "percent over 90", "VALID1", "Percent", 91, 5 },
        { "amount under 0.50", "VALID1", "Amount", 0.49m, 5 },
        { "amount over 50", "VALID1", "Amount", 50.01m, 5 },
        { "amount three decimals", "VALID1", "Amount", 1.005m, 5 },
        { "max uses zero", "VALID1", "Percent", 10, 0 },
        { "max uses too many", "VALID1", "Percent", 10, 100001 },
    };

    [Theory]
    [MemberData(nameof(InvalidCoupons))]
    public async Task Invalid_coupons_are_rejected(string scenario, string code, string kind, decimal value, int maxUses)
    {
        Assert.NotEmpty(scenario);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var response = await admin.PostAsJsonAsync("/api/admin/coupons", new CouponRequest(code, kind, value, maxUses, null), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("Percent", 1, "Percent")]
    [InlineData("percent", 90, "Percent")]
    [InlineData("Amount", 0.50, "Amount")]
    [InlineData("AMOUNT", 50.00, "Amount")]
    public async Task Boundary_values_are_accepted(string kind, double value, string expectedKind)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var coupon = await CreateAsync(admin, new CouponRequest(NewCode(), kind, (decimal)value, 100_000, null));

        Assert.Equal(expectedKind, coupon.Kind);
    }

    [Fact]
    public async Task Uses_count_pending_paid_and_refunding_orders_only()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var coupon = await CreateAsync(admin, Valid());
        var users = await TestUsers.CreateCustomersAsync(factory, 1);

        foreach (var status in new[]
            { OrderStatus.Pending, OrderStatus.Paid, OrderStatus.Refunding, OrderStatus.Expired, OrderStatus.Refunded })
        {
            await AddOrderAsync(coupon.Id, users[0].UserId, status);
        }

        var all = (await admin.GetFromJsonAsync<AdminCouponDto[]>("/api/admin/coupons", Ct))!;
        Assert.Equal(3, all.Single(c => c.Id == coupon.Id).Uses);
    }

    [Fact]
    public async Task Terms_lock_after_a_use_but_limits_stay_editable()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var coupon = await CreateAsync(admin, Valid());
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        await AddOrderAsync(coupon.Id, users[0].UserId, OrderStatus.Paid);
        var url = $"/api/admin/coupons/{coupon.Id}";

        var code = await admin.PutAsJsonAsync(url, Valid(NewCode()), Ct);
        var kind = await admin.PutAsJsonAsync(url, new CouponRequest(coupon.Code, "Amount", 15, 10, null), Ct);
        var value = await admin.PutAsJsonAsync(url, new CouponRequest(coupon.Code, "Percent", 20, 10, null), Ct);
        var expiry = new DateOnly(2031, 5, 1);
        var limits = await admin.PutAsJsonAsync(
            url, new CouponRequest(coupon.Code.ToLowerInvariant(), "percent", 15, 77, expiry), Ct);

        Assert.Equal(HttpStatusCode.Conflict, code.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, kind.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, value.StatusCode);
        Assert.Contains("Coupon terms are locked.", await value.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, limits.StatusCode);
        var after = (await limits.Content.ReadFromJsonAsync<AdminCouponDto>(Ct))!;
        Assert.Equal(77, after.MaxUses);
        Assert.Equal(expiry, after.ExpiresOn);
        Assert.Equal(1, after.Uses);
    }

    [Fact]
    public async Task Unused_coupon_terms_can_change()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var coupon = await CreateAsync(admin, Valid());

        var response = await admin.PutAsJsonAsync(
            $"/api/admin/coupons/{coupon.Id}", new CouponRequest(NewCode(), "Amount", 5, 3, null), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = (await response.Content.ReadFromJsonAsync<AdminCouponDto>(Ct))!;
        Assert.Equal("Amount", after.Kind);
        Assert.Equal(5, after.Value);
    }

    [Fact]
    public async Task Coupon_can_be_deactivated_and_activated()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var coupon = await CreateAsync(admin, Valid());

        var off = await admin.PostAsync($"/api/admin/coupons/{coupon.Id}/deactivate", null, Ct);
        Assert.False((await off.Content.ReadFromJsonAsync<AdminCouponDto>(Ct))!.Active);
        var on = await admin.PostAsync($"/api/admin/coupons/{coupon.Id}/activate", null, Ct);
        Assert.True((await on.Content.ReadFromJsonAsync<AdminCouponDto>(Ct))!.Active);
    }

    [Fact]
    public async Task Unknown_coupon_is_not_found()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var id = Guid.NewGuid();

        var put = await admin.PutAsJsonAsync($"/api/admin/coupons/{id}", Valid(), Ct);

        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Contains("Coupon not found.", await put.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/coupons/{id}/deactivate", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/coupons/{id}/activate", null, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task Only_admins_manage_coupons(string? email, HttpStatusCode expected)
    {
        using var client = email is null ? factory.CreateClient() : await factory.CreateClientAsAsync(email);

        Assert.Equal(expected, (await client.GetAsync("/api/admin/coupons", Ct)).StatusCode);
        Assert.Equal(expected, (await client.PostAsJsonAsync("/api/admin/coupons", Valid(), Ct)).StatusCode);
        Assert.Equal(expected, (await client.PostAsync($"/api/admin/coupons/{Guid.NewGuid()}/deactivate", null, Ct)).StatusCode);
    }
}
