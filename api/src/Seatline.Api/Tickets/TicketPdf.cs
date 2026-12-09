using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Seatline.Api.Emails;
using Seatline.Api.Payments;

namespace Seatline.Api.Tickets;

/// <summary>
/// Draws an order's tickets as a printable PDF: one A6 page per ticket with the movie, date and time, hall, row and
/// seat, its ticket type (and the coupon's discount, if any), a large QR code and the order number, in the Seatline identity (paper, ink, ticket yellow). The wording and
/// the date format are the email's (<see cref="TicketEmailRenderer.Labels"/>), so both agree. Pure CPU, no I/O.
/// Uses QuestPDF's bundled default font (Lato): the web's Archivo ships only as woff2, which QuestPDF cannot embed.
/// </summary>
public static class TicketPdf
{
    private const string Paper = "#EDF1EC";
    private const string Ink = "#1C2754";
    private const string InkSoft = "#566083";
    private const string TicketYellow = "#F3C53A";

    private static readonly QrImages Qr = new();

    // Also declared at startup (Program.cs); repeating it here keeps the class usable on its own, e.g. in unit tests.
    static TicketPdf() => QuestPDF.Settings.License = LicenseType.Community;

    /// <summary>The attachment and download name: <c>seatline-tickets-{first 8 hex chars of the order id}.pdf</c>.</summary>
    public static string FileName(Guid orderId) => $"seatline-tickets-{orderId.ToString("N")[..8]}.pdf";

    /// <summary>The PDF of every ticket of the document, in the document's language. Same content for the same document.</summary>
    public static byte[] Render(TicketDocument doc)
    {
        var labels = TicketEmailRenderer.Labels(doc);
        var show = doc.Language == OrderLanguages.Spanish
            ? "Enseña este código QR en la puerta. Sirve una sola vez."
            : "Show this QR code at the door. It can be used once.";

        return Document.Create(container =>
        {
            foreach (var ticket in doc.Tickets)
            {
                var qr = Qr.Png(ticket.Code);
                container.Page(page =>
                {
                    page.Size(PageSizes.A6);
                    page.Margin(14);
                    page.PageColor(Paper);
                    page.DefaultTextStyle(x => x.FontColor(Ink).FontSize(10));

                    page.Content().Border(1.5f).BorderColor(Ink).Background(Colors.White).Column(column =>
                    {
                        column.Item().Background(TicketYellow).Padding(10)
                            .Text("SEATLINE").FontSize(10).Bold().LetterSpacing(0.15f);

                        column.Item().Padding(12).Column(body =>
                        {
                            body.Spacing(4);
                            body.Item().Text(doc.MovieTitle).FontSize(18).ExtraBold().ClampLines(3);
                            body.Item().Text($"{labels.Date} · {labels.Time}").FontSize(11);
                            body.Item().Text(labels.Hall).FontSize(11);
                            body.Item().PaddingTop(6).Text($"{labels.Row} {ticket.Row} · {labels.Seat} {ticket.Number}")
                                .FontSize(16).Bold();
                            body.Item().Text($"{labels.Type}: {ticket.TicketTypeName}").FontSize(11).ClampLines(2);
                            if (labels.DiscountLabel is not null)
                            {
                                body.Item().Text($"{labels.DiscountLabel}: {labels.DiscountAmount}")
                                    .FontSize(9).FontColor(InkSoft);
                            }
                        });

                        column.Item().PaddingHorizontal(12).LineHorizontal(1).LineColor(InkSoft);

                        column.Item().AlignCenter().PaddingVertical(10).Width(125).Image(qr);

                        column.Item().PaddingHorizontal(12).AlignCenter()
                            .Text(show).FontSize(8).FontColor(InkSoft);
                        column.Item().PaddingTop(2).PaddingBottom(10).AlignCenter()
                            .Text($"{labels.Order} {labels.OrderNumber}").FontSize(9).SemiBold();
                    });
                });
            }
        }).GeneratePdf();
    }
}
