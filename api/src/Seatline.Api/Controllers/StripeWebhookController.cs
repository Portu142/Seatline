using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Seatline.Api.Payments;
using Stripe;
using Stripe.Checkout;

namespace Seatline.Api.Controllers;

/// <summary>
/// Stripe's webhook. Only mapped while Stripe is configured (see <see cref="RemoveControllerConvention{TController}"/>
/// in Program.cs). Answers 200 once an event is handled (repeats included) and 5xx when Stripe should deliver it
/// again: a refund still pending, or an unexpected error.
/// </summary>
[ApiController]
[Route("api/payments/stripe")]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class StripeWebhookController(
    PaymentEventHandler payments,
    IOptions<StripeOptions> stripe,
    ILogger<StripeWebhookController> logger) : ControllerBase
{
    [HttpPost("webhook")]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        string json;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
        {
            json = await reader.ReadToEndAsync(ct);
        }

        var signature = Request.Headers["Stripe-Signature"].ToString();
        if (signature.Length == 0)
        {
            logger.LogWarning("Rejected a Stripe webhook delivery without a Stripe-Signature header.");
            return InvalidSignature();
        }

        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(
                json, signature, stripe.Value.WebhookSecret, throwOnApiVersionMismatch: false);
        }
        catch (StripeException e)
        {
            logger.LogWarning("Rejected a Stripe webhook delivery: {Reason}", e.Message);
            return InvalidSignature();
        }

        return stripeEvent.Type switch
        {
            EventTypes.CheckoutSessionCompleted when stripeEvent.Data.Object is Session session =>
                await CompletedAsync(stripeEvent, session, ct),
            EventTypes.CheckoutSessionExpired when stripeEvent.Data.Object is Session session =>
                await ExpiredAsync(stripeEvent, session, ct),
            _ => Ok(),
        };
    }

    private async Task<IActionResult> CompletedAsync(Event stripeEvent, Session session, CancellationToken ct)
    {
        if (session.PaymentStatus != "paid")
        {
            logger.LogInformation(
                "Stripe session {SessionId} completed with payment status {PaymentStatus}; ignored.",
                session.Id, session.PaymentStatus);
            return Ok();
        }

        if (OrderIdOf(stripeEvent, session) is not { } orderId)
        {
            return Ok();
        }

        if (string.IsNullOrEmpty(session.PaymentIntentId))
        {
            logger.LogError("Paid Stripe session {SessionId} of order {OrderId} has no payment intent; ignored.",
                session.Id, orderId);
            return Ok();
        }

        var status = await payments.HandlePaidAsync(orderId, session.PaymentIntentId, ct);

        // The refund call failed: let Stripe redeliver so the next attempt completes it.
        return status == OrderStatus.Refunding
            ? Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Refund pending; retry later.")
            : Ok();
    }

    private async Task<IActionResult> ExpiredAsync(Event stripeEvent, Session session, CancellationToken ct)
    {
        if (OrderIdOf(stripeEvent, session) is { } orderId)
        {
            await payments.HandleExpiredAsync(orderId, ct);
        }

        return Ok();
    }

    private ObjectResult InvalidSignature() =>
        Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid Stripe webhook signature.");

    private Guid? OrderIdOf(Event stripeEvent, Session session)
    {
        var raw = session.Metadata?.GetValueOrDefault("orderId") ?? session.ClientReferenceId;
        if (Guid.TryParse(raw, out var orderId))
        {
            return orderId;
        }

        logger.LogWarning(
            "Stripe event {EventId} ({Type}) for session {SessionId} carries no order id; ignored.",
            stripeEvent.Id, stripeEvent.Type, session.Id);
        return null;
    }
}
