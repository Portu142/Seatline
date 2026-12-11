using System.Globalization;
using System.Text;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

/// <summary>
/// What one refund record tells the customer: its reason, the money that goes back and whether other seats of the
/// order stay valid (the refund did not close the order).
/// </summary>
/// <param name="Reason">
/// <see cref="RefundReasons.CustomerCancelled"/>, <see cref="RefundReasons.BoxOfficeCancelled"/> or
/// <see cref="RefundReasons.ScreeningCancelled"/>; any other reason makes the renderer throw
/// <see cref="ArgumentOutOfRangeException"/> (no other reason sends a cancellation email).
/// </param>
public sealed record CancellationNotice(string Reason, decimal Amount, bool SeatsRemain);

/// <summary>Turns one refund's <see cref="TicketDocument"/> (only the seats that refund cancelled) into the cancellation notice.</summary>
public interface ICancellationEmailRenderer
{
    RenderedEmail Render(TicketDocument doc, CancellationNotice notice);
}

/// <summary>
/// The cancellation email in the order's language (en | es): what was cancelled, why, and how much goes back to the
/// card. No QR codes and no PDF, since the tickets are void. Pure CPU, every value from the database is HTML-encoded.
/// </summary>
public sealed class CancellationEmailRenderer : ICancellationEmailRenderer
{
    private const string Paper = "#edf1ec";
    private const string Ink = "#1c2754";
    private const string InkSoft = "#566083";
    private const string TicketYellow = "#f3c53a";
    private const string Font = "Archivo, 'Helvetica Neue', Arial, sans-serif";

    private sealed record Copy(
        Func<string, string> Subject,
        Func<string, string> PartialSubject,
        string Heading,
        string PartialHeading,
        string CustomerReason,
        string PartialCustomerReason,
        string BoxOfficeReason,
        string PartialBoxOfficeReason,
        string SeatsRemain,
        string ScreeningReason,
        string Refunded,
        string RefundNote,
        string SeatWord);

    private static readonly Copy English = new(
        Subject: title => $"Purchase cancelled: {title}",
        PartialSubject: title => $"Seats cancelled: {title}",
        Heading: "Your purchase has been cancelled",
        PartialHeading: "Some seats of your purchase have been cancelled",
        CustomerReason: "You cancelled this purchase.",
        PartialCustomerReason: "You cancelled these seats.",
        BoxOfficeReason: "The box office cancelled this purchase.",
        PartialBoxOfficeReason: "The box office cancelled these seats.",
        SeatsRemain: "Your other seats are still valid.",
        ScreeningReason: "The cinema cancelled this screening.",
        Refunded: "Refunded",
        RefundNote: "The money goes back to the card you paid with.",
        SeatWord: "seat");

    private static readonly Copy Spanish = new(
        Subject: title => $"Compra cancelada: {title}",
        PartialSubject: title => $"Butacas canceladas: {title}",
        Heading: "Tu compra se ha cancelado",
        PartialHeading: "Se han cancelado butacas de tu compra",
        CustomerReason: "Has cancelado esta compra.",
        PartialCustomerReason: "Has cancelado estas butacas.",
        BoxOfficeReason: "La taquilla ha anulado esta compra.",
        PartialBoxOfficeReason: "La taquilla ha anulado estas butacas.",
        SeatsRemain: "Tus otras butacas siguen siendo válidas.",
        ScreeningReason: "El cine ha cancelado esta sesión.",
        Refunded: "Reembolsado",
        RefundNote: "El dinero vuelve a la tarjeta con la que pagaste.",
        SeatWord: "butaca");

