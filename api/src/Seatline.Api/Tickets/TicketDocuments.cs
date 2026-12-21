using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;

namespace Seatline.Api.Tickets;

/// <summary>
/// One ticket as the email, the PDF and the viewer show it. <see cref="Code"/> is what its QR encodes;
/// <see cref="TicketTypeName"/> is in the order's language and <see cref="Price"/> what the seat cost after any coupon.
/// </summary>
public sealed record TicketLine(
    Guid Id, string Row, int Number, string Code, TicketStatus Status, string TicketTypeName, decimal Price);

/// <summary>
/// Everything needed to show an order's tickets: the email, the PDF and the viewer read the same document.
/// <see cref="StartsAtLocal"/> is in the cinema's time zone (<c>Screenings:TimeZone</c>); <see cref="HallName"/> is
/// the stored (English) name, localized by whoever shows it. <see cref="Discount"/> is the coupon's share of the order
/// (0 without a coupon) and <see cref="CouponCode"/> the code that gave it. <see cref="CustomerEmail"/> is the
/// account's address, or the one given at the counter (null when none was given). <see cref="IsCounter"/> marks a
/// counter sale (no account, so no online order page).
/// </summary>
public sealed record TicketDocument(
    Guid OrderId,
    string Language,
    string? CustomerEmail,
    string MovieTitle,
    string HallName,
    DateTimeOffset StartsAtLocal,
    IReadOnlyList<TicketLine> Tickets,
    decimal Discount,
    string? CouponCode,
    bool IsCounter = false);

/// <summary>Builds <see cref="TicketDocument"/>s. Scoped: it reads through the request's <see cref="AppDbContext"/>.</summary>
public sealed class TicketDocuments(AppDbContext db, TicketCodes codes, IOptions<ScreeningOptions> screeningOptions)
{
    private sealed record Header(string? CustomerEmail, string MovieTitle, string HallName, DateTimeOffset StartsAt);

    /// <summary>What an order's tickets say about pricing: type names (in the order's language) and the coupon.</summary>
    private sealed record Pricing(IReadOnlyDictionary<Guid, string> TypeNames, decimal Discount, string? CouponCode);

    /// <summary>The order's document from the database (its stored tickets), or null for an unknown order.</summary>
    public async Task<TicketDocument?> LoadAsync(Guid orderId, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.Id, o.UserId, o.CustomerEmail, o.Provider, o.ScreeningId, o.Language, o.Discount, o.CouponId })
            .FirstOrDefaultAsync(ct);
        if (order is null)
        {
            return null;
        }

        var tickets = await db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .OrderBy(t => t.Row).ThenBy(t => t.Number)
            .ToListAsync(ct);
        var header = await LoadHeaderAsync(
            order.Provider == PaymentProviders.Counter, order.UserId, order.CustomerEmail, order.ScreeningId, order.Language, ct);
        var pricing = await LoadPricingAsync(tickets, order.Discount, order.CouponId, order.Language, ct);
        return Build(order.Id, order.Language, header, tickets, pricing, order.Provider == PaymentProviders.Counter);
    }

    /// <summary>
    /// The order's document with only the tickets of one refund record (<c>RefundId == refundId</c>), or null for an
    /// unknown refund.
    /// </summary>
    public async Task<TicketDocument?> LoadRefundAsync(Guid refundId, CancellationToken ct)
    {
        var orderId = await db.Refunds.AsNoTracking()
            .Where(r => r.Id == refundId)
            .Select(r => (Guid?)r.OrderId)
            .FirstOrDefaultAsync(ct);
        if (orderId is null)
        {
            return null;
        }

        var doc = await LoadAsync(orderId.Value, ct);
        if (doc is null)
        {
            return null;
        }

        var ids = await db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId && t.RefundId == refundId)
            .Select(t => t.Id)
            .ToListAsync(ct);
        return doc with { Tickets = [.. doc.Tickets.Where(t => ids.Contains(t.Id))] };
    }

    /// <summary>
    /// The document of an order whose tickets were just issued and are not saved yet (the Paid transaction): the
    /// order and its tickets come from memory, only the customer and screening details are read.
    /// </summary>
    public async Task<TicketDocument> ForIssuedAsync(Order order, IReadOnlyList<Ticket> tickets, CancellationToken ct)
    {
        var header = await LoadHeaderAsync(
            order.IsCounter, order.UserId, order.CustomerEmail, order.ScreeningId, order.Language, ct);
        var pricing = await LoadPricingAsync(tickets, order.Discount, order.CouponId, order.Language, ct);
        return Build(order.Id, order.Language, header, tickets, pricing, order.IsCounter);
    }

    private TicketDocument Build(
        Guid orderId, string language, Header header, IEnumerable<Ticket> tickets, Pricing pricing, bool counter)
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
                .Select(t => new TicketLine(t.Id, t.Row, t.Number, codes.Create(t.Id), t.Status, pricing.TypeNames.GetValueOrDefault(t.TicketTypeId, ""), t.PaidPrice))],
            pricing.Discount,
            pricing.CouponCode,
            counter);
    }

    /// <summary>The names of the tickets' types in the order's language and the code of the order's coupon, if any.</summary>
    private async Task<Pricing> LoadPricingAsync(
        IEnumerable<Ticket> tickets, decimal discount, Guid? couponId, string language, CancellationToken ct)
    {
        var spanish = OrderLanguages.Normalize(language) == OrderLanguages.Spanish;
        var typeIds = tickets.Select(t => t.TicketTypeId).Distinct().ToList();
        var names = await db.TicketTypes.AsNoTracking()
            .Where(t => typeIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.NameIn(spanish), ct);
        var code = couponId is null
            ? null
            : await db.Coupons.AsNoTracking().Where(c => c.Id == couponId).Select(c => c.Code).FirstOrDefaultAsync(ct);
        return new Pricing(names, discount, code);
    }

    /// <summary>The customer and screening details, the film title in the order's language.</summary>
    private async Task<Header> LoadHeaderAsync(
        bool counter, Guid? userId, string? orderEmail, Guid screeningId, string language, CancellationToken ct)
    {
        var spanish = OrderLanguages.Normalize(language) == OrderLanguages.Spanish;
        // A counter order has no account: the address given at the counter, if any. An online order's account
        // always has an email (Identity requires a unique one).
        var customerEmail = counter
            ? orderEmail
            : await db.Users.AsNoTracking()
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
