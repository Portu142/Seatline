using Microsoft.Extensions.Options;
using MimeKit;
using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

/// <summary>
/// Turns a rendered outbox row into the MIME message that is sent: plain text and HTML alternatives, each ticket's QR
/// as an inline PNG the HTML references by <c>cid:</c> (in place of its <see cref="TicketEmailRenderer.QrPlaceholder"/>),
/// and the tickets PDF attached as <see cref="TicketPdf.FileName"/>.
/// </summary>
public sealed class TicketEmailMessageBuilder(IOptions<EmailOptions> options, QrImages qr)
{
    public MimeMessage Build(OutgoingEmail email, TicketDocument doc, byte[] pdf)
    {
        EnsureRendered(email);

        var body = new BodyBuilder { TextBody = email.TextBody };
        var html = email.HtmlBody!;
        foreach (var ticket in doc.Tickets)
        {
            var image = body.LinkedResources.Add(
                $"ticket-{ticket.Row}{ticket.Number}.png", qr.Png(ticket.Code), new ContentType("image", "png"));
            image.ContentId = $"qr-{ticket.Id:N}@seatline";
            html = html.Replace(
                TicketEmailRenderer.QrPlaceholder(ticket.Id), $"cid:{image.ContentId}", StringComparison.Ordinal);
        }

        body.HtmlBody = html;
        body.Attachments.Add(TicketPdf.FileName(doc.OrderId), pdf, new ContentType("application", "pdf"));
        return Message(email, body);
    }

    /// <summary>A cancellation notice: plain text and HTML only, no QR images and no PDF (the tickets are void).</summary>
    public MimeMessage BuildCancellation(OutgoingEmail email)
    {
        EnsureRendered(email);
        return Message(email, new BodyBuilder { TextBody = email.TextBody, HtmlBody = email.HtmlBody });
    }

    private static void EnsureRendered(OutgoingEmail email)
    {
        if (email.Subject is null || email.HtmlBody is null || email.TextBody is null)
        {
            throw new InvalidOperationException($"The email of order {email.OrderId} has not been rendered.");
        }
    }

    private MimeMessage Message(OutgoingEmail email, BodyBuilder body)
    {
        var message = new MimeMessage
        {
            Subject = email.Subject!, // checked by EnsureRendered
            Body = body.ToMessageBody(),
        };
        message.From.Add(new MailboxAddress(options.Value.FromName, options.Value.From));
        message.To.Add(MailboxAddress.Parse(email.To));
        return message;
    }
}
