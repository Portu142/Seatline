using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

public sealed record RenderedEmail(string Subject, string HtmlBody, string TextBody);

/// <summary>Turns a <see cref="TicketDocument"/> into the confirmation email. Swappable so tests can make it fail.</summary>
public interface ITicketEmailRenderer
{
    RenderedEmail Render(TicketDocument doc);
}

/// <summary>
/// The confirmation email in the order's language (en | es). Pure CPU, no I/O, so it can run inside the Paid
/// transaction. Every value from the database is HTML-encoded. The HTML has one <see cref="QrPlaceholder"/> per ticket
/// as the <c>src</c> of that ticket's QR image: the sender swaps it for a <c>cid:</c> reference, the viewer for a
/// <c>data:</c> URI. The PDF with every ticket travels as an attachment.
/// </summary>
public sealed partial class TicketEmailRenderer : ITicketEmailRenderer
{
    private const string Paper = "#edf1ec";
    private const string Ink = "#1c2754";
    private const string InkSoft = "#566083";
    private const string TicketYellow = "#f3c53a";
    private const string Font = "Archivo, 'Helvetica Neue', Arial, sans-serif";

    private sealed record Copy(
        Func<string, string> Subject,
        string Heading,
        string Intro,
        Func<string, string> HallName,
        string Row,
        string Seat,
        string Type,
        string DiscountLabel,
        string OrderDiscountLabel,
        string Paid,
        string TotalPaid,
        Func<decimal, string> Price,
        Func<decimal, string> Money,
        string QrAlt,
        string Show,
        string Pdf,
        string Order,
        string[] Days,
        string[] Months,
        Func<DateTimeOffset, string[], string[], string> Date);

    private static readonly Copy English = new(
        Subject: title => $"Your tickets for {title}",
        Heading: "Your tickets are ready",
        Intro: "Thanks for booking with Seatline. Here are your tickets, one QR code per seat.",
        HallName: name => name,
        Row: "Row",
        Seat: "Seat",
        Type: "Type",
        DiscountLabel: "Discount",
        OrderDiscountLabel: "Order discount",
        Paid: "Paid",
        TotalPaid: "Total paid",
        Price: amount => $"€{amount.ToString("0.00", CultureInfo.InvariantCulture)}",
        Money: amount => $"-€{amount.ToString("0.00", CultureInfo.InvariantCulture)}",
        QrAlt: "QR code of the ticket for",
        Show: "Show the QR code of each seat at the door. Each code can be used once.",
        Pdf: "All your tickets are also in the attached PDF.",
        Order: "Order",
        Days: ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"],
        Months:
        [
            "January", "February", "March", "April", "May", "June",
            "July", "August", "September", "October", "November", "December",
        ],
        Date: (d, days, months) => $"{days[(int)d.DayOfWeek]} {d.Day} {months[d.Month - 1]} {d.Year}");

    private static readonly Copy Spanish = new(
        Subject: title => $"Tus entradas para {title}",
        Heading: "Tus entradas están listas",
        Intro: "Gracias por reservar en Seatline. Aquí tienes tus entradas, un código QR por butaca.",
        HallName: name => HallPrefix().Replace(name, "Sala"),
        Row: "Fila",
        Seat: "Butaca",
        Type: "Tipo",
        DiscountLabel: "Descuento",
        OrderDiscountLabel: "Descuento del pedido",
        Paid: "Pagado",
        TotalPaid: "Total pagado",
        Price: amount => $"{amount.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',')} €",
        Money: amount => $"-{amount.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',')} €",
        QrAlt: "Código QR de la entrada de",
        Show: "Enseña en la puerta el código QR de cada butaca. Cada código sirve una sola vez.",
        Pdf: "También tienes todas tus entradas en el PDF adjunto.",
        Order: "Pedido",
        Days: ["domingo", "lunes", "martes", "miércoles", "jueves", "viernes", "sábado"],
        Months:
        [
            "enero", "febrero", "marzo", "abril", "mayo", "junio",
            "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre",
        ],
        Date: (d, days, months) => $"{days[(int)d.DayOfWeek]} {d.Day} de {months[d.Month - 1]} de {d.Year}");

    /// <summary>Marks where the QR image of a ticket goes in the stored HTML: <c>{{qr:{ticketId:N}}}</c>.</summary>
    public static string QrPlaceholder(Guid ticketId) => $"{{{{qr:{ticketId:N}}}}}";