    public RenderedEmail Render(TicketDocument doc, CancellationNotice notice)
    {
        var copy = doc.Language == OrderLanguages.Spanish ? Spanish : English;
        var partial = notice.SeatsRemain;
        var reason = notice.Reason switch
        {
            RefundReasons.CustomerCancelled => partial ? copy.PartialCustomerReason : copy.CustomerReason,
            RefundReasons.BoxOfficeCancelled => partial ? copy.PartialBoxOfficeReason : copy.BoxOfficeReason,
            RefundReasons.ScreeningCancelled => copy.ScreeningReason,
            _ => throw new ArgumentOutOfRangeException(
                nameof(notice),
                notice.Reason,
                "Only customer, box office and screening cancellations send an email."),
        };

        var labels = TicketEmailRenderer.Labels(doc);
        var when = $"{labels.Date} · {labels.Time} · {labels.Hall}";
        var order = $"{labels.Order} {labels.OrderNumber}";
        var seats = doc.Tickets
            .Select(t => $"{labels.Row} {t.Row}, {copy.SeatWord} {t.Number} · {t.TicketTypeName}")
            .ToList();
        var refunded = $"{copy.Refunded}: {TicketEmailRenderer.Price(doc, notice.Amount)}";
        var heading = partial ? copy.PartialHeading : copy.Heading;
        var remain = partial ? copy.SeatsRemain : null;
        var subject = partial ? copy.PartialSubject(doc.MovieTitle) : copy.Subject(doc.MovieTitle);

        return new RenderedEmail(
            subject,
            Html(doc, copy, subject, heading, reason, remain, when, order, seats, refunded),
            Text(doc, copy, heading, reason, remain, when, order, seats, refunded));
    }

    private static string Html(
        TicketDocument doc, Copy copy, string subject, string heading, string reason, string? remain, string when,
        string order, List<string> seats, string refunded)
    {
        var e = TicketEmailRenderer.E;
        var html = new StringBuilder();
        html.Append(CultureInfo.InvariantCulture, $"""
            <!doctype html>
            <html lang="{e(doc.Language)}">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{e(subject)}</title></head>
            <body style="margin:0;padding:0;background:{Paper};color:{Ink};font-family:{Font};">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:{Paper};">
            <tr><td align="center" style="padding:24px 16px;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:560px;">
            <tr><td style="font-size:14px;font-weight:700;letter-spacing:0.08em;text-transform:uppercase;padding-bottom:16px;">Seatline</td></tr>
            <tr><td style="font-size:26px;font-weight:800;line-height:1.2;padding-bottom:8px;">{e(heading)}</td></tr>
            <tr><td style="font-size:16px;line-height:1.5;color:{InkSoft};padding-bottom:{(remain is null ? 20 : 4)}px;">{e(reason)}</td></tr>
            {(remain is null ? "" : $"<tr><td style=\"font-size:16px;line-height:1.5;color:{InkSoft};padding-bottom:20px;\">{e(remain)}</td></tr>")}
            <tr><td style="border-top:4px solid {TicketYellow};padding:16px 0;">
            <div style="font-size:22px;font-weight:800;line-height:1.25;">{e(doc.MovieTitle)}</div>
            <div style="font-size:16px;line-height:1.5;padding-top:4px;">{e(when)}</div>
            <div style="font-size:14px;line-height:1.5;color:{InkSoft};">{e(order)}</div>
            </td></tr>

            """);

        foreach (var seat in seats)
        {
            html.Append(CultureInfo.InvariantCulture, $"""
                <tr><td style="font-size:15px;line-height:1.5;padding:4px 0;">{e(seat)}</td></tr>

                """);
        }

        html.Append(CultureInfo.InvariantCulture, $"""
            <tr><td style="font-size:17px;font-weight:800;line-height:1.5;padding-top:12px;">{e(refunded)}</td></tr>
            <tr><td style="font-size:15px;line-height:1.5;color:{InkSoft};padding-top:8px;">{e(copy.RefundNote)}</td></tr>
            </table>
            </td></tr>
            </table>
            </body>
            </html>
            """);
        return html.ToString();
    }

    private static string Text(
        TicketDocument doc, Copy copy, string heading, string reason, string? remain, string when, string order,
        List<string> seats, string refunded)
    {
        var text = new StringBuilder();
        text.AppendLine(heading)
            .AppendLine()
            .AppendLine(reason);
        if (remain is not null)
        {
            text.AppendLine(remain);
        }

        text.AppendLine()
            .AppendLine(doc.MovieTitle)
            .AppendLine(when)
            .AppendLine(order)
            .AppendLine();
        foreach (var seat in seats)
        {
            text.AppendLine($"- {seat}");
        }

        text.AppendLine().AppendLine(refunded).AppendLine(copy.RefundNote);
        return text.ToString();
    }
}
