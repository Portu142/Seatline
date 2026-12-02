using MailKit.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Seatline.Api.Emails;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class EmailConfigurationTests(SeatlineApiFactory factory)
{
    [Theory]
    [InlineData(true, 465, null, SecureSocketOptions.SslOnConnect)]
    [InlineData(true, 587, null, SecureSocketOptions.StartTls)]
    [InlineData(true, 587, "resend", SecureSocketOptions.StartTls)]
    [InlineData(true, 2525, "user", SecureSocketOptions.StartTls)]
    [InlineData(false, 1025, null, SecureSocketOptions.StartTlsWhenAvailable)]
    [InlineData(false, 1025, "", SecureSocketOptions.StartTlsWhenAvailable)]
    [InlineData(false, 587, "user", SecureSocketOptions.StartTls)]
    [InlineData(false, 25, "user", SecureSocketOptions.StartTls)]
    public void Smtp_socket_options_follow_UseSsl_port_and_credentials(
        bool useSsl, int port, string? username, SecureSocketOptions expected)
    {
        var smtp = new SmtpOptions { Host = "smtp.test", Port = port, UseSsl = useSsl, Username = username };

        Assert.Equal(expected, MailKitSmtpSender.SocketOptionsFor(smtp));
    }

    [Fact]
    public void Empty_sender_address_is_fine_while_sending_is_off()
    {
        using var host = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Email:Enabled", "false");
            b.UseSetting("Email:From", "");
        });
        using var client = host.CreateClient(); // the API starts

        Assert.Equal("", host.Services.GetRequiredService<IOptions<EmailOptions>>().Value.From);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-address")]
    public void Sending_on_requires_a_valid_sender_address(string from)
    {
        using var broken = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Email:Enabled", "true");
            b.UseSetting("Smtp:Host", "smtp.test");
            b.UseSetting("Email:From", from);
        });

        var ex = Assert.ThrowsAny<Exception>(() => broken.CreateClient());
        Assert.Contains("Email:From", ex.ToString());
    }

    [Fact]
    public void Default_sender_address_is_kept()
    {
        Assert.Equal("tickets@seatline.dev", new EmailOptions().From);
    }
}
