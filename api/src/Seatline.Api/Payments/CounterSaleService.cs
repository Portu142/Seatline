using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Pricing;

namespace Seatline.Api.Payments;

/// <summary>
/// Sells a staff member's held seats at the counter, paid in cash or by card outside any gateway. The hold is the staff
/// member's own (made through the public hold endpoint); the order has no customer.
/// </summary>
/// <remarks>
/// Two steps, with the same locks as an online purchase: the Pending counter order is opened under the owner and coupon
/// locks like a checkout (<see cref="CheckoutService.OpenCounterOrderAsync"/>), then decided like a Paid event under the
/// order row and hold-payment locks (<see cref="PaymentEventHandler.DecideCounterPaidAsync"/>). Selling is allowed while
/// the screening is Scheduled and has not started; there is no other cutoff.
/// </remarks>
public sealed partial class CounterSaleService(
    AppDbContext db, CheckoutService checkout, PaymentEventHandler payments, TimeProvider clock)
{
    /// <summary>The longest address an order stores (<see cref="Order.CustomerEmail"/>).</summary>
    public const int MaxEmailLength = 256;

    /// <summary>The same rule as the till form (web/src/lib/counter.ts): no spaces, one @, a dot in the domain.</summary>
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$")]
    private static partial Regex EmailFormat();

    /// <summary>
    /// Validates the payment method and the optional email (trimmed; blank means none), prices the hold of
    /// <paramref name="staffId"/> with the coupon's per-customer rule skipped, opens the Pending counter order and
    /// decides it. Refusals before the order is opened create nothing; a sale lost at the decision (the seats were taken
    /// or the screening closed meanwhile) leaves an Expired order with no tickets and no refund record.
    /// </summary>
    public async Task<CounterSaleResult> SellAsync(Guid staffId, CounterSaleRequest request, CancellationToken ct)
    {
        if (!PaymentMethods.IsValid(request.PaymentMethod))
        {
            return new CounterSaleResult.Invalid("paymentMethod");
        }

        var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (email is not null && (email.Length > MaxEmailLength || !EmailFormat().IsMatch(email)))
        {
            return new CounterSaleResult.Invalid("email");
        }

        var opening = await checkout.OpenCounterOrderAsync(
            request.HoldId,
            staffId,
            new PricingRequest(request.Seats, request.CouponCode),
            new CounterOrderDetails(request.PaymentMethod, email, OrderLanguages.Normalize(request.Language)),
            ct);
        if (opening.OrderId is not { } orderId)
        {
            return Refusal(opening.Pricing);
        }

        if (!await payments.DecideCounterPaidAsync(orderId, ct))
        {
            return await LostSaleAsync(orderId, ct);
        }

        var order = await db.Orders.AsNoTracking()
            .Include(o => o.Seats)
            .SingleAsync(o => o.Id == orderId, ct);
        return new CounterSaleResult.Sold(order);
    }

    /// <summary>
    /// Prices the staff member's hold exactly as <see cref="SellAsync"/> would charge it (coupon per-customer rule
    /// skipped). Creates nothing and reserves no coupon use.
    /// </summary>
    public Task<PricingResult> QuoteAsync(Guid staffId, CounterQuoteRequest request, CancellationToken ct) =>
        checkout.PriceAsync(
            request.HoldId, staffId, couponCustomerId: null, new PricingRequest(request.Seats, request.CouponCode), ct);

    private static CounterSaleResult Refusal(PricingResult pricing) => pricing switch
    {
        PricingResult.Priced { CouponRejection: { } reason } => new CounterSaleResult.CouponRejected(reason),
        PricingResult.NotFound => new CounterSaleResult.NotFound(),
        PricingResult.Closed closed => new CounterSaleResult.Closed(closed.Code),
        PricingResult.SeatNotInHold => new CounterSaleResult.Invalid("seats"),
        PricingResult.TypeUnavailable => new CounterSaleResult.Invalid("ticketType"),
        _ => throw new InvalidOperationException($"Unexpected pricing refusal {pricing.GetType().Name}."),
    };

    /// <summary>Why a decided counter order is not Paid: the screening closed meanwhile, or else its seats were taken.</summary>
    private async Task<CounterSaleResult> LostSaleAsync(Guid orderId, CancellationToken ct)
    {
        var screening = await db.Screenings.AsNoTracking()
            .Where(s => db.Orders.Any(o => o.Id == orderId && o.ScreeningId == s.Id))
            .Select(s => new { s.Status, s.StartsAt })
            .SingleAsync(ct);
        return screening.Status != ScreeningStatus.Scheduled
            ? new CounterSaleResult.Closed(CancelRefusals.ScreeningCancelled)
            : screening.StartsAt <= clock.GetUtcNow()
                ? new CounterSaleResult.Closed(CancelRefusals.ScreeningStarted)
                : new CounterSaleResult.SeatsTaken();
    }
}
