using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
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

    private static CancellationNotice Notice(string reason, decimal amount, bool seatsRemain = false) =>
        new(reason, amount, seatsRemain);

    private static CancellationNotice Notice(string reason, TicketDocument doc) =>
        Notice(reason, doc.Tickets.Sum(t => t.Price));

    private static TicketDocument OneSeat(string language)
    {
        var doc = Document(language, coupon: false);
        var id = Guid.CreateVersion7();
        return doc with { Tickets = [new TicketLine(id, "J", 15, $"SL1.{id:N}.sig", TicketStatus.Cancelled, "General", 8.50m)] };
    }

    [Theory]
    [InlineData("en", RefundReasons.CustomerCancelled, "Some seats of your purchase have been cancelled", "You cancelled these seats.", "Your other seats are still valid.")]
    [InlineData("en", RefundReasons.BoxOfficeCancelled, "Some seats of your purchase have been cancelled", "The box office cancelled these seats.", "Your other seats are still valid.")]
    [InlineData("es", RefundReasons.CustomerCancelled, "Se han cancelado butacas de tu compra", "Has cancelado estas butacas.", "Tus otras butacas siguen siendo válidas.")]
    [InlineData("es", RefundReasons.BoxOfficeCancelled, "Se han cancelado butacas de tu compra", "La taquilla ha anulado estas butacas.", "Tus otras butacas siguen siendo válidas.")]
    public void Partial_cancellation_says_the_other_seats_are_still_valid(
        string language, string reason, string heading, string reasonLine, string remaining)
    {
        var doc = OneSeat(language);

        var email = new CancellationEmailRenderer().Render(doc, Notice(reason, 8.50m, seatsRemain: true));

        Assert.Equal(language == "en" ? "Seats cancelled: A film" : "Butacas canceladas: A film", email.Subject);
        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains(heading, body);
            Assert.DoesNotContain(language == "en" ? "Your purchase has been cancelled" : "Tu compra se ha cancelado", body);
            Assert.Contains(remaining, body);
            Assert.Contains(reasonLine, body);
            Assert.True(body.IndexOf(reasonLine, StringComparison.Ordinal) < body.IndexOf(remaining, StringComparison.Ordinal));
            Assert.DoesNotContain(language == "en" ? "this purchase" : "esta compra", body);
            Assert.Contains(language == "en" ? "Row J, seat 15 · General" : "Fila J, butaca 15 · General", body);
            Assert.DoesNotContain("seat 10", body);
            Assert.DoesNotContain("butaca 10", body);
        }

        Assert.Contains(reasonLine + Environment.NewLine + remaining, email.TextBody);
    }

    [Theory]
    [InlineData("en", RefundReasons.CustomerCancelled)]
    [InlineData("en", RefundReasons.BoxOfficeCancelled)]
    [InlineData("es", RefundReasons.CustomerCancelled)]
    [InlineData("es", RefundReasons.BoxOfficeCancelled)]
    [InlineData("en", RefundReasons.ScreeningCancelled)]
    public void Whole_cancellation_has_no_remaining_line(string language, string reason)
    {
        var doc = Document(language, coupon: false);

        var email = new CancellationEmailRenderer().Render(doc, Notice(reason, doc));

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.DoesNotContain("Your other seats are still valid.", body);
            Assert.DoesNotContain("Tus otras butacas siguen siendo válidas.", body);
            Assert.DoesNotContain("these seats", body);
            Assert.DoesNotContain("estas butacas", body);
        }
    }

    [Fact]
    public void Refunded_line_shows_the_notice_amount()
    {
        var english = OneSeat("en");
        var spanish = OneSeat("es");

        var en = new CancellationEmailRenderer().Render(english, Notice(RefundReasons.CustomerCancelled, 8.49m, true));
        var es = new CancellationEmailRenderer().Render(spanish, Notice(RefundReasons.CustomerCancelled, 8.49m, true));

        Assert.Contains("Refunded: €8.49", en.TextBody);
        Assert.Contains("Refunded: €8.49", en.HtmlBody);
        Assert.Contains("Reembolsado: 8,49 €", es.TextBody);
        Assert.Contains("Reembolsado: 8,49 €", es.HtmlBody);
    }

    [Fact]
    public void English_customer_cancellation()
    {
        var doc = Document("en", coupon: false);
        var labels = TicketEmailRenderer.Labels(doc);

        var email = new CancellationEmailRenderer().Render(doc, Notice(RefundReasons.CustomerCancelled, doc));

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

        var email = new CancellationEmailRenderer().Render(doc, Notice(RefundReasons.ScreeningCancelled, doc));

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
        var english = new CancellationEmailRenderer().Render(Document("en", false), Notice(RefundReasons.BoxOfficeCancelled, 14.88m));
        var spanish = new CancellationEmailRenderer().Render(Document("es", false), Notice(RefundReasons.BoxOfficeCancelled, 14.88m));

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
        var english = new CancellationEmailRenderer().Render(Document("en", false), Notice(reason, 14.88m));
        var spanish = new CancellationEmailRenderer().Render(Document("es", false), Notice(reason, 14.88m));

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

    [Theory]
    [InlineData("en", "Your purchase has been cancelled", "Refunded: ")]
    [InlineData("es", "Tu compra se ha cancelado", "Reembolsado: ")]
    public void Unknown_reason_renders_without_a_reason_line(string language, string heading, string refunded)
    {
        // The AddRefunds migration backfills "unknown" for an old refund that had no reason.
        var doc = Document(language, false);

        var email = new CancellationEmailRenderer().Render(doc, Notice("unknown", 14.88m));

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains(heading, body);
            Assert.Contains(refunded, body);
            Assert.DoesNotContain("unknown", body);
            Assert.DoesNotContain("You cancelled", body);
            Assert.DoesNotContain("Has cancelado", body);
            Assert.DoesNotContain("The cinema cancelled", body);
            Assert.DoesNotContain("El cine ha cancelado", body);
        }

        Assert.StartsWith(heading + Environment.NewLine + Environment.NewLine + "A film", email.TextBody);
    }

    [Theory]
    [InlineData(true, OutgoingEmailStatus.Pending)]
    [InlineData(false, OutgoingEmailStatus.NotSent)]
    public void Compose_cancellation_sets_kind_status_and_refund(bool sendingEnabled, OutgoingEmailStatus expected)
    {
        var composer = new TicketEmailComposer(
            new TicketEmailRenderer(), new CancellationEmailRenderer(), new RescheduleEmailRenderer(Options.Create(new WebOptions()), Options.Create(new CancellationOptions()), Options.Create(new ScreeningOptions())), NullLogger<TicketEmailComposer>.Instance);
        var doc = Document("en", coupon: false);
        var refundId = Guid.CreateVersion7();

        var email = composer.ComposeCancellation(
            doc, refundId, Notice(RefundReasons.CustomerCancelled, doc), sendingEnabled, DateTimeOffset.UtcNow);

        Assert.Equal(OutgoingEmailKind.Cancellation, email.Kind);
        Assert.Equal(expected, email.Status);
        Assert.Equal(doc.OrderId, email.OrderId);
        Assert.Equal(refundId, email.RefundId);
        Assert.Equal("Purchase cancelled: A film", email.Subject);
    }
}
