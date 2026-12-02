using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Seatline.Api.Emails;

/// <summary>
/// Sends through the configured SMTP server with MailKit: one connection per message (the outbox sends a handful at a
/// time), authenticating only when a username is configured (TLS: see <see cref="SocketOptionsFor"/>). The whole
/// exchange is bounded by <see cref="EmailRetry.SmtpDeadline"/>. Once the server has accepted the message it counts as sent: closing the
/// connection afterwards is best effort and never fails the send.
/// </summary>
public partial class MailKitSmtpSender(IOptions<SmtpOptions> options, ILogger<MailKitSmtpSender> logger) : ISmtpSender
{
    private const int ImplicitTlsPort = 465;

    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(30);

    public async Task SendAsync(MimeMessage message, CancellationToken ct)
    {
        var smtp = options.Value;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(EmailRetry.SmtpDeadline);
        using var client = CreateClient();
        client.Timeout = (int)OperationTimeout.TotalMilliseconds;

        await client.ConnectAsync(
            smtp.Host,
            smtp.Port,
            SocketOptionsFor(smtp),
            deadline.Token);
        if (!string.IsNullOrEmpty(smtp.Username))
        {
            await client.AuthenticateAsync(smtp.Username, smtp.Password ?? "", deadline.Token);
        }

        await client.SendAsync(new SendRequest(message), deadline.Token);

        // Accepted: from here nothing may turn this into a failure (it would be sent again, and after six such
        // "failures" the order would be refunded although the email arrived). Disposing closes the socket anyway.
        try
        {
            await client.DisconnectAsync(true, CancellationToken.None);
        }
        catch (Exception e)
        {
            LogDisconnectFailed(logger, e);
        }
    }

    /// <summary>
    /// How the connection is secured. <c>UseSsl</c>: implicit TLS on port 465, required STARTTLS on any other port
    /// (587). Without <c>UseSsl</c>: STARTTLS when the server offers it, plain otherwise (Mailpit), unless a username is
    /// set; then STARTTLS is required so credentials never travel in clear.
    /// </summary>
    public static SecureSocketOptions SocketOptionsFor(SmtpOptions smtp)
    {
        if (smtp.UseSsl)
        {
            return smtp.Port == ImplicitTlsPort ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        }

        return string.IsNullOrEmpty(smtp.Username)
            ? SecureSocketOptions.StartTlsWhenAvailable
            : SecureSocketOptions.StartTls;
    }

    /// <summary>The MailKit client for one message. A seam for tests.</summary>
    protected virtual SmtpClient CreateClient() => new();

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Closing the SMTP connection failed after the server had accepted the message; it counts as sent")]
    private static partial void LogDisconnectFailed(ILogger logger, Exception exception);
}
