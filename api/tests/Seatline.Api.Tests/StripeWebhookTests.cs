using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>
/// The Stripe webhook with Stripe configured (test key, test webhook secret) and the gateway replaced by a recording
/// double: events are built and signed here, nothing goes to the network.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class StripeWebhookTests(SeatlineApiFactory factory)
{
    private const string WebhookSecret = "whsec_test";
    private const string WebhookPath = "/api/payments/stripe/webhook";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private (WebApplicationFactory<Program> Host, RecordingPaymentGateway Gateway) NewStripeHost()
    {
        var gateway = new RecordingPaymentGateway();
        var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Stripe:SecretKey", "sk_test_dummy");
            builder.UseSetting("Stripe:WebhookSecret", WebhookSecret);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(gateway);
            });
        });
        return (host, gateway);
    }

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    private static HttpClient ClientOf(WebApplicationFactory<Program> host, HttpClient signedIn)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    private static async Task<HoldDto> HoldOkAsync(HttpClient client, Guid screeningId, params string[] labels)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
    }

    private static async Task<Guid> CheckoutOkAsync(HttpClient client, Guid holdId)
    {
        var response = await client.PostAsync($"/api/holds/{holdId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
    }

    /// <summary>A customer's pending order on a fresh screening, created through the Stripe-configured host.</summary>
    private async Task<(Guid OrderId, Guid ScreeningId, HttpClient Client)> PendingOrderAsync(
        WebApplicationFactory<Program> host, params string[] labels)
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, labels);
        return (await CheckoutOkAsync(client, hold.HoldId), screening.Id, client);
    }

    private Task<Order> OrderAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));

    private Task ExpireHoldAsync(Guid holdId) =>
        factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.HoldId == holdId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));

    /// <summary>A Stripe event envelope around a Checkout Session, shaped like a real delivery.</summary>
    private static string SessionEvent(string type, Guid orderId, string paymentStatus, string? paymentIntent) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = $"evt_{Guid.NewGuid():N}",
            ["object"] = "event",
            ["api_version"] = "2020-08-27",
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["livemode"] = false,
            ["pending_webhooks"] = 1,
            ["type"] = type,
            ["data"] = new Dictionary<string, object?>
            {
                ["object"] = new Dictionary<string, object?>
                {
                    ["id"] = $"cs_test_{orderId:N}",
                    ["object"] = "checkout.session",
                    ["mode"] = "payment",
                    ["currency"] = "eur",
                    ["client_reference_id"] = orderId.ToString(),
                    ["metadata"] = new Dictionary<string, string> { ["orderId"] = orderId.ToString() },
                    ["payment_status"] = paymentStatus,
                    ["payment_intent"] = paymentIntent,
                    ["status"] = type == "checkout.session.expired" ? "expired" : "complete",
                },
            },
        });

    private static string Completed(Guid orderId) =>
        SessionEvent("checkout.session.completed", orderId, "paid", $"pi_test_{orderId:N}");

    private static async Task<HttpResponseMessage> DeliverAsync(
        WebApplicationFactory<Program> host, string payload, string secret = WebhookSecret)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookPath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(
            "Stripe-Signature", StripeSignature.Header(payload, secret, DateTimeOffset.UtcNow));
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Webhook_with_a_bad_signature_is_400()
    {
        var (host, _) = NewStripeHost();
        await using var _host = host;

        using var wrongSecret = await DeliverAsync(host, Completed(Guid.NewGuid()), "whsec_someone_else");
        Assert.Equal(HttpStatusCode.BadRequest, wrongSecret.StatusCode);

        using var client = host.CreateClient();
        using var unsigned = await client.PostAsync(
            WebhookPath, new StringContent(Completed(Guid.NewGuid()), Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unsigned.StatusCode);
    }

    [Fact]
    public async Task Completed_event_settles_the_order()
    {
        var (host, gateway) = NewStripeHost();
        await using var _host = host;
        var (orderId, _, client) = await PendingOrderAsync(host, "A1", "A2");
        using var _client = client;

        using var response = await DeliverAsync(host, Completed(orderId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Equal($"pi_test_{orderId:N}", order.ProviderPaymentId);
        Assert.Empty(gateway.Refunds);
    }

    [Fact]
    public async Task Completed_event_delivered_twice_settles_once()
    {
        var (host, gateway) = NewStripeHost();
        await using var _host = host;
        var (orderId, _, client) = await PendingOrderAsync(host, "B1");
        using var _client = client;
        var payload = Completed(orderId);

        using var first = await DeliverAsync(host, payload);
        var paid = await OrderAsync(orderId);
        using var second = await DeliverAsync(host, payload);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var again = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Paid, again.Status);
        Assert.Equal(paid.PaidAt, again.PaidAt);
        Assert.Empty(gateway.Refunds);
    }

    [Fact]
    public async Task Completed_event_that_is_not_paid_changes_nothing()
    {
        var (host, _) = NewStripeHost();
        await using var _host = host;
        var (orderId, _, client) = await PendingOrderAsync(host, "B5");
        using var _client = client;

        using var response = await DeliverAsync(
            host, SessionEvent("checkout.session.completed", orderId, "unpaid", null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(orderId)).Status);
    }

    [Fact]
    public async Task Expired_event_expires_the_order()
    {
        var (host, _) = NewStripeHost();
        await using var _host = host;
        var (orderId, _, client) = await PendingOrderAsync(host, "C1");
        using var _client = client;

        using var response = await DeliverAsync(
            host, SessionEvent("checkout.session.expired", orderId, "unpaid", null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.NotNull(order.ClosedAt);
    }

    [Fact]
    public async Task Completed_event_for_an_unknown_order_is_200_and_ignored()
    {
        var (host, gateway) = NewStripeHost();
        await using var _host = host;
        var unknown = Guid.NewGuid();

        using var response = await DeliverAsync(host, Completed(unknown));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(await factory.WithDbAsync(db => db.Orders.AnyAsync(o => o.Id == unknown, Ct)));
        Assert.Empty(gateway.Refunds);
    }

    [Fact]
    public async Task Completed_event_whose_refund_fails_is_503_and_a_redelivery_completes_it()
    {
        var (host, gateway) = NewStripeHost();
        await using var _host = host;
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var payer = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(payer, screening.Id, "D1");
        var orderId = await CheckoutOkAsync(payer, hold.HoldId);
        await ExpireHoldAsync(hold.HoldId);
        await HoldOkAsync(other, screening.Id, "D1");
        gateway.FailNextRefund = true;
        var payload = Completed(orderId);

        using var first = await DeliverAsync(host, payload);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(OrderStatus.Refunding, (await OrderAsync(orderId)).Status);

        using var redelivery = await DeliverAsync(host, payload);

        Assert.Equal(HttpStatusCode.OK, redelivery.StatusCode);
        var order = await OrderAsync(orderId);
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundReasons.SeatsTaken, order.RefundReason);
        Assert.Equal(2, gateway.Refunds.Count);
        var key = Assert.Single(await factory.RefundsOfAsync(orderId)).IdempotencyKey;
        Assert.All(gateway.Refunds, r => Assert.Equal(key, r.IdempotencyKey));
        Assert.All(gateway.Refunds, r => Assert.Equal($"pi_test_{orderId:N}", r.PaymentId));
    }

    [Fact]
    public async Task Unrelated_event_types_are_200()
    {
        var (host, _) = NewStripeHost();
        await using var _host = host;

        using var response = await DeliverAsync(
            host, SessionEvent("checkout.session.async_payment_failed", Guid.NewGuid(), "unpaid", null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Simulated_endpoints_do_not_exist_when_stripe_is_configured()
    {
        var (host, _) = NewStripeHost();
        await using var _host = host;
        var (orderId, _, client) = await PendingOrderAsync(host, "E1");
        using var _client = client;

        using var pay = await client.PostAsync($"/api/payments/simulated/{orderId}/pay", null, Ct);
        using var cancel = await client.PostAsync($"/api/payments/simulated/{orderId}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, pay.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(orderId)).Status);
    }

    [Fact]
    public async Task Webhook_does_not_exist_without_stripe()
    {
        using var response = await DeliverAsync(factory, Completed(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
