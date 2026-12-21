using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

/// <summary>Turns an order's <see cref="TicketDocument"/> and the time the customer last heard of into the time-change notice.</summary>
public interface IRescheduleEmailRenderer
{
    /// <param name="doc">The order after the move: <see cref="TicketDocument.StartsAtLocal"/> is the new time.</param>
    /// <param name="previousStartsAt">The time the customer last heard of.</param>
    RenderedEmail Render(TicketDocument doc, DateTimeOffset previousStartsAt);
}

/// <summary>
/// The time-change notice in the order's language (en | es): the previous and the new time in cinema time, the hall,
/// the live tickets with their QR codes (one <see cref="TicketEmailRenderer.QrPlaceholder"/> each) and what the
/// customer can do: an online order may still cancel for a full refund until the new start minus the cancellation
/// window, with a link to the order; a counter order is sent to the box office. Pure CPU, every value from the
/// database is HTML-encoded.
/// </summary>
public sealed class RescheduleEmailRenderer(
    IOptions<WebOptions> web,
    IOptions<CancellationOptions> cancellation,
    IOptions<ScreeningOptions> screenings) : IRescheduleEmailRenderer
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
        string Previous,
        string Now,
        Func<string, string> CancelOnline,
        string ViewOrder,
        string CounterAdvice,
        string Show);

    private static readonly Copy English = new(
        Subject: title => $"Your screening of {title} has a new time",
        Heading: "Your screening has a new time",
        Intro: "We have moved this screening. Your tickets stay valid; they are below.",
        Previous: "Previous time",
        Now: "New time",
        CancelOnline: until => $"You can cancel online for a full refund until {until}.",
        ViewOrder: "View your order",
        CounterAdvice: "Ask at the box office if this time does not suit you.",
        Show: "Show the QR code of each seat at the door. Each code can be used once.");

    private static readonly Copy Spanish = new(
        Subject: title => $"Tu sesión de {title} cambia de hora",
        Heading: "Tu sesión cambia de hora",
        Intro: "Hemos cambiado la hora de esta sesión. Tus entradas siguen siendo válidas; las tienes abajo.",
        Previous: "Hora anterior",
        Now: "Nueva hora",
        CancelOnline: until => $"Puedes anular la compra en línea y recuperar todo el dinero hasta el {until}.",
        ViewOrder: "Ver tu pedido",
        CounterAdvice: "Si la nueva hora no te viene bien, pregunta en taquilla.",
        Show: "Enseña en la puerta el código QR de cada butaca. Cada código sirve una sola vez.");

    public RenderedEmail Render(TicketDocument doc, DateTimeOffset previousStartsAt)
    {
        var copy = doc.Language == OrderLanguages.Spanish ? Spanish : English;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(screenings.Value.TimeZone);
        var labels = TicketEmailRenderer.Labels(doc);
        var (previousDate, previousTime) = TicketEmailRenderer.When(doc.Language, TimeZoneInfo.ConvertTime(previousStartsAt, zone));
        var previous = $"{previousDate} · {previousTime}";
        var now = $"{labels.Date} · {labels.Time}";
        var advice = doc.IsCounter
            ? copy.CounterAdvice
            : copy.CancelOnline(UntilText(doc, zone));
        var link = doc.IsCounter ? null : $"{web.Value.BaseUrl.TrimEnd('/')}/orders/{doc.OrderId}";
        var tickets = doc.Tickets.Where(t => t.Status != TicketStatus.Cancelled).ToList();
        var subject = copy.Subject(doc.MovieTitle);

        return new RenderedEmail(
            subject,
            Html(doc, copy, labels, subject, previous, now, advice, link, tickets),
            Text(doc, copy, labels, previous, now, advice, link, tickets));
    }

    /// <summary>The last moment an online customer may cancel (new start minus the window), in cinema time.</summary>
    private string UntilText(TicketDocument doc, TimeZoneInfo zone)
    {
        var deadline = TimeZoneInfo.ConvertTime(doc.StartsAtLocal - cancellation.Value.Window, zone);
        var (date, time) = TicketEmailRenderer.When(doc.Language, deadline);
        return $"{date}, {time}";
    }

    private static string Html(
        TicketDocument doc, Copy copy, TicketEmailRenderer.ShowLabels labels, string subject, string previous,
        string now, string advice, string? link, List<TicketLine> tickets)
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
            <tr><td style="font-size:26px;font-weight:800;line-height:1.2;padding-bottom:8px;">{e(copy.Heading)}</td></tr>
            <tr><td style="font-size:16px;line-height:1.5;color:{InkSoft};padding-bottom:20px;">{e(copy.Intro)}</td></tr>
            <tr><td style="border-top:4px solid {TicketYellow};padding:16px 0;">
            <div style="font-size:22px;font-weight:800;line-height:1.25;">{e(doc.MovieTitle)}</div>
            <div style="font-size:15px;line-height:1.5;color:{InkSoft};padding-top:4px;">{e(copy.Previous)}: <s>{e(previous)}</s></div>
            <div style="font-size:17px;font-weight:800;line-height:1.5;">{e(copy.Now)}: {e(now)}</div>
            <div style="font-size:16px;line-height:1.5;">{e(labels.Hall)}</div>
            <div style="font-size:14px;line-height:1.5;color:{InkSoft};">{e(labels.Order)} {e(labels.OrderNumber)}</div>
            </td></tr>

            """);

        foreach (var ticket in tickets)
        {
            var seat = $"{labels.Row} {ticket.Row} · {labels.Seat} {ticket.Number}";
            html.Append(CultureInfo.InvariantCulture, $"""
                <tr><td style="padding:8px 0;">
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#ffffff;border:2px solid {Ink};border-radius:12px;">
                <tr><td align="center" style="padding:16px 12px 8px;font-size:20px;font-weight:800;text-align:center;"><span style="background:{TicketYellow};padding:2px 8px;border-radius:4px;">{e(seat)}</span></td></tr>
                <tr><td align="center" style="padding:0 12px 16px;text-align:center;"><img src="{TicketEmailRenderer.QrPlaceholder(ticket.Id)}" width="160" height="160" alt="{e(seat)}" style="display:block;margin:0 auto;width:160px;max-width:100%;height:auto;"></td></tr>
                </table>
                </td></tr>

                """);
        }

        html.Append(CultureInfo.InvariantCulture, $"""
            <tr><td style="font-size:16px;line-height:1.5;font-weight:700;padding-top:12px;">{e(advice)}</td></tr>

            """);
        if (link is not null)
        {
            html.Append(CultureInfo.InvariantCulture, $"""
                <tr><td style="font-size:15px;line-height:1.5;padding-top:8px;"><a href="{e(link)}" style="color:{Ink};font-weight:700;">{e(copy.ViewOrder)}</a></td></tr>

                """);
        }

        html.Append(CultureInfo.InvariantCulture, $"""
            <tr><td style="font-size:15px;line-height:1.5;color:{InkSoft};padding-top:16px;">{e(copy.Show)}</td></tr>
            </table>
            </td></tr>
            </table>
            </body>
            </html>
            """);
        return html.ToString();
    }

    private static string Text(
        TicketDocument doc, Copy copy, TicketEmailRenderer.ShowLabels labels, string previous, string now,
        string advice, string? link, List<TicketLine> tickets)
    {
        var text = new StringBuilder();
        text.AppendLine(copy.Heading)
            .AppendLine()
            .AppendLine(copy.Intro)
            .AppendLine()
            .AppendLine(doc.MovieTitle)
            .AppendLine(CultureInfo.InvariantCulture, $"{copy.Previous}: {previous}")
            .AppendLine(CultureInfo.InvariantCulture, $"{copy.Now}: {now}")
            .AppendLine(labels.Hall)
            .AppendLine(CultureInfo.InvariantCulture, $"{labels.Order} {labels.OrderNumber}")
            .AppendLine();
        foreach (var ticket in tickets)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- {labels.Row} {ticket.Row} · {labels.Seat} {ticket.Number}");
        }

        text.AppendLine().AppendLine(advice);
        if (link is not null)
        {
            text.AppendLine(link);
        }

        text.AppendLine().AppendLine(copy.Show);
        return text.ToString();
    }
}
