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
        Assert.Equal([0.25m, 0.25m], quote.Seats.Select(s => s.PaidPrice));
    }

    [Fact]
    public void No_coupon_means_paid_equals_list()
    {
        var quote = PriceCalculator.Quote(8.50m, [Seat("A", 1), Seat("A", 2, 25)], null);

        Assert.Equal(0m, quote.Discount);
        Assert.Equal(quote.Subtotal, quote.Total);
        Assert.All(quote.Seats, s => Assert.Equal(s.ListPrice, s.PaidPrice));
    }

    [Theory]
    [InlineData("B1,A10,A9", "B1")]
    [InlineData("A10,A9,A2", "A10")]
    [InlineData("a1,B1,B2", "a1")]
    public void Remainder_lands_on_the_last_seat_by_ordinal_row_then_number(string input, string expectedLast)
    {
        // 1.00 each, Amount 1.00: shares round to 0.33 each (0.99), so a 0.01 remainder must go to the last seat.
        // Input order is shuffled on purpose; ordinal order puts "B" before "a", and A9 before A10.
        var seats = input.Split(',').Select(code => Seat(code[..1], int.Parse(code[1..]))).ToList();

        var quote = PriceCalculator.Quote(1.00m, seats, new CouponTerms(CouponKind.Amount, 1.00m));

        Assert.Equal(2.00m, quote.Total);
        Assert.Equal(input.Split(','), quote.Seats.Select(s => $"{s.Row}{s.Number}"));
        foreach (var seat in quote.Seats)
        {
            var code = $"{seat.Row}{seat.Number}";
            Assert.Equal(code == expectedLast ? 0.66m : 0.67m, seat.PaidPrice);
        }
    }

    [Fact]
    public void Rounding_drift_that_overshoots_the_last_seat_is_moved_to_earlier_seats()
    {
        // 4 seats at 0.50, Percent 1: discount 0.02. Each share rounds up to 0.01 (0.04 in all), so the last
        // seat would get -0.01. The overshoot moves back: A4 and A3 take nothing, A1 and A2 take 0.01.
        var seats = Enumerable.Range(1, 4).Select(n => Seat("A", n)).ToList();

        var quote = PriceCalculator.Quote(0.50m, seats, new CouponTerms(CouponKind.Percent, 1));

        Assert.Equal(0.02m, quote.Discount);
        Assert.Equal([0.49m, 0.49m, 0.50m, 0.50m], quote.Seats.Select(s => s.PaidPrice));
        Assert.Equal(1.98m, quote.Total);
    }

    [Fact]
    public void Many_cheap_seats_with_any_amount_coupon_keep_every_paid_price_in_range()
    {
        var seats = Enumerable.Range(1, 11).Select(n => Seat("A", n)).ToList();

        for (var cents = 50; cents <= 500; cents += 7)
        {
            var quote = PriceCalculator.Quote(0.50m, seats, new CouponTerms(CouponKind.Amount, cents / 100m));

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