    /// <summary>
    /// The order's show details worded as the email words them, so the PDF says the same thing: long date, time,
    /// localized hall name, the order number and the words for "Order", "Row", "Seat" and "Type". With a coupon,
    /// <see cref="ShowLabels.DiscountLabel"/> ("Discount (CODE)") and <see cref="ShowLabels.DiscountAmount"/> (like "-€1.49" or
    /// "-1,49 €") say what it took off; both are null without one. <see cref="ShowLabels.OrderDiscountLabel"/>
    /// ("Order discount (CODE)") is the PDF's wording, where each page shows one ticket of the order.
    /// <see cref="ShowLabels.Paid"/> ("Paid") precedes each ticket's price, <see cref="ShowLabels.TotalPaid"/> and
    /// <see cref="ShowLabels.Total"/> (the sum of the tickets' paid prices, which is the order's amount) close the email.
    /// </summary>
    public sealed record ShowLabels(
        string Date,
        string Time,
        string Hall,
        string OrderNumber,
        string Order,
        string Row,
        string Seat,
        string Type,
        string? DiscountLabel,
        string? DiscountAmount,
        string? OrderDiscountLabel,
        string Paid,
        string TotalPaid,
        string Total);

    /// <summary>An amount the way the document's language writes it: "€6.38" or "6,38 €".</summary>
    public static string Price(TicketDocument doc, decimal amount) =>
        (doc.Language == OrderLanguages.Spanish ? Spanish : English).Price(amount);

    /// <summary>
    /// The long date and the time of an instant already expressed in cinema time, worded in <paramref name="language"/>
    /// the way <see cref="Labels"/> words the screening's own start.
    /// </summary>
    internal static (string Date, string Time) When(string language, DateTimeOffset local)
    {
        var copy = language == OrderLanguages.Spanish ? Spanish : English;
        return (copy.Date(local, copy.Days, copy.Months), local.ToString("HH:mm", CultureInfo.InvariantCulture));
    }

    public static ShowLabels Labels(TicketDocument doc)
    {
        // The API runs with invariant globalization, so day and month names come from the copy, not a culture.
        var copy = doc.Language == OrderLanguages.Spanish ? Spanish : English;
        var hasCoupon = !string.IsNullOrEmpty(doc.CouponCode);
        return new ShowLabels(
            copy.Date(doc.StartsAtLocal, copy.Days, copy.Months),
            doc.StartsAtLocal.ToString("HH:mm", CultureInfo.InvariantCulture),
            copy.HallName(doc.HallName),
            OrderNumber(doc.OrderId),
            copy.Order,
            copy.Row,
            copy.Seat,
            copy.Type,
            hasCoupon ? $"{copy.DiscountLabel} ({doc.CouponCode})" : null,
            hasCoupon ? copy.Money(doc.Discount) : null,
            hasCoupon ? $"{copy.OrderDiscountLabel} ({doc.CouponCode})" : null,
            copy.Paid,
            copy.TotalPaid,
            copy.Price(doc.Tickets.Sum(t => t.Price)));
    }

    public RenderedEmail Render(TicketDocument doc)
    {
        var copy = doc.Language == OrderLanguages.Spanish ? Spanish : English;
        var labels = Labels(doc);
        var (date, time, hall, orderNumber) = (labels.Date, labels.Time, labels.Hall, labels.OrderNumber);

        return new RenderedEmail(
            copy.Subject(doc.MovieTitle),
            Html(doc, copy, date, time, hall, orderNumber),
            Text(doc, copy, date, time, hall, orderNumber));
    }

    internal static string OrderNumber(Guid orderId) => OrderCode.For(orderId);

