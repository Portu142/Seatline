using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed partial class TicketEmailTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
    }

    /// <summary>A host with a recording gateway, sending switched on or off, and optionally another renderer.</summary>
    private WebApplicationFactory<Program> NewHost(bool emailEnabled, ITicketEmailRenderer? renderer = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Email:Enabled", emailEnabled ? "true" : "false");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
                if (renderer is not null)
                {
                    services.RemoveAll<ITicketEmailRenderer>();
                    services.AddSingleton(renderer);
                }
            });
        });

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

    private static async Task<Guid> CheckoutOkAsync(HttpClient client, Guid holdId, string? language = null)
    {
        var response = language is null
            ? await client.PostAsync($"/api/holds/{holdId}/checkout", null, Ct)
            : await client.PostAsJsonAsync($"/api/holds/{holdId}/checkout", new CheckoutRequest(language), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
    }

    private static async Task<OrderStatus> PaidAsync(WebApplicationFactory<Program> host, Guid orderId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
            .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct);
    }

    private Task<List<OutgoingEmail>> EmailsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking().Where(e => e.OrderId == orderId).ToListAsync(Ct));

    private Task<List<Ticket>> TicketsAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .OrderBy(t => t.Row).ThenBy(t => t.Number)
            .ToListAsync(Ct));

    private Task<string> EmailOfAsync(Guid userId) =>
        factory.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.Email!).SingleAsync(Ct));

    /// <summary>A new customer buys the given seats of a new screening through <paramref name="host"/>.</summary>
    private async Task<(Guid OrderId, Guid UserId)> PayAsync(
        WebApplicationFactory<Program> host, string? language, params string[] labels)
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, labels);
        var orderId = await CheckoutOkAsync(client, hold.HoldId, language);
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderId));
        return (orderId, users[0].UserId);
    }

    private static TicketDocument Document(string language, string title, params Guid[] ticketIds) =>
        new(
            Guid.CreateVersion7(),
            language,
            "someone@test.seatline.dev",
            title,
            "Hall 1",
            new DateTimeOffset(2030, 12, 4, 21, 0, 0, TimeSpan.FromHours(1)),
            [.. ticketIds.Select((id, i) => new TicketLine(id, "E", 10 + i, $"SL1.{id:N}.sig", TicketStatus.Valid, "General", 8.50m))],
            0m,
            null);

    private static TicketDocument DocumentWithCoupon(string language)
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
                new TicketLine(ids[0], "E", 10, $"SL1.{ids[0]:N}.sig", TicketStatus.Valid, "General", 8.50m),
                new TicketLine(ids[1], "E", 11, $"SL1.{ids[1]:N}.sig", TicketStatus.Valid, reduced, 6.38m),
            ],
            1.49m,
            "ESTRENO10");
    }

    [GeneratedRegex(@"\{\{qr:([0-9a-f]{32})\}\}")]
    private static partial Regex QrPlaceholderPattern();

    /// <summary>A fixed width in an attribute (<c>width="180"</c>) or a style (<c>width:180px</c>, <c>min-width:…</c>); not max-width.</summary>
    [GeneratedRegex(@"(?<![\w-])(?:min-)?width\s*(?:=\s*""|:\s*)(\d+)(?:px)?")]
    private static partial Regex FixedWidthPattern();

    [GeneratedRegex(@"<img\b[^>]*>")]
    private static partial Regex ImgTagPattern();

    [Fact]
    public void Email_fits_a_phone_screen()
    {
        var rendered = new TicketEmailRenderer().Render(Document("es", "Película", Guid.CreateVersion7(), Guid.CreateVersion7()));

        // Outside the QR images nothing forces a width a 320 px phone cannot show (the QR scales down, see below).
        var withoutImages = ImgTagPattern().Replace(rendered.HtmlBody, "");
        var widths = FixedWidthPattern().Matches(withoutImages).Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.All(widths, w => Assert.True(w <= 280, $"fixed width {w}px"));

        // The QR sits under the seat label, never beside it, and shrinks with the screen while keeping 160 px when it fits.
        var images = ImgTagPattern().Matches(rendered.HtmlBody).Select(m => m.Value).ToList();
        Assert.Equal(2, images.Count);
        Assert.All(images, img =>
        {
            Assert.Contains("width:160px;max-width:100%;height:auto;", img);
            Assert.Contains("margin:0 auto", img);
        });
        Assert.DoesNotContain("<td width=", rendered.HtmlBody);
    }

    [Fact]
    public async Task Paying_writes_one_outbox_row_with_the_tickets()
    {
        using var host = NewHost(emailEnabled: true);
        var (orderId, userId) = await PayAsync(host, null, "C1", "C2");

        var email = Assert.Single(await EmailsAsync(orderId));
        var order = await factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, Ct));
        Assert.Equal(await EmailOfAsync(userId), email.To);
        Assert.Equal(OutgoingEmailStatus.Pending, email.Status);
        Assert.Equal("en", email.Language);
        Assert.StartsWith("Your tickets for ", email.Subject);
        Assert.NotNull(email.HtmlBody);
        Assert.NotNull(email.TextBody);
        Assert.Equal(0, email.Attempts);
        Assert.Null(email.LastError);
        Assert.Null(email.LeaseUntil);
        Assert.Null(email.SentAt);
        Assert.Equal(order.PaidAt, email.CreatedAt);
        Assert.Equal(order.PaidAt, email.NextAttemptAt);
        Assert.Equal(2, (await TicketsAsync(orderId)).Count);

        // A redelivery finds the order Paid and writes nothing more.
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderId));
        Assert.Single(await EmailsAsync(orderId));

        var storedStatus = await factory.WithDbAsync(db => db.Database
            .SqlQuery<string>($"""SELECT "Status" AS "Value" FROM "OutgoingEmails" WHERE "OrderId" = {orderId}""")
            .SingleAsync(Ct));
        Assert.Equal("Pending", storedStatus);
    }

    [Fact]
    public async Task Outbox_row_commits_together_with_paid()
    {
        using var host = NewHost(emailEnabled: true);
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "C5");
        var orderId = await CheckoutOkAsync(client, hold.HoldId);

        // A stray row for the order makes the outbox insert fail: the whole Paid transaction must roll back.
        var stray = new OutgoingEmail
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            To = "stray@test.seatline.dev",
            Language = "en",
            Status = OutgoingEmailStatus.NotSent,
            NextAttemptAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await factory.WithDbAsync(db =>
        {
            db.OutgoingEmails.Add(stray);
            return db.SaveChangesAsync(Ct);
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => PaidAsync(host, orderId));

        var status = await factory.WithDbAsync(db =>
            db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync(Ct));
        Assert.NotEqual(OrderStatus.Paid, status);
        Assert.Empty(await TicketsAsync(orderId));

        // Without the stray row the next delivery completes it, with exactly one row.
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.Id == stray.Id).ExecuteDeleteAsync(Ct));
        Assert.Equal(OrderStatus.Paid, await PaidAsync(host, orderId));
        var email = Assert.Single(await EmailsAsync(orderId));
        Assert.Equal(OutgoingEmailStatus.Pending, email.Status);
        Assert.Single(await TicketsAsync(orderId));
    }

    [Fact]
    public async Task Spanish_order_gets_a_spanish_email()
    {
        using var host = NewHost(emailEnabled: true);
        var (orderId, _) = await PayAsync(host, "es", "C8");

        var email = Assert.Single(await EmailsAsync(orderId));
        Assert.Equal("es", email.Language);
        Assert.StartsWith("Tus entradas para ", email.Subject);
        Assert.Contains("Sala 1", email.HtmlBody);
        Assert.Contains("Sala 1", email.TextBody);
        Assert.DoesNotContain("Hall 1", email.HtmlBody);
    }

    [Fact]
    public async Task Email_has_one_qr_placeholder_per_ticket()
    {
        using var host = NewHost(emailEnabled: true);
        var (orderId, _) = await PayAsync(host, null, "D1", "D2", "D3");

        var email = Assert.Single(await EmailsAsync(orderId));
        var tickets = await TicketsAsync(orderId);
        var placeholders = QrPlaceholderPattern().Matches(email.HtmlBody!).Select(m => m.Value).ToList();
        Assert.Equal(
            tickets.Select(t => TicketEmailRenderer.QrPlaceholder(t.Id)).Order(),
            placeholders.Order());
        Assert.Equal($"{{{{qr:{tickets[0].Id:N}}}}}", TicketEmailRenderer.QrPlaceholder(tickets[0].Id));
        Assert.DoesNotContain("{{qr:", email.TextBody);
    }

    [Fact]
    public void Html_in_the_movie_title_is_encoded()
    {
        var renderer = new TicketEmailRenderer();

        var rendered = renderer.Render(Document("en", "<script>x</script> & \"friends\"", Guid.CreateVersion7()));

        Assert.DoesNotContain("<script>", rendered.HtmlBody);
        Assert.Contains("&lt;script&gt;x&lt;/script&gt;", rendered.HtmlBody);
        Assert.Equal("Your tickets for <script>x</script> & \"friends\"", rendered.Subject);
    }

    [Fact]
    public void Rendered_email_shows_the_screening_in_both_languages()
    {
        var renderer = new TicketEmailRenderer();
        var id = Guid.CreateVersion7();

        var en = renderer.Render(Document("en", "The Glass Orchard", id));
        var es = renderer.Render(Document("es", "The Glass Orchard", id));

        Assert.Equal("Your tickets for The Glass Orchard", en.Subject);
        Assert.Equal("Tus entradas para The Glass Orchard", es.Subject);
        foreach (var body in new[] { en.HtmlBody, en.TextBody })
        {
            Assert.Contains("Hall 1", body);
            Assert.Contains("21:00", body);
            Assert.Contains("Wednesday 4 December 2030", body);
            Assert.Contains("Row E", body);
            Assert.Contains("Seat 10", body);
        }

        foreach (var body in new[] { es.HtmlBody, es.TextBody })
        {
            Assert.Contains("Sala 1", body);
            Assert.Contains("21:00", body);
            Assert.Contains("miércoles 4 de diciembre de 2030", body);
            Assert.Contains("Fila E", body);
            Assert.Contains("Butaca 10", body);
        }
    }

    [Fact]
    public void A_hall_name_that_is_not_numbered_is_shown_as_typed()
    {
        var doc = Document("es", "The Glass Orchard", Guid.CreateVersion7()) with { HallName = "Hall Dorada" };

        var email = new TicketEmailRenderer().Render(doc);

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("Hall Dorada", body);
            Assert.DoesNotContain("Sala Dorada", body);
        }
    }

    [Fact]
    public async Task Render_failure_still_pays_and_leaves_a_pending_row()
    {
        using var host = NewHost(emailEnabled: true, renderer: new ThrowingRenderer());
        var (orderId, userId) = await PayAsync(host, "es", "E1", "E2");

        Assert.Equal(2, (await TicketsAsync(orderId)).Count);
        var email = Assert.Single(await EmailsAsync(orderId));
        Assert.Equal(OutgoingEmailStatus.Pending, email.Status);
        Assert.Equal(await EmailOfAsync(userId), email.To);
        Assert.Equal("es", email.Language);
        Assert.Null(email.Subject);
        Assert.Null(email.HtmlBody);
        Assert.Null(email.TextBody);
        Assert.Contains("template exploded", email.LastError);
        Assert.Equal(0, email.Attempts);
    }

    [Fact]
    public async Task Sending_disabled_writes_NotSent()
    {
        using var host = NewHost(emailEnabled: false);
        var (orderId, userId) = await PayAsync(host, null, "E5");

        var email = Assert.Single(await EmailsAsync(orderId));
        Assert.Equal(OutgoingEmailStatus.NotSent, email.Status);
        Assert.Equal(await EmailOfAsync(userId), email.To);
        Assert.StartsWith("Your tickets for ", email.Subject);
        Assert.NotNull(email.HtmlBody);
        Assert.Null(email.LastError);
    }

    [Fact]
    public void Sending_is_off_by_default()
    {
        var options = new EmailOptions();

        Assert.False(options.Enabled);
        Assert.Equal("tickets@seatline.dev", options.From);
        Assert.Equal("Seatline", options.FromName);
        Assert.Equal(5, options.PollSeconds);
        Assert.False(factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<EmailOptions>>()
            .Value.Enabled);
    }

    [Fact]
    public async Task Backfill_adds_a_NotSent_row()
    {
        using var host = NewHost(emailEnabled: true);
        var (orderId, userId) = await PayAsync(host, "es", "F5", "F6");
        // An order paid before tickets and emails existed.
        await factory.WithDbAsync(async db =>
        {
            await db.OutgoingEmails.Where(e => e.OrderId == orderId).ExecuteDeleteAsync(Ct);
            await db.Tickets.Where(t => t.OrderId == orderId).ExecuteDeleteAsync(Ct);
        });

        await RunBackfillAsync(host);

        var tickets = await TicketsAsync(orderId);
        Assert.Equal(2, tickets.Count);
        var email = Assert.Single(await EmailsAsync(orderId));
        Assert.Equal(OutgoingEmailStatus.NotSent, email.Status); // even with sending switched on
        Assert.Equal(await EmailOfAsync(userId), email.To);
        Assert.Equal("es", email.Language);
        Assert.StartsWith("Tus entradas para ", email.Subject);
        Assert.Equal(
            tickets.Select(t => TicketEmailRenderer.QrPlaceholder(t.Id)).Order(),
            QrPlaceholderPattern().Matches(email.HtmlBody!).Select(m => m.Value).Order());

        await RunBackfillAsync(host);

        Assert.Equal(email.Id, Assert.Single(await EmailsAsync(orderId)).Id);
        Assert.Equal(tickets.Select(t => t.Id), (await TicketsAsync(orderId)).Select(t => t.Id));
    }

    [Fact]
    public async Task Backfill_gives_a_ticketed_paid_order_without_email_its_row()
    {
        using var host = NewHost(emailEnabled: false);
        var (orderId, _) = await PayAsync(host, null, "F9");
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.OrderId == orderId).ExecuteDeleteAsync(Ct));
        var tickets = await TicketsAsync(orderId);

        await RunBackfillAsync(host);

        var email = Assert.Single(await EmailsAsync(orderId));
        Assert.Equal(OutgoingEmailStatus.NotSent, email.Status);
        Assert.Equal(tickets.Select(t => t.Id), (await TicketsAsync(orderId)).Select(t => t.Id));
    }

    [Fact]
    public async Task Concurrent_backfills_do_not_collide()
    {
        using var host = NewHost(emailEnabled: false);
        var orders = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            orders.Add((await PayAsync(host, null, $"G{i + 1}")).OrderId);
        }

        await factory.WithDbAsync(async db =>
        {
            await db.OutgoingEmails.Where(e => orders.Contains(e.OrderId)).ExecuteDeleteAsync(Ct);
            await db.Tickets.Where(t => orders.Contains(t.OrderId)).ExecuteDeleteAsync(Ct);
        });

        // Two API instances starting at the same moment: both must finish, the work done once.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => RunBackfillAsync(host), Ct)));

        foreach (var orderId in orders)
        {
            Assert.Single(await TicketsAsync(orderId));
            Assert.Single(await EmailsAsync(orderId));
        }
    }

    [Fact]
    public async Task Ticket_document_loads_the_order_in_local_time()
    {
        using var host = NewHost(emailEnabled: false);
        var (orderId, userId) = await PayAsync(host, "es", "H3", "H4");
        var tickets = await TicketsAsync(orderId);
        var screening = await factory.WithDbAsync(db => db.Orders
            .Where(o => o.Id == orderId)
            .Join(db.Screenings, o => o.ScreeningId, s => s.Id, (o, s) => new { s.StartsAt, s.Movie.Title })
            .SingleAsync(Ct));

        await using var scope = host.Services.CreateAsyncScope();
        var doc = await scope.ServiceProvider.GetRequiredService<TicketDocuments>().LoadAsync(orderId, Ct);

        Assert.NotNull(doc);
        Assert.Equal(orderId, doc.OrderId);
        Assert.Equal("es", doc.Language);
        Assert.Equal(await EmailOfAsync(userId), doc.CustomerEmail);
        Assert.Equal(screening.Title, doc.MovieTitle);
        Assert.Equal("Hall 1", doc.HallName);
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        Assert.Equal(madrid.GetUtcOffset(screening.StartsAt), doc.StartsAtLocal.Offset);
        Assert.Equal(screening.StartsAt, doc.StartsAtLocal);
        var codes = host.Services.GetRequiredService<TicketCodes>();
        Assert.Equal(
            tickets.Select(t => new TicketLine(t.Id, t.Row, t.Number, codes.Create(t.Id), TicketStatus.Valid, "General", t.PaidPrice)),
            doc.Tickets);
        Assert.Equal(0m, doc.Discount);
        Assert.Null(doc.CouponCode);

        Assert.Null(await scope.ServiceProvider.GetRequiredService<TicketDocuments>()
            .LoadAsync(Guid.CreateVersion7(), Ct));
    }

    [Fact]
    public void Qr_images_encode_the_payload_as_png_and_svg()
    {
        var qr = factory.Services.GetRequiredService<QrImages>();

        Assert.Same(qr, factory.Services.GetRequiredService<QrImages>());
        var png = qr.Png("SL1.0123456789abcdef0123456789abcdef.signature");
        var svg = qr.Svg("SL1.0123456789abcdef0123456789abcdef.signature");
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        Assert.Contains("<svg", svg);
    }

    private static async Task RunBackfillAsync(WebApplicationFactory<Program> host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TicketBackfill>().RunAsync(Ct);
    }

    private sealed class ThrowingRenderer : ITicketEmailRenderer
    {
        public RenderedEmail Render(TicketDocument doc) => throw new InvalidOperationException("template exploded");
    }

    [Fact]
    public void Email_names_the_type_of_each_ticket_and_the_discount_in_english()
    {
        var email = new TicketEmailRenderer().Render(DocumentWithCoupon("en"));

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("Type: General · Paid €8.50", body, StringComparison.Ordinal);
            Assert.Contains("Type: Reduced · Paid €6.38", body, StringComparison.Ordinal);
            Assert.Contains("Discount (ESTRENO10): -€1.49", body, StringComparison.Ordinal);
            Assert.Contains("Total paid: €14.88", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Email_names_the_type_of_each_ticket_and_the_discount_in_spanish()
    {
        var email = new TicketEmailRenderer().Render(DocumentWithCoupon("es"));

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("Tipo: General · Pagado 8,50 €", body, StringComparison.Ordinal);
            Assert.Contains("Tipo: Reducida · Pagado 6,38 €", body, StringComparison.Ordinal);
            Assert.Contains("Descuento (ESTRENO10): -1,49 €", body, StringComparison.Ordinal);
            Assert.Contains("Total pagado: 14,88 €", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Email_without_a_coupon_has_no_discount_line_and_escapes_the_type_name()
    {
        var doc = Document("en", "A film", Guid.CreateVersion7()) with
        {
            Tickets = [new TicketLine(Guid.CreateVersion7(), "E", 10, "SL1.x.sig", TicketStatus.Valid, "<b>Kids</b>", 4m)],
        };

        var email = new TicketEmailRenderer().Render(doc);

        Assert.DoesNotContain("Discount", email.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Discount", email.TextBody, StringComparison.Ordinal);
        Assert.Contains("Type: &lt;b&gt;Kids&lt;/b&gt; · Paid €4.00", email.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Total paid: €4.00", email.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Total paid: €4.00", email.TextBody, StringComparison.Ordinal);
    }
}
