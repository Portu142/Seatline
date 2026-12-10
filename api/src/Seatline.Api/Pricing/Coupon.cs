namespace Seatline.Api.Pricing;

public enum CouponKind
{
    Percent,
    Amount,
}

/// <summary>A discount code applied to the subtotal of an order.</summary>
public sealed class Coupon
{
    public Guid Id { get; set; }

    /// <summary>3 to 20 characters of A-Z, 0-9 and "-", stored upper case, unique.</summary>
    public string Code { get; set; } = "";

    public CouponKind Kind { get; set; }

    /// <summary>A whole percentage (1 to 90) for <see cref="CouponKind.Percent"/>, euros (0.50 to 50.00) for <see cref="CouponKind.Amount"/>.</summary>
    public decimal Value { get; set; }

    public int MaxUses { get; set; }

    /// <summary>Last day the coupon works, inclusive, in the cinema time zone. Null: no expiry.</summary>
    public DateOnly? ExpiresOn { get; set; }

    public bool Active { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }
}
