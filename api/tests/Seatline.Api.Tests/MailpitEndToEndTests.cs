using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Catalog;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>The only test that talks to a real SMTP server: Mailpit in a container, read back through its HTTP API.</summary>
[Collection(ApiCollection.Name)]
public sealed class MailpitEndToEndTests(SeatlineApiFactory factory) : IAsyncLifetime
{
    private const int SmtpPort = 1025;
    private const int HttpPort = 8025;

    private readonly IContainer _mailpit = new ContainerBuilder("axllent/mailpit:v1.34.0")
        .WithPortBinding(SmtpPort, true)
        .WithPortBinding(HttpPort, true)
        .WithWaitStrategy(Wait.ForUnixContainer()
            .UntilInternalTcpPortIsAvailable(SmtpPort)
            .UntilHttpRequestIsSucceeded(request => request.ForPort(HttpPort).ForPath("/api/v1/messages")))
        .Build();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _mailpit.StartAsync(Ct);

    public async ValueTask DisposeAsync() => await _mailpit.DisposeAsync();

    [Fact]
    public async Task Paid_order_email_reaches_a_real_smtp_server()
    {
        // Same isolation as EmailSenderTests: only rows stamped with this clock are due.
        var clock = new FakeTimeProvider(EmailSenderTests.NextEpoch(new DateTimeOffset(2010, 1, 1, 12, 0, 0, TimeSpan.Zero)));
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Email:Enabled", "true");
            builder.UseSetting("Smtp:Host", _mailpit.Hostname);
            builder.UseSetting("Smtp:Port", _mailpit.GetMappedPublicPort(SmtpPort).ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
            });
        });
        Assert.IsType<MailKitSmtpSender>(host.Services.GetRequiredService<ISmtpSender>());

        // A customer buys two seats (checkout through the main host, so the sign-in is valid on the real clock).
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var seats = new[] { HallLayout.SeatId("F", 3), HallLayout.SeatId("F", 4) };
        var holdResponse = await users[0].Client.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest(seats), Ct);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await users[0].Client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(OrderStatus.Paid, await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        }

        var worker = host.Services.GetServices<IHostedService>().OfType<EmailOutboxSender>().Single();
        Assert.Equal(1, await worker.SendDueAsync(Ct));

        var row = await factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking().SingleAsync(e => e.OrderId == orderId, Ct));
        Assert.Equal(OutgoingEmailStatus.Sent, row.Status);

        using var mailpit = new HttpClient
        {
            BaseAddress = new UriBuilder("http", _mailpit.Hostname, _mailpit.GetMappedPublicPort(HttpPort)).Uri,
        };
        using var list = JsonDocument.Parse(await mailpit.GetStringAsync("/api/v1/messages", Ct));
        var summary = Assert.Single(list.RootElement.GetProperty("messages").EnumerateArray());
        Assert.Equal(row.To, Assert.Single(summary.GetProperty("To").EnumerateArray()).GetProperty("Address").GetString());
        Assert.Equal(row.Subject, summary.GetProperty("Subject").GetString());

        var response = await mailpit.GetAsync($"/api/v1/message/{summary.GetProperty("ID").GetString()}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var message = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var attachment = Assert.Single(message.RootElement.GetProperty("Attachments").EnumerateArray());
        Assert.Equal(TicketPdf.FileName(orderId), attachment.GetProperty("FileName").GetString());
        Assert.Equal("application/pdf", attachment.GetProperty("ContentType").GetString());
        Assert.Equal(2, message.RootElement.GetProperty("Inline").GetArrayLength());
        Assert.Equal("Seatline", message.RootElement.GetProperty("From").GetProperty("Name").GetString());
    }
}
