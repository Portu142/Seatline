using Seatline.Api.Pricing;

namespace Seatline.Api.Tests;

public sealed class PriceCalculatorTests
{
    private static PricedSeatInput Seat(string row, int number, int discountPercent = 0) =>
        new(Guid.NewGuid(), row, number, Guid.NewGuid(), discountPercent);

    [Fact]
    public void Reduced_price_rounds_half_away_from_zero()
    {
        Assert.Equal(6.38m, PriceCalculator.TypePrice(8.50m, 25));
        Assert.Equal(4.50m, PriceCalculator.TypePrice(6.00m, 25));
    }

    [Fact]
    public void Type_price_never_goes_below_the_minimum_charge()
    {
        Assert.Equal(0.50m, PriceCalculator.TypePrice(0.50m, 90));
    }

    [Fact]
    public void Percent_coupon_is_split_by_list_price()
    {
        var g9 = Seat("G", 9, 25);
        var g8 = Seat("G", 8);

        // Input order is G9 then G8: the result keeps it, the remainder goes to G9 (last in seat order).
        var quote = PriceCalculator.Quote(8.50m, [g9, g8], new CouponTerms(CouponKind.Percent, 10));

        Assert.Equal(14.88m, quote.Subtotal);
        Assert.Equal(1.49m, quote.Discount);
        Assert.Equal(13.39m, quote.Total);
        Assert.Equal([g9.SeatId, g8.SeatId], quote.Seats.Select(s => s.SeatId));
        Assert.Equal(13.39m, quote.Seats.Sum(s => s.PaidPrice));
        Assert.Equal(7.65m, quote.Seats[1].PaidPrice);
        Assert.Equal(5.74m, quote.Seats[0].PaidPrice);
        Assert.Equal(6.38m, quote.Seats[0].ListPrice);
    }

    [Fact]
    public void Amount_coupon_larger_than_the_subtotal_is_capped()
    {
        var quote = PriceCalculator.Quote(8.50m, [Seat("A", 1)], new CouponTerms(CouponKind.Amount, 50m));

        Assert.Equal(0.50m, quote.Total);
        Assert.Equal(8.00m, quote.Discount);
        Assert.Equal(0.50m, quote.Seats[0].PaidPrice);
    }

    [Fact]
    public void Coupon_is_capped_at_the_minimum_charge()
    {
        var quote = PriceCalculator.Quote(0.50m, [Seat("A", 1), Seat("A", 2)], new CouponTerms(CouponKind.Percent, 90));

        Assert.Equal(1.00m, quote.Subtotal);
        Assert.Equal(0.50m, quote.Total);
        Assert.Equal(0.50m, quote.Discount);
        Assert.Equal(0.50m, quote.Seats.Sum(s => s.PaidPrice));
    }

    [Fact]
    public void No_coupon_means_paid_equals_list()
    {
        var quote = PriceCalculator.Quote(8.50m, [Seat("A", 1), Seat("A", 2, 25)], null);

        Assert.Equal(0m, quote.Discount);
        Assert.Equal(quote.Subtotal, quote.Total);
        Assert.All(quote.Seats, s => Assert.Equal(s.ListPrice, s.PaidPrice));
    }

    [Fact]
    public void Rounding_drift_never_makes_a_seat_negative_and_the_split_stays_exact()
    {
        // Ten cheap seats followed by one in the last position: shares of the first ten round up and
        // would leave the last seat with a negative remainder without the correction.
        var seats = Enumerable.Range(1, 10).Select(n => Seat("A", n)).Append(Seat("B", 1)).ToList();

        foreach (var amount in new[] { 0.50m, 1m, 2.75m, 5.00m, 5.50m })
        {
            var quote = PriceCalculator.Quote(0.50m, seats, new CouponTerms(CouponKind.Amount, amount));

            Assert.All(quote.Seats, s => Assert.InRange(s.PaidPrice, 0m, s.ListPrice));
            Assert.Equal(quote.Total, quote.Seats.Sum(s => s.PaidPrice));
            Assert.Equal(quote.Subtotal - quote.Discount, quote.Total);
            Assert.True(quote.Total >= PriceCalculator.MinimumCharge);
        }
    }

    [Theory]
    [InlineData(3, 7.35, 5)]
    [InlineData(5, 9.99, 33)]
    [InlineData(7, 6.01, 90)]
    public void Split_is_exact_for_mixed_seats(int seatCount, decimal screeningPrice, int percent)
    {
        var seats = Enumerable.Range(1, seatCount).Select(n => Seat("C", n, n % 2 == 0 ? 25 : 0)).ToList();

        var quote = PriceCalculator.Quote(screeningPrice, seats, new CouponTerms(CouponKind.Percent, percent));

        Assert.Equal(quote.Subtotal - quote.Discount, quote.Total);
        Assert.Equal(quote.Total, quote.Seats.Sum(s => s.PaidPrice));
        Assert.All(quote.Seats, s => Assert.InRange(s.PaidPrice, 0m, s.ListPrice));
    }
}
