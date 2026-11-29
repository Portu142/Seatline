using System.Net;
using Seatline.Api.Payments;
using Stripe;

namespace Seatline.Api.Tests;

/// <summary>The network-free parts of the Stripe gateway: the session it asks for and how it reads Stripe errors.</summary>
public sealed class StripePaymentGatewayTests
{
    private static readonly Order AnOrder = new()
    {
        Id = Guid.Parse("11111111-2222-3333-4444-555555555555"),
        ScreeningId = Guid.Parse("66666666-7777-8888-9999-000000000000"),
        Amount = 25.50m,
        CreatedAt = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void Session_options_follow_the_checkout_contract()
    {
        var options = StripePaymentGateway.BuildSessionOptions(
            AnOrder, "Dune — 1 Jan 2030 20:00, 3 seats", "http://localhost:4173/");

        Assert.Equal("payment", options.Mode);
        Assert.Equal("eur", options.Currency);
        Assert.Equal(["card"], options.AllowedPaymentMethodTypes); // cards only (non-goal: async payment methods)
        Assert.Equal(AnOrder.Id.ToString(), options.ClientReferenceId);
        Assert.Equal(AnOrder.Id.ToString(), options.Metadata["orderId"]);
        // Order creation + 31 min: a minute above Stripe's 30-minute floor.
        Assert.Equal(new DateTime(2030, 1, 1, 12, 31, 0, DateTimeKind.Utc), options.ExpiresAt);
        Assert.Equal($"http://localhost:4173/orders/{AnOrder.Id}", options.SuccessUrl);
        Assert.Equal($"http://localhost:4173/screenings/{AnOrder.ScreeningId}", options.CancelUrl);
        var item = Assert.Single(options.LineItems);
        Assert.Equal(1, item.Quantity);
        Assert.Equal("eur", item.PriceData.Currency);
        Assert.Equal(2550, item.PriceData.UnitAmount);
        Assert.Equal("Dune — 1 Jan 2030 20:00, 3 seats", item.PriceData.ProductData.Name);
    }

    [Fact]
    public void Checkout_idempotency_key_is_derived_from_the_order() =>
        Assert.Equal($"checkout-{AnOrder.Id}", StripePaymentGateway.CheckoutKey(AnOrder.Id));

    [Theory]
    [InlineData("8.00", 800)]
    [InlineData("0.01", 1)]
    [InlineData("999999.99", 99999999)]
    public void Amounts_are_sent_in_cents(string amount, long cents) =>
        Assert.Equal(cents, StripePaymentGateway.ToCents(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("complete", ExpireOutcome.AlreadyCompleted)]
    [InlineData("expired", ExpireOutcome.Expired)]
    [InlineData("open", null)]
    [InlineData(null, null)]
    public void A_session_that_cannot_be_expired_is_classified_by_its_status(string? status, ExpireOutcome? outcome) =>
        Assert.Equal(outcome, StripePaymentGateway.OutcomeForClosedSession(status));

    [Fact]
    public void An_already_refunded_charge_counts_as_refunded()
    {
        var error = new StripeException(
            HttpStatusCode.BadRequest,
            new StripeError { Type = "invalid_request_error", Code = "charge_already_refunded" },
            "Charge ch_x has already been refunded.");

        Assert.True(StripePaymentGateway.IsAlreadyRefunded(error));
        Assert.False(StripePaymentGateway.IsConcurrentRequest(error));
    }

    [Fact]
    public void A_concurrent_idempotent_request_is_transient()
    {
        var error = new StripeException(
            HttpStatusCode.Conflict,
            new StripeError { Type = "idempotency_error" },
            "There is currently another in-progress request using this idempotent key.");

        Assert.True(StripePaymentGateway.IsConcurrentRequest(error));
        Assert.False(StripePaymentGateway.IsAlreadyRefunded(error));
    }

    [Fact]
    public void Other_stripe_errors_are_neither()
    {
        var error = new StripeException(
            HttpStatusCode.BadRequest,
            new StripeError { Type = "invalid_request_error", Code = "resource_missing" },
            "No such payment_intent.");

        Assert.False(StripePaymentGateway.IsAlreadyRefunded(error));
        Assert.False(StripePaymentGateway.IsConcurrentRequest(error));
    }
}
