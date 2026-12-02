using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Seatline.Api.Emails;

/// <summary>
/// Sends through the configured SMTP server with MailKit: one connection per message (the outbox sends a handful at a
/// time), authenticating only when a username is configured. The whole exchange is bounded by
/// <see cref="EmailRetry.SmtpDeadline"/>. Once the server has accepted the message it counts as sent: closing the
/// connection afterwards is best effort and never fails the send.
/// </summary>
public partial class MailKitSmtpSender(IOptions<SmtpOptions> options, ILogger<MailKitSmtpSender> logger) : ISmtpSender
{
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
            smtp.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable,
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

    /// <summary>The MailKit client for one message. A seam for tests.</summary>
    protected virtual SmtpClient CreateClient() => new();

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Closing the SMTP connection failed after the server had accepted the message; it counts as sent")]
    private static partial void LogDisconnectFailed(ILogger logger, Exception exception);
}
