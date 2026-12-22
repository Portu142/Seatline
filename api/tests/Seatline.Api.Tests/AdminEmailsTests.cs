using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Seatline.Api.Activity;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class AdminEmailsTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A counter order with a confirmation row (its own screening and seats); returns the order id.</summary>
    private async Task<Guid> OrderAsync(int seats = 1)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        return await CounterOrders.SellAsync(
            admin, screening.Id, "cash", "customer@test.seatline.dev", [.. Enumerable.Range(1, seats).Select(n => $"A{n}")]);
    }

    private Task SetConfirmationAsync(
        Guid orderId, OutgoingEmailStatus status, int attempts, string? error = "smtp down", DateTimeOffset? next = null) =>
        factory.WithDbAsync(db => db.OutgoingEmails
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .ExecuteUpdateAsync(
                s => s.SetProperty(e => e.Status, status)
                    .SetProperty(e => e.Attempts, attempts)
                    .SetProperty(e => e.LastError, error)
                    .SetProperty(e => e.NextAttemptAt, next ?? DateTimeOffset.UtcNow),
                Ct));

    private async Task<Guid> AddCancellationAsync(
        Guid orderId, OutgoingEmailStatus status, int attempts = 6, string? html = "<p>cancelled</p>")
    {
        var id = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.OutgoingEmails.Add(new OutgoingEmail
            {
                Id = id,
                OrderId = orderId,
                Kind = OutgoingEmailKind.Cancellation,
                To = "customer@test.seatline.dev",
                Subject = "Cancelled",
                HtmlBody = html,
                TextBody = "cancelled",
                Language = "en",
                Status = status,
                Attempts = attempts,
                NextAttemptAt = DateTimeOffset.UtcNow,
                LastError = "smtp down",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        });
        return id;
    }

    private Task<Guid> ConfirmationIdAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Confirmation)
            .Select(e => e.Id).SingleAsync(Ct));

    private Task<OutgoingEmail> RowAsync(Guid id) =>
        factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking().SingleAsync(e => e.Id == id, Ct));

    private static async Task<AdminEmailPageDto> PageAsync(HttpClient client, string? before = null)
    {
        var url = before is null ? "/api/admin/emails" : $"/api/admin/emails?before={Uri.EscapeDataString(before)}";
        var response = await client.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdminEmailPageDto>(Ct))!;
    }

    private static async Task<List<AdminEmailDto>> AllAsync(HttpClient client)
    {
        var all = new List<AdminEmailDto>();
        string? next = null;
        do
        {
            var page = await PageAsync(client, next);
            all.AddRange(page.Emails);
            next = page.Next;
        }
        while (next is not null);

        return all;
    }

    private Task<List<ActivityEntry>> RetriedEntriesAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .Where(e => e.SubjectId == orderId && e.Action == ActivityActions.EmailRetried).ToListAsync(Ct));

    [Fact]
    public async Task Lists_failed_and_retrying_but_not_sent_notsent_or_withdrawn()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var failed = await OrderAsync();
        var retrying = await OrderAsync();
        var firstTry = await OrderAsync();
        var sent = await OrderAsync();
        var notSent = await OrderAsync();
        var withdrawn = await OrderAsync();
        await SetConfirmationAsync(failed, OutgoingEmailStatus.Failed, EmailRetry.MaxAttempts);
        await SetConfirmationAsync(retrying, OutgoingEmailStatus.Pending, 2);
        await SetConfirmationAsync(firstTry, OutgoingEmailStatus.Pending, 0);
        await SetConfirmationAsync(sent, OutgoingEmailStatus.Sent, 1, null);
        await SetConfirmationAsync(notSent, OutgoingEmailStatus.NotSent, 0, null);
        await SetConfirmationAsync(withdrawn, OutgoingEmailStatus.Withdrawn, 1);

        var listed = (await AllAsync(admin)).Select(e => e.OrderId).ToHashSet();

        Assert.Contains(failed, listed);
        Assert.Contains(retrying, listed);
        Assert.DoesNotContain(firstTry, listed);
        Assert.DoesNotContain(sent, listed);
        Assert.DoesNotContain(notSent, listed);
        Assert.DoesNotContain(withdrawn, listed);
    }

    [Fact]
    public async Task Pages_newest_first_by_keyset()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var rows = new List<Guid>();
        for (var i = 0; i < 51; i++)
        {
            var orderId = await CounterOrders.SellAsync(
                admin, screening.Id, "cash", "customer@test.seatline.dev", $"{(char)('A' + i / 20)}{i % 20 + 1}");
            rows.Add(await AddCancellationAsync(orderId, OutgoingEmailStatus.Failed));
        }

        var seen = await AllAsync(admin);

        var mine = seen.Where(e => rows.Contains(e.Id)).ToList();
        Assert.Equal(51, mine.Count);
        Assert.Equal(seen.Count, seen.Select(e => e.Id).Distinct().Count());
        for (var i = 1; i < seen.Count; i++)
        {
            var (previous, current) = (seen[i - 1], seen[i]);
            Assert.True(
                previous.CreatedAt > current.CreatedAt
                || (previous.CreatedAt == current.CreatedAt && previous.Id.CompareTo(current.Id) > 0),
                "Emails must be newest first, ties broken by Id descending.");
        }
    }

    [Fact]
    public async Task A_malformed_cursor_is_400()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var response = await admin.GetAsync("/api/admin/emails?before=not-a-cursor!", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Outcome_reflects_the_order()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var refunded = await OrderAsync();
        var kept = await OrderAsync();
        var told = await OrderAsync();
        var retrying = await OrderAsync();
        await SetConfirmationAsync(refunded, OutgoingEmailStatus.Failed, 6);
        await factory.WithDbAsync(db => db.Orders.Where(o => o.Id == refunded)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Refunded), Ct));
        await SetConfirmationAsync(kept, OutgoingEmailStatus.Failed, 6);
        await AddCancellationAsync(told, OutgoingEmailStatus.Failed);
        var next = DateTimeOffset.UtcNow.AddMinutes(5);
        await SetConfirmationAsync(retrying, OutgoingEmailStatus.Pending, 2, "timeout", next);

        var all = await AllAsync(admin);

        var r = Assert.Single(all, e => e.OrderId == refunded);
        Assert.Equal(("confirmation", "failed", "refunded"), (r.Kind, r.State, r.Outcome));
        Assert.Equal(EmailRetry.MaxAttempts, r.MaxAttempts);
        Assert.Equal(OrderCode.For(refunded), r.OrderCode);
        Assert.Equal("smtp down", r.LastError);
        Assert.Equal("customer@test.seatline.dev", r.To);
        Assert.Equal("kept", Assert.Single(all, e => e.OrderId == kept).Outcome);
        var n = Assert.Single(all, e => e.OrderId == told);
        Assert.Equal(("cancellation", "failed", "notTold"), (n.Kind, n.State, n.Outcome));
        var p = Assert.Single(all, e => e.OrderId == retrying);
        Assert.Equal(("confirmation", "retrying", "retrying"), (p.Kind, p.State, p.Outcome));
        Assert.Equal(2, p.Attempts);
        Assert.NotNull(p.NextAttemptAt);
        Assert.True(Math.Abs((p.NextAttemptAt!.Value - next).TotalSeconds) < 1);
    }

    [Fact]
    public async Task Count_is_failed_cancellation_notices_only()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var before = (await admin.GetFromJsonAsync<FailedNoticesDto>("/api/admin/emails/count", Ct))!.FailedNotices;
        var failedNotice = await OrderAsync();
        var failedConfirmation = await OrderAsync();
        var pendingNotice = await OrderAsync();
        var sentNotice = await OrderAsync();
        await AddCancellationAsync(failedNotice, OutgoingEmailStatus.Failed);
        await SetConfirmationAsync(failedConfirmation, OutgoingEmailStatus.Failed, 6);
        await AddCancellationAsync(pendingNotice, OutgoingEmailStatus.Pending, 2);
        await AddCancellationAsync(sentNotice, OutgoingEmailStatus.Sent, 1);

        var after = (await admin.GetFromJsonAsync<FailedNoticesDto>("/api/admin/emails/count", Ct))!.FailedNotices;
        var page = await PageAsync(admin);

        Assert.Equal(before + 1, after);
        Assert.True(page.FailedNotices >= after);
    }

    [Fact]
    public async Task View_serves_any_kind_with_qr_images()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var orderId = await OrderAsync(2);
        await SetConfirmationAsync(orderId, OutgoingEmailStatus.Failed, 6);
        var id = await ConfirmationIdAsync(orderId);
        var tickets = await factory.WithDbAsync(db => db.Tickets.CountAsync(t => t.OrderId == orderId, Ct));

        var response = await admin.GetAsync($"/api/admin/emails/{id}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var email = (await response.Content.ReadFromJsonAsync<OrderEmailDto>(Ct))!;
        Assert.Equal("customer@test.seatline.dev", email.To);
        Assert.Equal("Failed", email.Status);
        Assert.True(tickets >= 1);
        Assert.Equal(tickets, CountOf(email.Html, "src=\"data:image/png;base64,"));
        Assert.DoesNotContain("{{qr:", email.Html, StringComparison.Ordinal);

        var notice = await AddCancellationAsync(orderId, OutgoingEmailStatus.Failed, html: "<p>gone</p>");
        var noticeView = await admin.GetFromJsonAsync<OrderEmailDto>($"/api/admin/emails/{notice}", Ct);
        Assert.Equal("<p>gone</p>", noticeView!.Html);
    }

    [Fact]
    public async Task View_of_an_unrendered_row_is_404()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var orderId = await OrderAsync();
        var unrendered = await AddCancellationAsync(orderId, OutgoingEmailStatus.Pending, 0, html: null);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/emails/{unrendered}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/admin/emails/{Guid.NewGuid()}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Retry_resets_the_row_and_records_email_retried()
    {
        using var host = HostWith(emailEnabled: true);
        using var admin = await AdminOfAsync(host);
        Assert.Empty(host.Services.GetServices<IHostedService>().OfType<EmailOutboxSender>());
        var orderId = await OrderAsync();
        var id = await AddCancellationAsync(orderId, OutgoingEmailStatus.Failed);
        await factory.WithDbAsync(db => db.OutgoingEmails.Where(e => e.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(e => e.LeaseUntil, DateTimeOffset.UtcNow.AddMinutes(1))
                .SetProperty(e => e.NextAttemptAt, DateTimeOffset.UtcNow.AddHours(1)), Ct));
        var started = DateTimeOffset.UtcNow;

        var response = await admin.PostAsync($"/api/admin/emails/{id}/retry", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = await RowAsync(id);
        Assert.Equal(OutgoingEmailStatus.Pending, row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.LeaseUntil);
        Assert.InRange((row.NextAttemptAt - started).TotalSeconds, -2, 10);
        var entry = Assert.Single(await RetriedEntriesAsync(orderId));
        Assert.Equal(OrderCode.For(orderId), entry.SubjectLabel);
        Assert.NotNull(entry.ActorId);
        using var data = JsonDocument.Parse(entry.Data);
        Assert.Equal("customer@test.seatline.dev", data.RootElement.GetProperty("to").GetString());
        // It no longer counts as a failed notice and is listed as retrying only after a new failure.
        Assert.DoesNotContain(await AllAsync(admin), e => e.Id == id);
    }

    [Fact]
    public async Task Retry_of_a_confirmation_is_409_not_a_cancellation()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var orderId = await OrderAsync();
        await SetConfirmationAsync(orderId, OutgoingEmailStatus.Failed, 6);
        var id = await ConfirmationIdAsync(orderId);

        var response = await admin.PostAsync($"/api/admin/emails/{id}/retry", null, Ct);

        await AssertConflictAsync(response, "not_a_cancellation");
        Assert.Equal(OutgoingEmailStatus.Failed, (await RowAsync(id)).Status);
        Assert.Empty(await RetriedEntriesAsync(orderId));
    }

    [Theory]
    [InlineData(OutgoingEmailStatus.Pending)]
    [InlineData(OutgoingEmailStatus.Sent)]
    [InlineData(OutgoingEmailStatus.NotSent)]
    [InlineData(OutgoingEmailStatus.Withdrawn)]
    public async Task Retry_of_a_non_failed_row_is_409_email_not_failed(OutgoingEmailStatus status)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var orderId = await OrderAsync();
        var id = await AddCancellationAsync(orderId, status, 1);

        var response = await admin.PostAsync($"/api/admin/emails/{id}/retry", null, Ct);

        await AssertConflictAsync(response, "email_not_failed");
        Assert.Equal(status, (await RowAsync(id)).Status);
        Assert.Empty(await RetriedEntriesAsync(orderId));
    }

    [Fact]
    public async Task Retry_with_email_disabled_is_409_email_disabled()
    {
        var orderId = await OrderAsync();
        var id = await AddCancellationAsync(orderId, OutgoingEmailStatus.Failed);
        using var host = HostWith(emailEnabled: false);
        using var admin = await AdminOfAsync(host);

        var response = await admin.PostAsync($"/api/admin/emails/{id}/retry", null, Ct);

        await AssertConflictAsync(response, "email_disabled");
        Assert.Equal(OutgoingEmailStatus.Failed, (await RowAsync(id)).Status);
        Assert.Empty(await RetriedEntriesAsync(orderId));
    }

    [Fact]
    public async Task Retry_of_unknown_id_is_404()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var response = await admin.PostAsync($"/api/admin/emails/{Guid.NewGuid()}/retry", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Concurrent_retries_succeed_once()
    {
        using var host = HostWith(emailEnabled: true);
        using var first = await AdminOfAsync(host);
        using var second = await AdminOfAsync(host);
        var orderId = await OrderAsync();
        var id = await AddCancellationAsync(orderId, OutgoingEmailStatus.Failed);

        var responses = await Task.WhenAll(
            first.PostAsync($"/api/admin/emails/{id}/retry", null, Ct),
            second.PostAsync($"/api/admin/emails/{id}/retry", null, Ct));

        Assert.Equal(
            [HttpStatusCode.NoContent, HttpStatusCode.Conflict],
            responses.Select(r => r.StatusCode).Order());
        await AssertConflictAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), "email_not_failed");
        Assert.Single(await RetriedEntriesAsync(orderId));
    }

    private async Task<Guid> AddRescheduledAsync(
        Guid orderId, OutgoingEmailStatus status, int attempts = 6, string? html = "<p>moved</p>")
    {
        var id = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.OutgoingEmails.Add(new OutgoingEmail
            {
                Id = id,
                OrderId = orderId,
                Kind = OutgoingEmailKind.Rescheduled,
                To = "customer@test.seatline.dev",
                Subject = "New time",
                HtmlBody = html,
                TextBody = "moved",
                Language = "en",
                Status = status,
                Attempts = attempts,
                NextAttemptAt = DateTimeOffset.UtcNow,
                LastError = "smtp down",
                CreatedAt = DateTimeOffset.UtcNow,
                PreviousStartsAt = DateTimeOffset.UtcNow.AddDays(1),
            });
            await db.SaveChangesAsync(Ct);
        });
        return id;
    }

    [Fact]
    public async Task Several_rescheduled_rows_of_one_order_can_be_stored()
    {
        var orderId = await OrderAsync();

        var first = await AddRescheduledAsync(orderId, OutgoingEmailStatus.Sent, 1);
        var second = await AddRescheduledAsync(orderId, OutgoingEmailStatus.Pending, 0);

        var rows = await factory.WithDbAsync(db => db.OutgoingEmails.AsNoTracking()
            .Where(e => e.OrderId == orderId && e.Kind == OutgoingEmailKind.Rescheduled).Select(e => e.Id).ToListAsync(Ct));
        Assert.Equal(new[] { first, second }.Order(), rows.Order());
        Assert.NotNull((await RowAsync(first)).PreviousStartsAt);
    }

    [Fact]
    public async Task A_failed_rescheduled_row_is_listed_as_not_told_the_time_and_counts()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var before = (await admin.GetFromJsonAsync<FailedNoticesDto>("/api/admin/emails/count", Ct))!.FailedNotices;
        var orderId = await OrderAsync();
        var retrying = await OrderAsync();
        var failed = await AddRescheduledAsync(orderId, OutgoingEmailStatus.Failed);
        await AddRescheduledAsync(retrying, OutgoingEmailStatus.Pending, 2);

        var all = await AllAsync(admin);
        var after = (await admin.GetFromJsonAsync<FailedNoticesDto>("/api/admin/emails/count", Ct))!.FailedNotices;

        var listed = Assert.Single(all, e => e.OrderId == orderId);
        Assert.Equal(failed, listed.Id);
        Assert.Equal(("rescheduled", "failed", "notToldTime"), (listed.Kind, listed.State, listed.Outcome));
        var pending = Assert.Single(all, e => e.OrderId == retrying);
        Assert.Equal(("rescheduled", "retrying", "retrying"), (pending.Kind, pending.State, pending.Outcome));
        Assert.Equal(before + 1, after);
    }

    [Fact]
    public async Task A_rescheduled_row_can_be_viewed_with_qr_images()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var orderId = await OrderAsync();
        var ticket = await factory.WithDbAsync(db => db.Tickets.Where(t => t.OrderId == orderId).Select(t => t.Id).FirstAsync(Ct));
        var id = await AddRescheduledAsync(
            orderId, OutgoingEmailStatus.Failed, html: $"<img src=\"{TicketEmailRenderer.QrPlaceholder(ticket)}\">");

        var view = await admin.GetFromJsonAsync<OrderEmailDto>($"/api/admin/emails/{id}", Ct);

        Assert.Equal("Failed", view!.Status);
        Assert.Equal(1, CountOf(view.Html, "src=\"data:image/png;base64,"));
        Assert.DoesNotContain("{{qr:", view.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_of_a_failed_rescheduled_row_resets_it_and_records_email_retried()
    {
        using var host = HostWith(emailEnabled: true);
        using var admin = await AdminOfAsync(host);
        var orderId = await OrderAsync();
        var id = await AddRescheduledAsync(orderId, OutgoingEmailStatus.Failed);

        var response = await admin.PostAsync($"/api/admin/emails/{id}/retry", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = await RowAsync(id);
        Assert.Equal(OutgoingEmailStatus.Pending, row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Single(await RetriedEntriesAsync(orderId));
        Assert.DoesNotContain(await AllAsync(admin), e => e.Id == id);
    }

    [Fact]
    public async Task Retry_of_a_rescheduled_row_replaced_by_a_newer_notice_is_409_email_superseded()
    {
        using var host = HostWith(emailEnabled: true);
        using var admin = await AdminOfAsync(host);
        var orderId = await OrderAsync();
        var old = await AddRescheduledAsync(orderId, OutgoingEmailStatus.Failed);
        await AddRescheduledAsync(orderId, OutgoingEmailStatus.Pending, 0);

        var response = await admin.PostAsync($"/api/admin/emails/{old}/retry", null, Ct);

        await AssertConflictAsync(response, "email_superseded");
        Assert.Equal(OutgoingEmailStatus.Failed, (await RowAsync(old)).Status);
        Assert.Empty(await RetriedEntriesAsync(orderId));
    }

    [Fact]
    public async Task Retry_of_a_failed_rescheduled_row_is_allowed_when_the_newer_notice_was_withdrawn()
    {
        using var host = HostWith(emailEnabled: true);
        using var admin = await AdminOfAsync(host);
        var orderId = await OrderAsync();
        var old = await AddRescheduledAsync(orderId, OutgoingEmailStatus.Failed);
        await AddRescheduledAsync(orderId, OutgoingEmailStatus.Withdrawn, 0);

        var response = await admin.PostAsync($"/api/admin/emails/{old}/retry", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>
    /// A host on the shared database. While sending is on the real outbox sender must not run: it would claim and fail
    /// every due Pending row of the shared database (these tests' and other tests'), so it is swapped for a no-op.
    /// </summary>
    private WebApplicationFactory<Program> HostWith(bool emailEnabled) => factory.WithWebHostBuilder(b =>
    {
        b.UseSetting("Email:Enabled", emailEnabled ? "true" : "false");
        b.UseSetting("Smtp:Host", "smtp.test");
        b.ConfigureTestServices(services =>
        {
            foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationFactory is not null).ToList())
            {
                var original = descriptor.ImplementationFactory!;
                services.Remove(descriptor);
                services.AddSingleton<IHostedService>(sp => Swap(original(sp)));
            }
        });
    });

    private static IHostedService Swap(object service) =>
        service is EmailOutboxSender ? new NoSender() : (IHostedService)service;

    private sealed class NoSender : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private async Task<HttpClient> AdminOfAsync(WebApplicationFactory<Program> host)
    {
        var auth = await factory.LoginAsync("admin@seatline.dev");
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private static async Task AssertConflictAsync(HttpResponseMessage response, string reason)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        Assert.Equal(reason, problem.Extensions["reason"]?.ToString());
    }

    private static int CountOf(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
