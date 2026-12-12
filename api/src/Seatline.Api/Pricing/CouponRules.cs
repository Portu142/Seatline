using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;

namespace Seatline.Api.Pricing;

/// <summary>Why a coupon code is refused. These strings travel to the client: the web translates them.</summary>
public static class CouponRejections
{
    public const string Unknown = "unknown";
    public const string Expired = "expired";
    public const string Exhausted = "exhausted";
    public const string AlreadyUsed = "already_used";
    public const string Inactive = "inactive";
}

/// <summary>The outcome of checking a code: exactly one of the two is set.</summary>
public sealed record CouponCheck(Coupon? Coupon, string? Rejection);

/// <summary>Decides whether a customer may use a coupon code for a hold, and counts active uses.</summary>
public sealed class CouponRules(AppDbContext db, TimeProvider clock, IOptions<ScreeningOptions> options)
{
    private static readonly OrderStatus[] ActiveStatuses = [OrderStatus.Pending, OrderStatus.Paid, OrderStatus.Refunding];

    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    public static string Normalize(string code) => code.Trim().ToUpperInvariant();

    /// <summary>Orders holding a use of the coupon: Pending, Paid or Refunding.</summary>
    public IQueryable<Order> ActiveUses(Guid couponId) =>
        ActiveUses().Where(o => o.CouponId == couponId);

    /// <summary>Orders holding a use of any coupon.</summary>
    public IQueryable<Order> ActiveUses() => ActiveUsesIn(db.Orders);

    /// <summary>
    /// The one definition of an active use: the orders of <paramref name="orders"/> that hold a use of a coupon
    /// (Pending, Paid or Refunding). Static so code without a <see cref="CouponRules"/> (the demo seeder) shares it.
    /// </summary>
    public static IQueryable<Order> ActiveUsesIn(IQueryable<Order> orders) =>
        orders.Where(o => o.CouponId != null && ActiveStatuses.Contains(o.Status));

    /// <summary>
    /// Unknown, inactive, expired (the last day is inclusive, in the cinema time zone), already used by this customer
    /// on another hold, exhausted, in that order. Orders of <paramref name="holdId"/> count neither against the
    /// customer nor towards the limit: that order is reused or replaced by the checkout of the same hold, so retrying
    /// or re-pricing the hold is not a second use. A null <paramref name="customerId"/> (a counter sale, which has no
    /// customer) skips the "already used" rule; the global limit still applies.
    /// </summary>
    public async Task<CouponCheck> CheckAsync(string code, Guid? customerId, Guid holdId, CancellationToken ct)
    {
        var normalized = Normalize(code);
        var coupon = await db.Coupons.AsNoTracking().FirstOrDefaultAsync(c => c.Code == normalized, ct);
        if (coupon is null)
        {
            return new CouponCheck(null, CouponRejections.Unknown);
        }

        if (!coupon.Active)
        {
            return new CouponCheck(null, CouponRejections.Inactive);
        }

        if (coupon.ExpiresOn is { } last && last < CinemaDays.Today(clock.GetUtcNow(), _zone))
        {
            return new CouponCheck(null, CouponRejections.Expired);
        }

        var uses = ActiveUses(coupon.Id);
        if (customerId is { } customer && await uses.AnyAsync(o => o.UserId == customer && o.HoldId != holdId, ct))
        {
            return new CouponCheck(null, CouponRejections.AlreadyUsed);
        }

        if (await uses.CountAsync(o => o.HoldId != holdId, ct) >= coupon.MaxUses)
        {
            return new CouponCheck(null, CouponRejections.Exhausted);
        }

        return new CouponCheck(coupon, null);
    }
}
