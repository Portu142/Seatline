using MimeKit;

namespace Seatline.Api.Emails;

/// <summary>Hands a message to the SMTP server. Returns once the server accepted it; throws otherwise.</summary>
public interface ISmtpSender
{
    Task SendAsync(MimeMessage message, CancellationToken ct);
}
