using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

public sealed class RescheduleEmailTests
{
    // 4 December 2030 21:00 in Madrid (winter, +01:00); the old time was Monday 2 December 19:30 there.
    private static readonly DateTimeOffset NewStart = new(2030, 12, 4, 21, 0, 0, TimeSpan.FromHours(1));
    private static readonly DateTimeOffset PreviousStart = new(2030, 12, 2, 18, 30, 0, TimeSpan.Zero);

    private static RescheduleEmailRenderer Renderer(string baseUrl = "https://seatline.test/") => new(
        Options.Create(new WebOptions { BaseUrl = baseUrl }),
        Options.Create(new CancellationOptions()),
        Options.Create(new ScreeningOptions()));

    private static TicketDocument Document(string language, bool counter = false, string title = "A film")
    {
        var ids = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        return new TicketDocument(
            Guid.CreateVersion7(),
            language,
            "someone@test.seatline.dev",
            title,
            "Hall 1",
            NewStart,
            [
                new TicketLine(ids[0], "E", 10, $"SL1.{ids[0]:N}.sig", TicketStatus.Valid, "General", 8.50m),
                new TicketLine(ids[1], "E", 11, $"SL1.{ids[1]:N}.sig", TicketStatus.Valid, "General", 8.50m),
            ],
            0m,
            null,
            counter);
    }

    [Theory]
    [InlineData("en", "Your screening of A film has a new time")]
    [InlineData("es", "Tu sesión de A film cambia de hora")]
    public void Subject_names_the_film(string language, string subject)
    {
        var email = Renderer().Render(Document(language), PreviousStart);

        Assert.Equal(subject, email.Subject);
    }

    [Fact]
    public void English_body_shows_before_and_after_in_cinema_time_the_hall_and_one_qr_per_live_ticket()
    {
        var doc = Document("en");

        var email = Renderer().Render(doc, PreviousStart);

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("Monday 2 December 2030 · 19:30", body);
            Assert.Contains("Wednesday 4 December 2030 · 21:00", body);
            Assert.Contains("Hall 1", body);
            Assert.Contains("Row E · Seat 10", body);
            Assert.Contains("Row E · Seat 11", body);
        }

        foreach (var ticket in doc.Tickets)
        {
            Assert.Contains($"src=\"{TicketEmailRenderer.QrPlaceholder(ticket.Id)}\"", email.HtmlBody);
        }

