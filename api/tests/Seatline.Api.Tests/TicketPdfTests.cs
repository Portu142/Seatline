using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed partial class TicketPdfTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    [GeneratedRegex(@"/Type\s*/Page(?![s\w])")]
    private static partial Regex PageObject();

    internal static int PageCount(byte[] pdf) => PageObject().Matches(Encoding.Latin1.GetString(pdf)).Count;

    /// <summary>The text drawn on every page, whitespace collapsed to single spaces.</summary>
    private static string PdfText(byte[] pdf)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        var text = string.Join(' ', document.GetPages().Select(p => p.Text));
        return Regex.Replace(text, @"\s+", " ");
    }

    private static bool IsPdf(byte[] bytes) => bytes.Length > 4 && Encoding.ASCII.GetString(bytes, 0, 4) == "%PDF";

    private WebApplicationFactory<Program> NewHost() => factory.WithPayments(services =>
    {
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
    });

    private static HttpClient ClientOf(WebApplicationFactory<Program> host, HttpClient signedIn)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    /// <summary>A customer holds the seats and starts checkout; the order is Pending unless <paramref name="pay"/>.</summary>
    private async Task<(WebApplicationFactory<Program> Host, Guid OrderId, HttpClient Owner, HttpClient Other)> OrderAsync(
        bool pay, string language, params string[] labels)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var host = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        var owner = ClientOf(host, users[0].Client);
        var other = ClientOf(host, users[1].Client);

        var holdResponse = await owner.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await owner.PostAsJsonAsync(
            $"/api/holds/{hold.HoldId}/checkout", new CheckoutRequest(language), Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;

        if (pay)
        {
            await using var scope = host.Services.CreateAsyncScope();
            Assert.Equal(
                OrderStatus.Paid,
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        }

        return (host, orderId, owner, other);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public async Task Pdf_of_a_paid_order_is_a_pdf_with_one_page_per_ticket(string language)
    {
        var (host, orderId, owner, other) = await OrderAsync(true, language, "F1", "F2", "G5");
        using var _ = host;
        using var __ = owner;
        using var ___ = other;

        var response = await owner.GetAsync($"/api/orders/{orderId}/tickets.pdf", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(TicketPdf.FileName(orderId), response.Content.Headers.ContentDisposition?.FileName);
        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
        Assert.True(IsPdf(bytes));
        Assert.Equal(3, PageCount(bytes));
    }

    [Fact]
    public async Task Pdf_is_owner_only()
    {
        var (host, orderId, owner, other) = await OrderAsync(true, "en", "H1");
        using var _ = host;
        using var __ = owner;
        using var ___ = other;

        var response = await other.GetAsync($"/api/orders/{orderId}/tickets.pdf", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var anonymous = host.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync($"/api/orders/{orderId}/tickets.pdf", Ct)).StatusCode);
    }

    [Fact]
    public async Task Pdf_of_a_pending_order_is_404()
    {
        var (host, orderId, owner, other) = await OrderAsync(false, "en", "J1");
        using var _ = host;
        using var __ = owner;
        using var ___ = other;

        var response = await owner.GetAsync($"/api/orders/{orderId}/tickets.pdf", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Pdf_of_an_unknown_order_is_404()
    {
        var (host, _, owner, other) = await OrderAsync(false, "en", "J2");
        using var _1 = host;
        using var _2 = owner;
        using var _3 = other;

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/orders/{Guid.NewGuid()}/tickets.pdf", Ct)).StatusCode);
    }

    [Fact]
    public void Pdf_file_name_uses_the_purchase_code()
    {
        var orderId = Guid.Parse("0123abcd-4567-89ab-cdef-0123456789ab");

        Assert.Equal("seatline-tickets-456789ab.pdf", TicketPdf.FileName(orderId));
    }

    [Fact]
    public void The_order_number_on_the_pdf_and_email_is_the_purchase_code()
    {
        var doc = new TicketDocument(
            Guid.Parse("0193b1c2-0000-7000-8000-00000a1b2c3d"), "en", "a@b.c", "A film", "Hall 1",
            new DateTimeOffset(2026, 12, 4, 21, 0, 0, TimeSpan.FromHours(1)), [], 0m, null);

        Assert.Equal("0A1B2C3D", Seatline.Api.Emails.TicketEmailRenderer.Labels(doc).OrderNumber);
    }

    [Theory]
    [InlineData("words")]
    [InlineData("unbroken")]
    public void Render_keeps_one_page_per_ticket_for_a_200_character_title(string kind)
    {
        var title = kind == "words"
            ? string.Join(' ', Enumerable.Repeat("Cinema", 29))[..200]
            : new string('W', 200);
        var tickets = Enumerable.Range(1, 8)
            .Select(i => new TicketLine(Guid.CreateVersion7(), "C", i, $"SL1.{i}.sig", TicketStatus.Valid, "General", 8.50m))
            .ToList();
        foreach (var language in new[] { "en", "es" })
        {
            var doc = new TicketDocument(
                Guid.NewGuid(), language, "a@b.c", title, "Hall 1",
                new DateTimeOffset(2026, 12, 4, 21, 0, 0, TimeSpan.FromHours(1)), tickets, 0m, null);

            Assert.Equal(8, PageCount(TicketPdf.Render(doc)));
        }
    }

    [Fact]
    public void Render_keeps_one_page_per_ticket_in_the_worst_case_title_hall_type_and_coupon()
    {
        var title = new string('W', 200);
        var hall = new string('W', HallNames.MaxLength);
        var typeName = new string('M', 40);
        var tickets = Enumerable.Range(1, 4)
            .Select(i => new TicketLine(Guid.CreateVersion7(), "C", i, $"SL1.{i}.sig", TicketStatus.Valid, typeName, 6.38m))
            .ToList();
        foreach (var language in new[] { "en", "es" })
        {
            var doc = new TicketDocument(
                Guid.NewGuid(), language, "a@b.c", title, hall,
                new DateTimeOffset(2026, 12, 4, 21, 0, 0, TimeSpan.FromHours(1)), tickets, 1.49m, "ABCDEFGHIJKLMNOPQRST");

            var bytes = TicketPdf.Render(doc);

            Assert.Equal(4, PageCount(bytes));
            var text = PdfText(bytes);
            Assert.Contains(language == "es" ? "Pagado 6,38 €" : "Paid €6.38", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Render_makes_one_page_per_ticket_in_both_languages()
    {
        var tickets = Enumerable.Range(1, 4)
            .Select(i => new TicketLine(Guid.CreateVersion7(), "B", i, $"SL1.{i}.sig", TicketStatus.Valid, "General", 8.50m))
            .ToList();
        foreach (var language in new[] { "en", "es" })
        {
            var doc = new TicketDocument(
                Guid.NewGuid(), language, "a@b.c", "Ñandú & <Friends>", "Hall 1",
                new DateTimeOffset(2026, 12, 4, 21, 0, 0, TimeSpan.FromHours(1)), tickets, 0m, null);

            var bytes = TicketPdf.Render(doc);

            Assert.True(IsPdf(bytes));
            Assert.Equal(4, PageCount(bytes));
        }
    }

    [Theory]
    [InlineData("en", "Type", "Reduced", "Discount (ESTRENO10)", "Order discount (ESTRENO10)", "-€1.49", "Paid €6.38")]
    [InlineData("es", "Tipo", "Reducida", "Descuento (ESTRENO10)", "Descuento del pedido (ESTRENO10)", "-1,49 €", "Pagado 6,38 €")]
    public void Pdf_wording_has_the_type_the_price_and_the_order_discount_like_the_email(
        string language, string type, string typeName, string discountLabel, string orderDiscountLabel,
        string discountAmount, string paid)
    {
        var line = new TicketLine(Guid.CreateVersion7(), "B", 1, "SL1.1.sig", TicketStatus.Valid, typeName, 6.38m);
        var doc = new TicketDocument(
            Guid.NewGuid(), language, "a@b.c", "A film", "Hall 1",
            new DateTimeOffset(2026, 12, 4, 21, 0, 0, TimeSpan.FromHours(1)), [line], 1.49m, "ESTRENO10");

        var labels = Seatline.Api.Emails.TicketEmailRenderer.Labels(doc);
        var bytes = TicketPdf.Render(doc);

        Assert.Equal(type, labels.Type);
        Assert.Equal(discountLabel, labels.DiscountLabel);
        Assert.Equal(discountAmount, labels.DiscountAmount);
        Assert.True(IsPdf(bytes));
        Assert.Equal(1, PageCount(bytes));
        var text = PdfText(bytes);
        Assert.Equal(orderDiscountLabel, labels.OrderDiscountLabel);
        Assert.Contains($"{type}: {typeName}", text, StringComparison.Ordinal);
        Assert.Contains(paid, text, StringComparison.Ordinal);
        Assert.Contains($"{orderDiscountLabel}: {discountAmount}", text, StringComparison.Ordinal);
        var plain = doc with { Discount = 0m, CouponCode = null };
        Assert.Null(Seatline.Api.Emails.TicketEmailRenderer.Labels(plain).DiscountLabel);
        Assert.Null(Seatline.Api.Emails.TicketEmailRenderer.Labels(plain).OrderDiscountLabel);
        var plainText = PdfText(TicketPdf.Render(plain));
        Assert.Contains($"{type}: {typeName}", plainText, StringComparison.Ordinal);
        Assert.Contains(paid, plainText, StringComparison.Ordinal);
        Assert.DoesNotContain(orderDiscountLabel, plainText, StringComparison.Ordinal);
    }
}
