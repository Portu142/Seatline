using System.Net;
using Microsoft.Extensions.Options;
using Stripe;
using Stripe.Checkout;

namespace Seatline.Api.Payments;

/// <summary>
/// Stripe Checkout in test mode (the options validator only accepts <c>sk_test_</c> keys). The request building and
/// error classification are static so they can be tested without the network.
/// </summary>
public sealed class StripePaymentGateway(
    IStripeClient client,
    IOptions<WebOptions> web,
    ILogger<StripePaymentGateway> logger) : IPaymentGateway
{
    /// <summary>
    /// How long after the order's creation its Checkout Session expires. Stripe's minimum is 30 minutes after the
    /// session is created; the extra minute absorbs clock drift and the time between creating the order and the call.
    /// Derived from the order rather than "now", so a retry under the same idempotency key sends identical parameters.
    /// </summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(31);

    public const string Currency = "eur";

    public string Provider => PaymentProviders.Stripe;

    public static string CheckoutKey(Guid orderId) => $"checkout-{orderId}";

    public async Task<PaymentPage> CreatePaymentPageAsync(Order order, string description, CancellationToken ct)
    {
        var options = BuildSessionOptions(order, description, web.Value.BaseUrl);
        var session = await new SessionService(client).CreateAsync(
            options, new RequestOptions { IdempotencyKey = CheckoutKey(order.Id) }, ct);
        return new PaymentPage(session.Id, session.Url);
    }

    public async Task<ExpireOutcome> ExpireAsync(string sessionId, CancellationToken ct)
    {
        var sessions = new SessionService(client);
        try
        {
            await sessions.ExpireAsync(sessionId, cancellationToken: ct);
            return ExpireOutcome.Expired;
        }
        catch (StripeException e) when (e.HttpStatusCode == HttpStatusCode.BadRequest)
        {
            // Only open sessions can be expired. Rather than match Stripe's error text, ask for the session's status.
            var session = await sessions.GetAsync(sessionId, cancellationToken: ct);
            var outcome = OutcomeForClosedSession(session.Status);
            if (outcome is null)
            {
                throw;
            }

            logger.LogInformation(
                "Stripe session {SessionId} could not be expired: it is already {Status}.", sessionId, session.Status);
            return outcome.Value;
        }
    }

    public async Task RefundAsync(string paymentId, decimal amount, string idempotencyKey, CancellationToken ct)
    {
        var refundId = RefundMetadataId(idempotencyKey);
        var service = new RefundService(client);
        try
        {
            // Stripe forgets idempotency keys after 24 h, so a late retry would create a second refund. The refund's
            // metadata outlives the key: look for it before creating one.
            await foreach (var existing in service.ListAutoPagingAsync(
                new RefundListOptions { PaymentIntent = paymentId, Limit = 100 }, cancellationToken: ct))
            {
                if (IsRefundOf(existing, refundId))
                {
                    logger.LogInformation(
                        "Payment {PaymentId} already has refund {StripeRefundId} for {RefundId}.",
                        paymentId, existing.Id, refundId);
                    return;
                }
            }

            await service.CreateAsync(
                BuildRefundOptions(paymentId, amount, refundId),
                new RequestOptions { IdempotencyKey = idempotencyKey },
                ct);
        }
        catch (StripeException e) when (IsAlreadyRefunded(e))
        {
            // The idempotency key expires after 24 h; a refund retried later finds the charge already refunded.
            logger.LogInformation("Payment {PaymentId} was already refunded (key {IdempotencyKey}).", paymentId, idempotencyKey);
        }
        catch (StripeException e) when (IsConcurrentRequest(e))
        {
            throw new TransientPaymentException(
                $"Another request with idempotency key {idempotencyKey} is in progress; retry later.", e);
        }
    }

    /// <summary>The metadata key that ties a Stripe refund to its <see cref="Refund"/> record.</summary>
    public const string RefundMetadataKey = "seatline_refund_id";

    /// <summary>The refund to create: the amount in cents and, when known, the record id as metadata (A1).</summary>
    public static RefundCreateOptions BuildRefundOptions(string paymentId, decimal amount) =>
        new() { PaymentIntent = paymentId, Amount = ToCents(amount) };

    /// <inheritdoc cref="BuildRefundOptions(string, decimal)"/>
    public static RefundCreateOptions BuildRefundOptions(string paymentId, decimal amount, string refundId)
    {
        var options = BuildRefundOptions(paymentId, amount);
        options.Metadata = new Dictionary<string, string> { [RefundMetadataKey] = refundId };
        return options;
    }

    /// <summary>The record id inside a key built by <see cref="Refund.KeyFor"/> (or the order id of a backfilled one).</summary>
    public static string RefundMetadataId(string idempotencyKey) =>
        idempotencyKey.StartsWith("refund-", StringComparison.Ordinal) ? idempotencyKey["refund-".Length..] : idempotencyKey;

    /// <summary>A refund of this record that went through or is on its way (a failed or cancelled one may be retried).</summary>
    public static bool IsRefundOf(Stripe.Refund refund, string refundId) =>
        refund.Metadata is { } metadata
        && metadata.TryGetValue(RefundMetadataKey, out var value)
        && value == refundId
        && refund.Status is not ("failed" or "canceled");

    /// <summary>The Checkout Session of an order (Global Constraints "Stripe Checkout session").</summary>
    public static SessionCreateOptions BuildSessionOptions(Order order, string description, string baseUrl)
    {
        var web = baseUrl.TrimEnd('/');
        var orderId = order.Id.ToString();
        return new SessionCreateOptions
        {
            Mode = "payment",
            Currency = Currency,

            // Cards only: asynchronous payment methods are a non-goal (their payment arrives after "completed").
            // Stripe.net 53 replaced PaymentMethodTypes with this filter on the dynamically eligible methods.
            AllowedPaymentMethodTypes = ["card"],
            ClientReferenceId = orderId,
            Metadata = new Dictionary<string, string> { ["orderId"] = orderId },
            ExpiresAt = order.CreatedAt.Add(SessionLifetime).UtcDateTime,
            SuccessUrl = $"{web}/orders/{orderId}",
            CancelUrl = $"{web}/screenings/{order.ScreeningId}",
            LineItems =
            [
                new SessionLineItemOptions
                {
                    Quantity = 1,
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = Currency,
                        UnitAmount = ToCents(order.Amount),
                        ProductData = new SessionLineItemPriceDataProductDataOptions { Name = description },
                    },
                },
            ],
        };
    }

    public static long ToCents(decimal amount) => (long)decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// What a failed expire means once the session's status is known: <c>complete</c> is a payment on its way,
    /// <c>expired</c> is what we wanted anyway, anything else (still <c>open</c>) is a real failure (null).
    /// </summary>
    public static ExpireOutcome? OutcomeForClosedSession(string? status) => status switch
    {
        "complete" => ExpireOutcome.AlreadyCompleted,
        "expired" => ExpireOutcome.Expired,
        _ => null,
    };

    public static bool IsAlreadyRefunded(StripeException e) => e.StripeError?.Code == "charge_already_refunded";

    /// <summary>409: a concurrent request with the same idempotency key (or a lock timeout) — worth retrying later.</summary>
    public static bool IsConcurrentRequest(StripeException e) => e.HttpStatusCode == HttpStatusCode.Conflict;
}
