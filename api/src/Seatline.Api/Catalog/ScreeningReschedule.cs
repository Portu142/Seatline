using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Catalog;

/// <summary>
/// What a move of a screening writes for its buyers, inside the move's transaction: one time-change notice per buyer
/// with an address, the unsent notices of an earlier move withdrawn, and any still-Pending confirmation rendered
/// again with the new time. Scoped: it works on the request's <see cref="AppDbContext"/>.
/// </summary>
public sealed class ScreeningReschedule(
    AppDbContext db,
    TicketDocuments documents,
    TicketEmailComposer composer,
    IOptions<EmailOptions> emailOptions)
{
    /// <summary>
    /// Writes the notices of a move from <paramref name="previousStartsAt"/>. The screening's new time must already be
    /// saved in the open transaction (the documents are read from the database). Returns the number of notices written.
    /// </summary>
    public async Task<int> NotifyAsync(
        Guid screeningId, DateTimeOffset previousStartsAt, DateTimeOffset now, CancellationToken ct)
    {
        var sendingEnabled = emailOptions.Value.Enabled;
        var orderIds = await ScreeningBuyers.Of(db, screeningId).Select(o => o.Id).ToListAsync(ct);
        var written = 0;
        foreach (var orderId in orderIds)
        {
            var document = await documents.LoadAsync(orderId, ct);
            if (document?.CustomerEmail is null)
            {
                continue; // a counter sale with no address: nobody to tell
            }

            // The customer last heard of the earliest time an unsent notice still carried; each notice replaces it.
            var unsent = await db.OutgoingEmails.AsNoTracking()
                .Where(e => e.OrderId == orderId).PendingNotices()
                .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id)
                .Select(e => new { e.Id, e.PreviousStartsAt })
                .ToListAsync(ct);
            var previous = unsent.Select(e => e.PreviousStartsAt).FirstOrDefault(p => p is not null) ?? previousStartsAt;
            if (unsent.Count > 0)
            {
                var ids = unsent.Select(e => e.Id).ToList();
                await db.OutgoingEmails.Where(e => ids.Contains(e.Id))
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Withdrawn), ct);
            }

            db.OutgoingEmails.Add(composer.ComposeRescheduled(document, previous, sendingEnabled, now));
            written++;

            await RenderPendingConfirmationAsync(orderId, document, sendingEnabled, now, ct);
        }

        return written;
    }

    /// <summary>A confirmation not sent yet must carry the new time; a Failed or sent one is left as it is.</summary>
    private async Task RenderPendingConfirmationAsync(
        Guid orderId, TicketDocument document, bool sendingEnabled, DateTimeOffset now, CancellationToken ct)
    {
        var confirmation = await db.OutgoingEmails.FirstOrDefaultAsync(
            e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation
                && e.Status == OutgoingEmailStatus.Pending, ct);
        if (confirmation is null)
        {
            return;
        }

        var rendered = composer.Compose(document, sendingEnabled, now);
        confirmation.Subject = rendered.Subject;
        confirmation.HtmlBody = rendered.HtmlBody;
        confirmation.TextBody = rendered.TextBody;
        confirmation.LastError = rendered.LastError;
    }
}
