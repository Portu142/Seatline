using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Activity;
using Seatline.Api.Data;
using Seatline.Api.Demo;
using Seatline.Api.Payments;
using Seatline.Api.Tickets;

namespace Seatline.Api.Emails;

/// <summary>Why a retry was refused: the <c>reason</c> of the 409, or <see cref="NotFound"/>.</summary>
public static class EmailRetryRefusals
{
    public const string NotFound = "not_found";
    public const string NotFailed = "email_not_failed";
    public const string NotACancellation = "not_a_cancellation";
    public const string Disabled = "email_disabled";
    public const string Superseded = "email_superseded";
}

/// <summary>
/// The admin side of the outbox: the emails that failed or are being retried, the viewer, and the retry of a failed
/// cancellation or time-change notice. Scoped: it works through the request's <see cref="AppDbContext"/>.
/// </summary>
public sealed class AdminEmailQueries(
    AppDbContext db, IOptions<EmailOptions> options, DemoPrivacy privacy, TimeProvider clock)
{
    public const int PageSize = 50;

    /// <summary>The position after which the next page starts: the last email of the previous one.</summary>
    public readonly record struct Cursor(DateTimeOffset CreatedAt, Guid Id);

    public static string Encode(DateTimeOffset createdAt, Guid id) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(
            $"{createdAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}|{id:N}"));

    /// <summary>True when <paramref name="text"/> is a cursor made by <see cref="Encode"/>.</summary>
    public static bool TryDecode(string text, out Cursor cursor)
    {
        cursor = default;
        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text)).Split('|');
            if (parts.Length != 2
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTimeOffset.MaxValue.UtcTicks
                || !Guid.TryParseExact(parts[1], "N", out var id))
            {
                return false;
            }

            cursor = new Cursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
            return true;
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Every Failed email and every Pending one that has been tried, newest first, after <paramref name="before"/>.</summary>
    public async Task<AdminEmailPageDto> PageAsync(Cursor? before, CancellationToken ct)
    {
        var failed = OutgoingEmailStatus.Failed;
        var pending = OutgoingEmailStatus.Pending;
        var query = db.OutgoingEmails.AsNoTracking()
            .Where(e => e.Status == failed || (e.Status == pending && e.Attempts >= 1));
        if (before is { } cursor)
        {
            query = query.Where(e => e.CreatedAt < cursor.CreatedAt
                || (e.CreatedAt == cursor.CreatedAt && e.Id.CompareTo(cursor.Id) < 0));
        }

        var rows = await query
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Take(PageSize + 1)
            .Select(e => new
            {
                e.Id,
                e.CreatedAt,
                e.To,
                e.Kind,
                e.Status,
                e.Attempts,
                e.NextAttemptAt,
                e.LastError,
                e.OrderId,
                OrderStatus = db.Orders.Where(o => o.Id == e.OrderId).Select(o => o.Status).First(),
            })
            .ToListAsync(ct);
        var more = rows.Count > PageSize;
        var page = more ? rows[..PageSize] : rows;

        return new AdminEmailPageDto(
            [.. page.Select(r => new AdminEmailDto(
                r.Id,
                r.CreatedAt,
                privacy.Show(r.To),
                KindName(r.Kind),
                r.Status == OutgoingEmailStatus.Failed ? "failed" : "retrying",
                r.Attempts,
                EmailRetry.MaxAttempts,
                r.Status == OutgoingEmailStatus.Pending ? r.NextAttemptAt : null,
                // A mail server's answer can repeat the address.
                r.LastError?.Replace(r.To, privacy.Show(r.To), StringComparison.OrdinalIgnoreCase),
                r.OrderId,
                OrderCode.For(r.OrderId),
                Outcome(r.Kind, r.Status, r.OrderStatus)))],
            more ? Encode(page[^1].CreatedAt, page[^1].Id) : null,
            await FailedNoticesAsync(ct));
    }

    private static string KindName(OutgoingEmailKind kind) => kind switch
    {
        OutgoingEmailKind.Cancellation => "cancellation",
        OutgoingEmailKind.Rescheduled => "rescheduled",
        _ => "confirmation",
    };

    /// <summary>What a failed or retrying email means for the customer.</summary>
    private static string Outcome(OutgoingEmailKind kind, OutgoingEmailStatus status, OrderStatus order) =>
        status == OutgoingEmailStatus.Pending ? "retrying"
        : kind == OutgoingEmailKind.Cancellation ? "notTold"
        : kind == OutgoingEmailKind.Rescheduled ? "notToldTime"
        : order is OrderStatus.Refunding or OrderStatus.Refunded ? "refunded"
        : "kept";

    /// <summary>The cancellation and time-change notices that could not be delivered.</summary>
    public Task<int> FailedNoticesAsync(CancellationToken ct) =>
        db.OutgoingEmails.CountAsync(
            e => e.Status == OutgoingEmailStatus.Failed
                && (e.Kind == OutgoingEmailKind.Cancellation || e.Kind == OutgoingEmailKind.Rescheduled),
            ct);

    /// <summary>The stored email with its QR images, or null when the row is unknown or has no rendered body.</summary>
    public async Task<OrderEmailDto?> ViewAsync(
        Guid id, TicketDocuments documents, QrImages qr, CancellationToken ct)
    {
        var email = await db.OutgoingEmails.AsNoTracking()
            .Where(e => e.Id == id)
            .Select(e => new { e.OrderId, e.To, e.Subject, e.HtmlBody, e.Status, e.SentAt })
            .FirstOrDefaultAsync(ct);
        if (email is not { Subject: { } subject, HtmlBody: { } html })
        {
            return null;
        }

        html = await EmailViewer.WithQrImagesAsync(html, email.OrderId, documents, qr, ct);
        return new OrderEmailDto(
            privacy.Show(email.To), subject, html, email.Status.ToString(), email.SentAt, TicketPdf.FileName(email.OrderId));
    }

    /// <summary>
    /// Puts a Failed cancellation or time-change notice back in the queue (attempts reset, due now; a time-change notice a newer one replaced is refused) and records <c>email.retried</c>,
    /// in one transaction. Returns null on success, else the reason (<see cref="EmailRetryRefusals"/>). Of two parallel
    /// calls only one changes the row; the other finds it no longer Failed.
    /// </summary>
    public async Task<string?> RetryAsync(Guid id, ActivityActor actor, CancellationToken ct)
    {
        var failed = OutgoingEmailStatus.Failed;
        var cancellation = OutgoingEmailKind.Cancellation;
        var rescheduled = OutgoingEmailKind.Rescheduled;
        var now = clock.GetUtcNow();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = options.Value.Enabled
            ? await db.OutgoingEmails
                .Where(e => e.Id == id && e.Status == failed && (e.Kind == cancellation || e.Kind == rescheduled)
                    && !(e.Kind == rescheduled && db.OutgoingEmails.Any(n =>
                        n.OrderId == e.OrderId && n.Kind == rescheduled && n.CreatedAt > e.CreatedAt
                        && n.Status != OutgoingEmailStatus.Withdrawn)))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(e => e.Status, OutgoingEmailStatus.Pending)
                        .SetProperty(e => e.Attempts, 0)
                        .SetProperty(e => e.NextAttemptAt, now)
                        .SetProperty(e => e.LeaseUntil, (DateTimeOffset?)null),
                    ct)
            : 0;

        if (changed == 0)
        {
            var row = await db.OutgoingEmails.AsNoTracking()
                .Where(e => e.Id == id)
                .Select(e => new
                {
                    e.Status,
                    e.Kind,
                    Superseded = e.Kind == rescheduled && db.OutgoingEmails.Any(n =>
                        n.OrderId == e.OrderId && n.Kind == rescheduled && n.CreatedAt > e.CreatedAt
                        && n.Status != OutgoingEmailStatus.Withdrawn),
                })
                .FirstOrDefaultAsync(ct);
            return row is null ? EmailRetryRefusals.NotFound
                : row.Status != failed ? EmailRetryRefusals.NotFailed
                : row.Kind == OutgoingEmailKind.Confirmation ? EmailRetryRefusals.NotACancellation
                : row.Superseded ? EmailRetryRefusals.Superseded
                : EmailRetryRefusals.Disabled;
        }

        var notice = await db.OutgoingEmails.AsNoTracking()
            .Where(e => e.Id == id)
            .Select(e => new { e.OrderId, e.To })
            .SingleAsync(ct);
        ActivityLog.Add(
            db, actor, ActivityActions.EmailRetried, notice.OrderId, OrderCode.For(notice.OrderId), new { to = notice.To }, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return null;
    }
}
