using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;

namespace Seatline.Api.Tickets;

/// <summary>One ticket as the email, the PDF and the viewer show it. <see cref="Code"/> is what its QR encodes.</summary>
public sealed record TicketLine(Guid Id, string Row, int Number, string Code, TicketStatus Status);

/// <summary>
/// Everything needed to show an order's tickets: the email, the PDF and the viewer read the same document.
/// <see cref="StartsAtLocal"/> is in the cinema's time zone (<c>Screenings:TimeZone</c>); <see cref="HallName"/> is
/// the stored (English) name, localized by whoever shows it.
/// </summary>
public sealed record TicketDocument(
    Guid OrderId,
    string Language,
    string CustomerEmail,
    string MovieTitle,
    string HallName,
    DateTimeOffset StartsAtLocal,
    IReadOnlyList<TicketLine> Tickets);

/// <summary>Builds <see cref="TicketDocument"/>s. Scoped: it reads through the request's <see cref="AppDbContext"/>.</summary>
public sealed class TicketDocuments(AppDbContext db, TicketCodes codes, IOptions<ScreeningOptions> screeningOptions)
{
    private sealed record Header(string CustomerEmail, string MovieTitle, string HallName, DateTimeOffset StartsAt);

    /// <summary>The order's document from the database (its stored tickets), or null for an unknown order.</summary>
    public async Task<TicketDocument?> LoadAsync(Guid orderId, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.Id, o.UserId, o.ScreeningId, o.Language })
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            return null;
        }

        var tickets = await db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .OrderBy(t => t.Row).ThenBy(t => t.Number)
            .ToListAsync(ct);
        var header = await LoadHeaderAsync(order.UserId, order.ScreeningId, order.Language, ct);
        return Build(order.Id, order.Language, header, tickets);
    }

    /// <summary>
    /// The document of an order whose tickets were just issued and are not saved yet (the Paid transaction): the
    /// order and its tickets come from memory, only the customer and screening details are read.
    /// </summary>
    public async Task<TicketDocument> ForIssuedAsync(Order order, IReadOnlyList<Ticket> tickets, CancellationToken ct)
    {
        var header = await LoadHeaderAsync(order.UserId, order.ScreeningId, order.Language, ct);
        return Build(order.Id, order.Language, header, tickets);
    }

    private TicketDocument Build(Guid orderId, string language, Header header, IEnumerable<Ticket> tickets)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(screeningOptions.Value.TimeZone);
        return new TicketDocument(
            orderId,
            OrderLanguages.Normalize(language),
            header.CustomerEmail,
            header.MovieTitle,
            header.HallName,
            TimeZoneInfo.ConvertTime(header.StartsAt, zone),
            [.. tickets
                .OrderBy(t => t.Row, StringComparer.Ordinal)
                .ThenBy(t => t.Number)
                .Select(t => new TicketLine(t.Id, t.Row, t.Number, codes.Create(t.Id), t.Status))]);
    }

    /// <summary>The customer and screening details, the film title in the order's language.</summary>
    private async Task<Header> LoadHeaderAsync(Guid userId, Guid screeningId, string language, CancellationToken ct)
    {
        var spanish = OrderLanguages.Normalize(language) == OrderLanguages.Spanish;
        // Identity requires a unique email for every account, so it is always there.
        var customerEmail = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.Email)
            .SingleAsync(ct) ?? "";
        var screening = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == screeningId)
            .Join(db.Auditoriums, s => s.AuditoriumId, a => a.Id, (s, a) => new { Title = spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title, a.Name, s.StartsAt })
            .SingleAsync(ct);
        return new Header(customerEmail, screening.Title, screening.Name, screening.StartsAt);
    }
}