        Assert.Equal(doc.Tickets.Count, CountOf(email.HtmlBody, "{{qr:"));
    }

    [Fact]
    public void A_cancelled_ticket_is_left_out()
    {
        var doc = Document("en");
        var cancelled = doc.Tickets[1] with { Status = TicketStatus.Cancelled };
        doc = doc with { Tickets = [doc.Tickets[0], cancelled] };

        var email = Renderer().Render(doc, PreviousStart);

        Assert.Equal(1, CountOf(email.HtmlBody, "{{qr:"));
        Assert.Contains("Seat 10", email.TextBody);
        Assert.DoesNotContain("Seat 11", email.TextBody);
        Assert.DoesNotContain(TicketEmailRenderer.QrPlaceholder(cancelled.Id), email.HtmlBody);
    }

    [Fact]
    public void Spanish_body_uses_spanish_dates_and_hall_name()
    {
        var email = Renderer().Render(Document("es"), PreviousStart);

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("lunes 2 de diciembre de 2030 · 19:30", body);
            Assert.Contains("miércoles 4 de diciembre de 2030 · 21:00", body);
            Assert.Contains("Sala 1", body);
        }
    }

    [Fact]
    public void Online_english_body_says_until_when_the_customer_can_cancel_and_links_the_order()
    {
        var doc = Document("en");

        var email = Renderer().Render(doc, PreviousStart);

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("You can cancel online for a full refund until Wednesday 4 December 2030, 19:00", body);
            Assert.Contains($"https://seatline.test/orders/{doc.OrderId}", body);
            Assert.DoesNotContain("box office", body);
        }
    }

    [Fact]
    public void Online_spanish_body_says_until_when_the_customer_can_cancel_and_links_the_order()
    {
        var doc = Document("es");

        var email = Renderer().Render(doc, PreviousStart);

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("Puedes anular la compra en línea y recuperar todo el dinero hasta el miércoles 4 de diciembre de 2030, 19:00", body);
            Assert.Contains($"https://seatline.test/orders/{doc.OrderId}", body);
            Assert.DoesNotContain("taquilla", body);
        }
    }

    [Theory]
    [InlineData("en", "Ask at the box office if this time does not suit you")]
    [InlineData("es", "Si la nueva hora no te viene bien, pregunta en taquilla")]
    public void Counter_body_sends_the_customer_to_the_box_office_with_no_link(string language, string line)
    {
        var email = Renderer().Render(Document(language, counter: true), PreviousStart);

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains(line, body);
            Assert.DoesNotContain("/orders/", body);
            Assert.DoesNotContain("http", body);
            Assert.DoesNotContain("refund", body);
            Assert.DoesNotContain("dinero", body);
        }
    }

    [Fact]
    public void Values_are_html_encoded_and_the_base_url_may_end_in_a_slash()
    {
        var doc = Document("en", title: "A <b>\"film\"</b> & more");

        var email = Renderer("https://seatline.test/").Render(doc, PreviousStart);

        Assert.Contains("A &lt;b&gt;&quot;film&quot;&lt;/b&gt; &amp; more", email.HtmlBody);
        Assert.DoesNotContain("<b>", email.HtmlBody);
        Assert.Contains("A <b>\"film\"</b> & more", email.TextBody);
        Assert.Contains($"href=\"https://seatline.test/orders/{doc.OrderId}\"", email.HtmlBody);
        Assert.DoesNotContain("//orders", email.HtmlBody);
    }

    [Fact]
    public void The_previous_time_is_shown_in_cinema_time_whatever_its_offset()
    {
        // Summer: 20:00 UTC on 15 July is 22:00 in Madrid (+02:00).
        var email = Renderer().Render(
            Document("en") with { StartsAtLocal = new DateTimeOffset(2030, 7, 20, 22, 0, 0, TimeSpan.FromHours(2)) },
            new DateTimeOffset(2030, 7, 15, 20, 0, 0, TimeSpan.Zero));

        Assert.Contains("Monday 15 July 2030 · 22:00", email.TextBody);
        Assert.Contains("Saturday 20 July 2030 · 22:00", email.TextBody);
    }

    [Theory]
    [InlineData(true, OutgoingEmailStatus.Pending)]
    [InlineData(false, OutgoingEmailStatus.NotSent)]
    public void Compose_sets_kind_status_previous_time_and_the_rendered_body(bool sendingEnabled, OutgoingEmailStatus expected)
    {
        var composer = new TicketEmailComposer(
            new TicketEmailRenderer(), new CancellationEmailRenderer(), Renderer(), NullLogger<TicketEmailComposer>.Instance);
        var doc = Document("es");
        var now = DateTimeOffset.UtcNow;

        var email = composer.ComposeRescheduled(doc, PreviousStart, sendingEnabled, now);

        Assert.Equal(OutgoingEmailKind.Rescheduled, email.Kind);
        Assert.Equal(expected, email.Status);
        Assert.Equal(doc.OrderId, email.OrderId);
        Assert.Equal(doc.CustomerEmail, email.To);
        Assert.Equal("es", email.Language);
        Assert.Null(email.RefundId);
        Assert.Equal(PreviousStart, email.PreviousStartsAt);
        Assert.Equal("Tu sesión de A film cambia de hora", email.Subject);
        Assert.NotNull(email.HtmlBody);
        Assert.NotNull(email.TextBody);
        Assert.Equal(now, email.NextAttemptAt);
        Assert.Equal(0, email.Attempts);
        Assert.Null(email.LastError);
    }

    [Fact]
    public void Compose_never_throws_when_rendering_fails()
    {
        var composer = new TicketEmailComposer(
            new TicketEmailRenderer(), new CancellationEmailRenderer(), new ThrowingRenderer(), NullLogger<TicketEmailComposer>.Instance);

        var email = composer.ComposeRescheduled(Document("en"), PreviousStart, sendingEnabled: true, DateTimeOffset.UtcNow);

        Assert.Equal(OutgoingEmailKind.Rescheduled, email.Kind);
        Assert.Null(email.HtmlBody);
        Assert.Contains("Rendering failed", email.LastError);
        Assert.Equal(PreviousStart, email.PreviousStartsAt);
    }

    private sealed class ThrowingRenderer : IRescheduleEmailRenderer
    {
        public RenderedEmail Render(TicketDocument doc, DateTimeOffset previousStartsAt) =>
            throw new InvalidOperationException("boom");
    }

    private static int CountOf(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
