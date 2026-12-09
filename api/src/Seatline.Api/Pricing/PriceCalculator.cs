namespace Seatline.Api.Pricing;

/// <summary>One seat to price: where it is and the ticket type chosen for it.</summary>
public sealed record PricedSeatInput(Guid SeatId, string Row, int Number, Guid TicketTypeId, int DiscountPercent);

/// <summary>The terms of a coupon: a whole percentage for Percent, euros for Amount.</summary>
public sealed record CouponTerms(CouponKind Kind, decimal Value);

/// <summary>A priced seat: the price of its ticket type and what is paid after the coupon share.</summary>
public sealed record PricedSeat(Guid SeatId, string Row, int Number, Guid TicketTypeId, decimal ListPrice, decimal PaidPrice);

/// <summary>The result of a quote: <c>Total = Subtotal - Discount = Σ PaidPrice</c>.</summary>
public sealed record PriceBreakdown(IReadOnlyList<PricedSeat> Seats, decimal Subtotal, decimal Discount, decimal Total);

/// <summary>The one pricing function: ticket type prices, the coupon and its split over the seats.</summary>
public static class PriceCalculator
{
    public const decimal MinimumCharge = 0.50m;

    /// <summary>Screening price less the type percentage, rounded to cents away from zero, never below the minimum charge.</summary>
    public static decimal TypePrice(decimal screeningPrice, int discountPercent)
    {
        var price = Round(screeningPrice * (100 - discountPercent) / 100m);
        return Math.Max(price, MinimumCharge);
    }

    /// <summary>
    /// Prices the seats, applies the coupon to the subtotal (capped so the total stays at the minimum charge)
    /// and spreads the discount by list price. Seats come back in input order; the rounding remainder goes
    /// to the last seat by (row, number).
    /// </summary>
    public static PriceBreakdown Quote(decimal screeningPrice, IReadOnlyList<PricedSeatInput> seats, CouponTerms? coupon)
    {
        var list = seats.Select(s => TypePrice(screeningPrice, s.DiscountPercent)).ToArray();
        var subtotal = list.Sum();

        var discount = 0m;
        if (coupon is not null)
        {
            var raw = coupon.Kind == CouponKind.Percent ? Round(subtotal * coupon.Value / 100m) : coupon.Value;
            discount = Math.Max(0m, Math.Min(raw, subtotal - MinimumCharge));
        }

        var shares = Split(seats, list, subtotal, discount);

        var priced = seats
            .Select((s, i) => new PricedSeat(s.SeatId, s.Row, s.Number, s.TicketTypeId, list[i], list[i] - shares[i]))
            .ToList();
        return new PriceBreakdown(priced, subtotal, discount, subtotal - discount);
    }

    private static decimal[] Split(IReadOnlyList<PricedSeatInput> seats, decimal[] list, decimal subtotal, decimal discount)
    {
        var shares = new decimal[seats.Count];
        if (discount == 0m || seats.Count == 0)
        {
            return shares;
        }

        // Seat order: row (ordinal), then number. The last one takes the remainder.
        var order = Enumerable.Range(0, seats.Count)
            .OrderBy(i => seats[i].Row, StringComparer.Ordinal)
            .ThenBy(i => seats[i].Number)
            .ToArray();

        for (var i = 0; i < shares.Length; i++)
        {
            shares[i] = Round(discount * list[i] / subtotal);
        }

        var last = order[^1];
        shares[last] += discount - shares.Sum();

        // Rounding drift can push the last share outside 0..list. Move the excess onto the other seats,
        // walking back from the end of the seat order. The discount is at most subtotal - 0.50, so there is room.
        var excess = 0m;
        if (shares[last] > list[last])
        {
            excess = shares[last] - list[last];
            shares[last] = list[last];
        }
        else if (shares[last] < 0m)
        {
            excess = shares[last];
            shares[last] = 0m;
        }

        for (var k = order.Length - 2; k >= 0 && excess != 0m; k--)
        {
            var i = order[k];
            var target = Math.Clamp(shares[i] + excess, 0m, list[i]);
            excess -= target - shares[i];
            shares[i] = target;
        }

        return shares;
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
