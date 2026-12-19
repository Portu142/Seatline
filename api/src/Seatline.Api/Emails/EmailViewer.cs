using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

/// <summary>What the in-app email viewers (the customer's and the admin's) show of a stored outbox row.</summary>
public static class EmailViewer
{
    /// <summary>
    /// <paramref name="html"/> with each ticket's <see cref="TicketEmailRenderer.QrPlaceholder"/> replaced by its QR as
    /// a <c>data:image/png;base64</c> URI. Unchanged when the order has no tickets.
    /// </summary>
    public static async Task<string> WithQrImagesAsync(
        string html, Guid orderId, TicketDocuments documents, QrImages qr, CancellationToken ct)
    {
        var document = await documents.LoadAsync(orderId, ct);
        if (document is null)
        {
            return html;
        }

        foreach (var ticket in document.Tickets)
        {
            var image = $"data:image/png;base64,{Convert.ToBase64String(qr.Png(ticket.Code))}";
            html = html.Replace(TicketEmailRenderer.QrPlaceholder(ticket.Id), image, StringComparison.Ordinal);
        }

        return html;
    }
}
