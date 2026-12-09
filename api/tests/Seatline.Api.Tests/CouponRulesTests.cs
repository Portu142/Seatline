using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class CouponRulesTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = new(2030, 7, 10, 10, 0, 0, TimeSpan.Zero);

    private static string NewCode() => "R" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private async Task<Coupon> AddCouponAsync(
        int maxUses = 10, DateOnly? expiresOn = null, bool active = true, string? code = null)
    {
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = code ?? NewCode(),
            Kind = CouponKind.Percent,
            Value = 10,
            MaxUses = maxUses,
            ExpiresOn = expiresOn,
            Active = active,
            CreatedAt = Now,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Coupons.Add(coupon);
            await db.SaveChangesAsync(Ct);
        });
        return coupon;
    }

    private async Task<Guid> ScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return (await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot())).Id;
    }

    private async Task UseAsync(Coupon coupon, Guid userId, Guid holdId, OrderStatus status)
    {
        var screeningId = await ScreeningAsync();
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(new Order
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                ScreeningId = screeningId,
                HoldId = holdId,
                CouponId = coupon.Id,
                Amount = 8.50m,
                Status = status,
                Provider = PaymentProviders.Simulated,
                CreatedAt = Now,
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

    private Task<CouponCheck> CheckAsync(string code, Guid userId, Guid holdId, DateTimeOffset? now = null) =>
        factory.WithDbAsync(db => new CouponRules(
            db, new FakeTimeProvider(now ?? Now), Options.Create(new ScreeningOptions())).CheckAsync(code, userId, holdId, Ct));

    private async Task<Guid> NewUserAsync() => (await TestUsers.CreateCustomersAsync(factory, 1))[0].UserId;

    [Fact]
    public async Task Valid_coupon_is_returned_whatever_the_case_or_spaces()
    {
        var coupon = await AddCouponAsync();

        var check = await CheckAsync("  " + coupon.Code.ToLowerInvariant() + " ", await NewUserAsync(), Guid.NewGuid());

        Assert.Null(check.Rejection);
        Assert.Equal(coupon.Id, check.Coupon!.Id);
    }

    [Fact]
    public async Task Unknown_code_is_rejected()
    {
        var check = await CheckAsync("NOPE-" + Guid.NewGuid().ToString("N")[..8], await NewUserAsync(), Guid.NewGuid());

        Assert.Equal(CouponRejections.Unknown, check.Rejection);
        Assert.Null(check.Coupon);
    }

    [Fact]
    public async Task Inactive_coupon_is_rejected()
    {
        var coupon = await AddCouponAsync(active: false);

        Assert.Equal(CouponRejections.Inactive, (await CheckAsync(coupon.Code, await NewUserAsync(), Guid.NewGuid())).Rejection);
    }

    [Fact]
    public async Task Expiry_date_is_inclusive_in_the_cinema_time_zone()
    {
        var coupon = await AddCouponAsync(expiresOn: new DateOnly(2030, 7, 10));
        var user = await NewUserAsync();

        // 23:59 in Madrid (UTC+2 in July) is 21:59 UTC; Madrid midnight is 22:00 UTC.
        var lastMinute = await CheckAsync(coupon.Code, user, Guid.NewGuid(), new DateTimeOffset(2030, 7, 10, 21, 59, 0, TimeSpan.Zero));
        var midnight = await CheckAsync(coupon.Code, user, Guid.NewGuid(), new DateTimeOffset(2030, 7, 10, 22, 0, 0, TimeSpan.Zero));

        Assert.Null(lastMinute.Rejection);
        Assert.Equal(CouponRejections.Expired, midnight.Rejection);
    }

    [Fact]
    public async Task Coupon_without_expiry_never_expires()
    {
        var coupon = await AddCouponAsync();

        var check = await CheckAsync(coupon.Code, await NewUserAsync(), Guid.NewGuid(), new DateTimeOffset(2090, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Null(check.Rejection);
    }

    [Theory]
    [InlineData(OrderStatus.Pending, true)]
    [InlineData(OrderStatus.Paid, true)]
    [InlineData(OrderStatus.Refunding, true)]
    [InlineData(OrderStatus.Expired, false)]
    [InlineData(OrderStatus.Refunded, false)]
    public async Task One_use_per_account_counts_active_orders_only(OrderStatus status, bool blocks)
    {
        var coupon = await AddCouponAsync();
        var user = await NewUserAsync();
        await UseAsync(coupon, user, Guid.NewGuid(), status);

        var check = await CheckAsync(coupon.Code, user, Guid.NewGuid());

        Assert.Equal(blocks ? CouponRejections.AlreadyUsed : null, check.Rejection);
    }

    [Fact]
    public async Task Same_hold_does_not_count_as_already_used()
    {
        var coupon = await AddCouponAsync();
        var user = await NewUserAsync();
        var hold = Guid.NewGuid();
        await UseAsync(coupon, user, hold, OrderStatus.Pending);

        var sameHold = await CheckAsync(coupon.Code, user, hold);
        var otherHold = await CheckAsync(coupon.Code, user, Guid.NewGuid());

        Assert.Null(sameHold.Rejection);
        Assert.Equal(CouponRejections.AlreadyUsed, otherHold.Rejection);
    }

    [Fact]
    public async Task Own_pending_order_on_this_hold_does_not_exhaust_the_coupon_for_its_owner()
    {
        var coupon = await AddCouponAsync(maxUses: 1);
        var owner = await NewUserAsync();
        var hold = Guid.NewGuid();
        await UseAsync(coupon, owner, hold, OrderStatus.Pending);

        var sameHold = await CheckAsync(coupon.Code, owner, hold);
        var someoneElse = await CheckAsync(coupon.Code, await NewUserAsync(), Guid.NewGuid());

        Assert.Null(sameHold.Rejection);
        Assert.Equal(coupon.Id, sameHold.Coupon!.Id);
        Assert.Equal(CouponRejections.Exhausted, someoneElse.Rejection);
    }

    [Fact]
    public async Task Another_users_use_does_not_block_this_user()
    {
        var coupon = await AddCouponAsync();
        await UseAsync(coupon, await NewUserAsync(), Guid.NewGuid(), OrderStatus.Paid);

        Assert.Null((await CheckAsync(coupon.Code, await NewUserAsync(), Guid.NewGuid())).Rejection);
    }

    [Fact]
    public async Task Coupon_is_exhausted_when_active_uses_reach_the_limit()
    {
        var coupon = await AddCouponAsync(maxUses: 2);
        await UseAsync(coupon, await NewUserAsync(), Guid.NewGuid(), OrderStatus.Paid);
        await UseAsync(coupon, await NewUserAsync(), Guid.NewGuid(), OrderStatus.Expired); // does not count
        var third = await NewUserAsync();

        Assert.Null((await CheckAsync(coupon.Code, third, Guid.NewGuid())).Rejection);

        await UseAsync(coupon, await NewUserAsync(), Guid.NewGuid(), OrderStatus.Pending);

        Assert.Equal(CouponRejections.Exhausted, (await CheckAsync(coupon.Code, third, Guid.NewGuid())).Rejection);
    }

    [Fact]
    public async Task Lowering_the_limit_to_the_current_uses_exhausts_the_coupon()
    {
        var coupon = await AddCouponAsync(maxUses: 5);
        await UseAsync(coupon, await NewUserAsync(), Guid.NewGuid(), OrderStatus.Paid);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var put = await admin.PutAsJsonAsync($"/api/admin/coupons/{coupon.Id}", new CouponRequest(coupon.Code, "Percent", 10, 1, null), Ct);

        Assert.Equal(System.Net.HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(CouponRejections.Exhausted, (await CheckAsync(coupon.Code, await NewUserAsync(), Guid.NewGuid())).Rejection);
    }

    [Fact]
    public async Task Rejections_are_checked_in_the_documented_order()
    {
        var past = new DateOnly(2030, 7, 9);
        var user = await NewUserAsync();

        // inactive beats expired
        var inactiveAndExpired = await AddCouponAsync(expiresOn: past, active: false);
        Assert.Equal(CouponRejections.Inactive, (await CheckAsync(inactiveAndExpired.Code, user, Guid.NewGuid())).Rejection);

        // expired beats already_used
        var expiredAndUsed = await AddCouponAsync(maxUses: 1, expiresOn: past);
        await UseAsync(expiredAndUsed, user, Guid.NewGuid(), OrderStatus.Paid);
        Assert.Equal(CouponRejections.Expired, (await CheckAsync(expiredAndUsed.Code, user, Guid.NewGuid())).Rejection);

        // already_used beats exhausted
        var usedAndExhausted = await AddCouponAsync(maxUses: 1);
        await UseAsync(usedAndExhausted, user, Guid.NewGuid(), OrderStatus.Paid);
        Assert.Equal(CouponRejections.AlreadyUsed, (await CheckAsync(usedAndExhausted.Code, user, Guid.NewGuid())).Rejection);
    }

    [Fact]
    public async Task Active_uses_query_matches_the_active_statuses()
    {
        var coupon = await AddCouponAsync();
        var user = await NewUserAsync();
        foreach (var status in Enum.GetValues<OrderStatus>())
        {
            await UseAsync(coupon, user, Guid.NewGuid(), status);
        }

        var count = await factory.WithDbAsync(db => new CouponRules(
            db, TimeProvider.System, Options.Create(new ScreeningOptions())).ActiveUses(coupon.Id).CountAsync(Ct));

        Assert.Equal(3, count);
    }

    [Fact]
    public void Normalize_trims_and_upper_cases()
    {
        Assert.Equal("ESTRENO-10", CouponRules.Normalize("  estreno-10\t"));
    }
}
