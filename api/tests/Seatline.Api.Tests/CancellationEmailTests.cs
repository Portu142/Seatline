using Microsoft.Extensions.Logging.Abstractions;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

public sealed class CancellationEmailTests
{
    private static TicketDocument Document(string language, bool coupon)
    {
        var ids = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        var reduced = language == "es" ? "Reducida" : "Reduced";
        return new TicketDocument(
            Guid.CreateVersion7(),
            language,
            "someone@test.seatline.dev",
            "A film",
            "Hall 1",
            new DateTimeOffset(2030, 12, 4, 21, 0, 0, TimeSpan.FromHours(1)),
            [
                new TicketLine(ids[0], "E", 10, $"SL1.{ids[0]:N}.sig", TicketStatus.Valid, "General", coupon ? 7.65m : 8.50m),
                new TicketLine(ids[1], "E", 11, $"SL1.{ids[1]:N}.sig", TicketStatus.Valid, reduced, coupon ? 5.74m : 6.38m),
            ],
            coupon ? 1.49m : 0m,
            coupon ? "ESTRENO10" : null);
    }

    [Fact]
    public void English_customer_cancellation()
    {
        var doc = Document("en", coupon: false);
        var labels = TicketEmailRenderer.Labels(doc);

        var email = new CancellationEmailRenderer().Render(doc, RefundReasons.CustomerCancelled);

        Assert.Equal("Purchase cancelled: A film", email.Subject);
        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("A film", body);
            Assert.Contains(labels.Hall, body);
            Assert.Contains($"{labels.Date} · {labels.Time}", body);
            Assert.Contains("Row E, seat 10 · General", body);
            Assert.Contains("Row E, seat 11 · Reduced", body);
            Assert.Contains("You cancelled this purchase.", body);
            Assert.Contains("Refunded: " + TicketEmailRenderer.Price(doc, 14.88m), body);
            Assert.Contains("The money goes back to the card you paid with.", body);
            Assert.DoesNotContain("{{qr:", body);
        }
    }

    [Fact]
    public void Spanish_screening_cancellation()
    {
        var doc = Document("es", coupon: true);

        var email = new CancellationEmailRenderer().Render(doc, RefundReasons.ScreeningCancelled);

        Assert.Equal("Compra cancelada: A film", email.Subject);
        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("Tu compra se ha cancelado", body);
            Assert.Contains("El cine ha cancelado esta sesión.", body);
            Assert.Contains("Fila E, butaca 10 · General", body);
            Assert.Contains("Reembolsado: " + TicketEmailRenderer.Price(doc, 13.39m), body);
            Assert.Contains("El dinero vuelve a la tarjeta con la que pagaste.", body);
        }
    }

    [Fact]
    public void Box_office_cancellation_reason_line_in_english_and_spanish()
    {
        var english = new CancellationEmailRenderer().Render(Document("en", false), RefundReasons.BoxOfficeCancelled);
        var spanish = new CancellationEmailRenderer().Render(Document("es", false), RefundReasons.BoxOfficeCancelled);

        Assert.Contains("The box office cancelled this purchase.", english.HtmlBody);
        Assert.Contains("The box office cancelled this purchase.", english.TextBody);
        Assert.Contains("La taquilla ha anulado esta compra.", spanish.HtmlBody);
        Assert.Contains("La taquilla ha anulado esta compra.", spanish.TextBody);
        Assert.Equal("Purchase cancelled: A film", english.Subject);
        Assert.Equal("Compra cancelada: A film", spanish.Subject);
    }

    [Theory]
    [InlineData(RefundReasons.CustomerCancelled)]
    [InlineData(RefundReasons.BoxOfficeCancelled)]
    [InlineData(RefundReasons.ScreeningCancelled)]
    public void The_heading_is_neutral_for_every_reason(string reason)
    {
        var english = new CancellationEmailRenderer().Render(Document("en", false), reason);
        var spanish = new CancellationEmailRenderer().Render(Document("es", false), reason);

        foreach (var body in new[] { english.HtmlBody, english.TextBody })
        {
            Assert.Contains("Your purchase has been cancelled", body);
        }

        foreach (var body in new[] { spanish.HtmlBody, spanish.TextBody })
        {
            Assert.Contains("Tu compra se ha cancelado", body);
            Assert.DoesNotContain("Hemos cancelado tu compra", body);
        }
    }

    [Fact]
    public void Unknown_reason_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new CancellationEmailRenderer().Render(Document("en", false), RefundReasons.SeatsTaken));
    }

    [Theory]
    [InlineData(true, OutgoingEmailStatus.Pending)]
    [InlineData(false, OutgoingEmailStatus.NotSent)]
    public void Compose_cancellation_sets_kind_and_status(bool sendingEnabled, OutgoingEmailStatus expected)
    {
        var composer = new TicketEmailComposer(
            new TicketEmailRenderer(), new CancellationEmailRenderer(), NullLogger<TicketEmailComposer>.Instance);
        var doc = Document("en", coupon: false);

        var email = composer.ComposeCancellation(doc, RefundReasons.CustomerCancelled, sendingEnabled, DateTimeOffset.UtcNow);

        Assert.Equal(OutgoingEmailKind.Cancellation, email.Kind);
        Assert.Equal(expected, email.Status);
        Assert.Equal(doc.OrderId, email.OrderId);
        Assert.Equal("Purchase cancelled: A film", email.Subject);
    }
}