    /// <summary>
    /// Encodes the five characters that matter in HTML text and quoted attributes. Unlike WebUtility.HtmlEncode it
    /// keeps accented letters readable in the stored HTML (the document is UTF-8).
    /// </summary>
    internal static string E(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal) // first, so the entities below are not encoded twice
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal)
        .Replace("'", "&#39;", StringComparison.Ordinal);

    private static string Html(TicketDocument doc, Copy copy, string date, string time, string hall, string orderNumber)
    {
        var html = new StringBuilder();
        html.Append(CultureInfo.InvariantCulture, $"""
            <!doctype html>
            <html lang="{E(doc.Language)}">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{E(copy.Subject(doc.MovieTitle))}</title></head>
            <body style="margin:0;padding:0;background:{Paper};color:{Ink};font-family:{Font};">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:{Paper};">
            <tr><td align="center" style="padding:24px 16px;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:560px;">
            <tr><td style="font-size:14px;font-weight:700;letter-spacing:0.08em;text-transform:uppercase;padding-bottom:16px;">Seatline</td></tr>
            <tr><td style="font-size:26px;font-weight:800;line-height:1.2;padding-bottom:8px;">{E(copy.Heading)}</td></tr>
            <tr><td style="font-size:16px;line-height:1.5;color:{InkSoft};padding-bottom:20px;">{E(copy.Intro)}</td></tr>
            <tr><td style="border-top:4px solid {TicketYellow};padding:16px 0;">
            <div style="font-size:22px;font-weight:800;line-height:1.25;">{E(doc.MovieTitle)}</div>
            <div style="font-size:16px;line-height:1.5;padding-top:4px;">{E(date)} · {E(time)} · {E(hall)}</div>
            <div style="font-size:14px;line-height:1.5;color:{InkSoft};">{E(copy.Order)} {E(orderNumber)}</div>
            </td></tr>

            """);

        foreach (var ticket in doc.Tickets)
        {
            var seat = $"{copy.Row} {ticket.Row} · {copy.Seat} {ticket.Number}";
            html.Append(CultureInfo.InvariantCulture, $"""
                <tr><td style="padding:8px 0;">
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#ffffff;border:2px solid {Ink};border-radius:12px;">
                <tr><td align="center" style="padding:16px 12px 8px;font-size:20px;font-weight:800;text-align:center;"><span style="background:{TicketYellow};padding:2px 8px;border-radius:4px;">{E(seat)}</span></td></tr>
                <tr><td align="center" style="padding:0 12px 8px;font-size:14px;color:{InkSoft};text-align:center;">{E($"{copy.Type}: {ticket.TicketTypeName} · {copy.Paid} {copy.Price(ticket.Price)}")}</td></tr>
                <tr><td align="center" style="padding:0 12px 16px;text-align:center;"><img src="{QrPlaceholder(ticket.Id)}" width="160" height="160" alt="{E($"{copy.QrAlt} {seat}")}" style="display:block;margin:0 auto;width:160px;max-width:100%;height:auto;"></td></tr>
                </table>
                </td></tr>

                """);
        }

        var labels = Labels(doc);
        if (labels.DiscountLabel is not null)
        {
            html.Append(CultureInfo.InvariantCulture, $"""
                <tr><td style="font-size:15px;line-height:1.5;padding-top:8px;">{E($"{labels.DiscountLabel}: {labels.DiscountAmount}")}</td></tr>

                """);
        }

        html.Append(CultureInfo.InvariantCulture, $"""
            <tr><td style="font-size:17px;font-weight:800;line-height:1.5;padding-top:8px;">{E($"{labels.TotalPaid}: {labels.Total}")}</td></tr>
            <tr><td style="font-size:15px;line-height:1.5;padding-top:16px;">{E(copy.Show)}</td></tr>
            <tr><td style="font-size:15px;line-height:1.5;color:{InkSoft};padding-top:8px;">{E(copy.Pdf)}</td></tr>
            </table>
            </td></tr>
            </table>
            </body>
            </html>
            """);
        return html.ToString();
    }

    private static string Text(TicketDocument doc, Copy copy, string date, string time, string hall, string orderNumber)
    {
        var text = new StringBuilder();
        text.AppendLine(copy.Heading)
            .AppendLine()
            .AppendLine(copy.Intro)
            .AppendLine()
            .AppendLine(doc.MovieTitle)
            .AppendLine(CultureInfo.InvariantCulture, $"{date} · {time} · {hall}")
            .AppendLine(CultureInfo.InvariantCulture, $"{copy.Order} {orderNumber}")
            .AppendLine();
        foreach (var ticket in doc.Tickets)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- {copy.Row} {ticket.Row} · {copy.Seat} {ticket.Number} · {copy.Type}: {ticket.TicketTypeName} · {copy.Paid} {copy.Price(ticket.Price)}");
        }

        var labels = Labels(doc);
        if (labels.DiscountLabel is not null)
        {
            text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"{labels.DiscountLabel}: {labels.DiscountAmount}");
        }

        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"{labels.TotalPaid}: {labels.Total}");

        text.AppendLine()
            .AppendLine(copy.Show)
            .AppendLine(copy.Pdf);
        return text.ToString();
    }

    [GeneratedRegex(@"^Hall\b")]
    private static partial Regex HallPrefix();
}
