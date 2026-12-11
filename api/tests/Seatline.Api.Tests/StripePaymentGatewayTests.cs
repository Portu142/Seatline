using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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

    [Fact]
    public void Refund_options_send_the_amount_in_cents()
    {
        var options = StripePaymentGateway.BuildRefundOptions("pi_1", 7.88m);

        Assert.Equal("pi_1", options.PaymentIntent);
        Assert.Equal(788, options.Amount);
    }

    [Fact]
    public async Task A_refund_retried_after_its_key_expired_creates_no_second_refund()
    {
        var refundId = Guid.NewGuid();
        var handler = new FakeStripe(existing: $$$"""
            {"id":"re_old","object":"refund","amount":788,"status":"succeeded","metadata":{"seatline_refund_id":"{{{refundId}}}"}}
            """);
        var gateway = NewGateway(handler);

        await gateway.RefundAsync("pi_1", 7.88m, Seatline.Api.Payments.Refund.KeyFor(refundId), TestContext.Current.CancellationToken);

        Assert.Empty(handler.Posts);
        Assert.Contains("payment_intent=pi_1", Assert.Single(handler.Lists));
    }

    [Fact]
    public async Task A_refund_without_an_earlier_one_is_created_with_its_record_id_amount_and_key()
    {
        var refundId = Guid.NewGuid();
        var handler = new FakeStripe(existing: $$$"""
            {"id":"re_other","object":"refund","amount":500,"status":"succeeded","metadata":{"seatline_refund_id":"{{{Guid.NewGuid()}}}"}},
            {"id":"re_failed","object":"refund","amount":788,"status":"failed","metadata":{"seatline_refund_id":"{{{refundId}}}"}}
            """);
        var gateway = NewGateway(handler);

        await gateway.RefundAsync("pi_1", 7.88m, Seatline.Api.Payments.Refund.KeyFor(refundId), TestContext.Current.CancellationToken);

        var post = Assert.Single(handler.Posts);
        var form = System.Web.HttpUtility.ParseQueryString(post.Body);
        Assert.Equal("pi_1", form["payment_intent"]);
        Assert.Equal("788", form["amount"]);
        Assert.Equal(refundId.ToString(), form["metadata[seatline_refund_id]"]);
        Assert.Equal($"refund-{refundId}", post.IdempotencyKey);
    }

    private static StripePaymentGateway NewGateway(FakeStripe handler) => new(
        new StripeClient(new StripeClientOptions
        {
            ApiKey = "sk_test_unit",
            HttpClient = new SystemNetHttpClient(new HttpClient(handler)),
        }),
        Options.Create(new WebOptions()),
        NullLogger<StripePaymentGateway>.Instance);

    /// <summary>Answers Stripe's refund list with canned refunds and records what is created.</summary>
    private sealed class FakeStripe(string existing) : HttpMessageHandler
    {
        public List<string> Lists { get; } = [];

        public List<(string Body, string? IdempotencyKey)> Posts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string json;
            if (request.Method == HttpMethod.Get)
            {
                Lists.Add(request.RequestUri!.Query);
                json = $$"""{"object":"list","data":[{{existing}}],"has_more":false,"url":"/v1/refunds"}""";
            }
            else
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                request.Headers.TryGetValues("Idempotency-Key", out var keys);
                Posts.Add((body, keys?.SingleOrDefault()));
                json = """{"id":"re_new","object":"refund","amount":788,"status":"succeeded"}""";
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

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
