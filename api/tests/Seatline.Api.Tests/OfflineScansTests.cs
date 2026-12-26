using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

/// <summary>The admissions a phone made without a connection: each is recorded once, whatever happens on the way.</summary>
[Collection(ApiCollection.Name)]
public sealed class OfflineScansTests(SeatlineApiFactory factory)
{
    private const string Validator = "validator@seatline.dev";
    private const string Admin = "admin@seatline.dev";
    private const string Url = "/api/door/offline-scans";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Results ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_valid_ticket_becomes_used_with_the_time_of_the_scan_and_who_scanned_it()
    {
        var ticket = (await BuyAsync("A1"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        var scan = ScanOf(ticket, me);

        var result = Assert.Single(await SendAsync(door, scan));

        Assert.Equal(
            new OfflineScanResultDto(
                scan.Id, "Admitted", new SeatRefDto(ticket.SeatId, "A", 1), await TitleAsync(ticket), scan.ScannedAt,
                me.DisplayName, null, null),
            result);
        var stored = await TicketAsync(ticket);
        Assert.Equal(TicketStatus.Used, stored.Status);
        Assert.Equal(scan.ScannedAt, stored.UsedAt);
        Assert.Equal(me.Id, stored.UsedByUserId);
        Assert.Equal(scan.Id, stored.UsedScanId);
        Assert.Null(stored.UsedReportedBy);
        Assert.Empty(await LinesAsync(ticket));
        Assert.Empty(await ConflictsAsync(ticket));
    }

    [Fact]
    public async Task A_scan_already_accepted_online_is_admitted_and_keeps_its_entry()
    {
        var ticket = (await BuyAsync("A1"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        using var admin = await factory.CreateClientAsAsync(Admin);
        var scan = ScanOf(ticket, await MeAsync(Admin));
        Assert.Equal("Valid", (await ValidateAsync(door, ticket, scan.Id)).Result);
        var before = await TicketAsync(ticket);

        var result = Assert.Single(await SendAsync(admin, scan));

        Assert.Equal("Admitted", result.Result);
        Assert.Equal(before.UsedAt, result.ScannedAt);
        Assert.Equal((await MeAsync(Validator)).DisplayName, result.ScannedBy);
        await AssertUnchangedAsync(before);
        Assert.Empty(await LinesAsync(ticket));
        Assert.Empty(await ConflictsAsync(ticket));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_ticket_used_by_another_scan_is_a_conflict_with_both_times_and_both_people(bool withId)
    {
        var ticket = (await BuyAsync("A1"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        using var admin = await factory.CreateClientAsAsync(Admin);
        var (first, second) = (await MeAsync(Validator), await MeAsync(Admin));
        await ValidateAsync(door, ticket, withId ? Guid.NewGuid() : null);
        var before = await TicketAsync(ticket);
        var scan = ScanOf(ticket, second);

        var result = Assert.Single(await SendAsync(admin, scan));

        Assert.Equal(
            new OfflineScanResultDto(
                scan.Id, "Repeated", new SeatRefDto(ticket.SeatId, "A", 1), await TitleAsync(ticket), scan.ScannedAt,
                second.DisplayName, before.UsedAt, first.DisplayName),
            result);
        await AssertUnchangedAsync(before);
        var conflict = Assert.Single(await ConflictsAsync(ticket));
        Assert.Equal(scan.Id, conflict.Id);
        Assert.Equal(ticket.ScreeningId, conflict.ScreeningId);
        Assert.Equal("repeated", conflict.Kind);
        Assert.Equal(scan.ScannedAt, conflict.ScannedAt);
        Assert.Equal(second.DisplayName, conflict.ScannedBy);
        Assert.Equal(second.Id, conflict.SentByUserId);

        var line = Assert.Single(await LinesAsync(ticket));
        Assert.Equal("door.repeated", line.Action);
        Assert.Equal(second.Id, line.ActorId);
        Assert.Equal(second.DisplayName, line.ActorName);
        Assert.Equal(await TitleAsync(ticket), line.SubjectLabel);
        var data = JsonDocument.Parse(line.Data).RootElement;
        Assert.Equal("A", data.GetProperty("row").GetString());
        Assert.Equal(1, data.GetProperty("number").GetInt32());
        Assert.Equal(scan.ScannedAt, data.GetProperty("scannedAt").GetDateTimeOffset());
        Assert.Equal(second.DisplayName, data.GetProperty("scannedBy").GetString());
        Assert.Equal(before.UsedAt, data.GetProperty("usedAt").GetDateTimeOffset());
        Assert.Equal(first.DisplayName, data.GetProperty("usedBy").GetString());
    }

    [Fact]
    public async Task A_cancelled_ticket_is_a_conflict_and_stays_cancelled()
    {
        var ticket = (await BuyAsync("A1"))[0];
        await CancelAsync(ticket);
        var before = await TicketAsync(ticket);
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        var scan = ScanOf(ticket, me);

        var result = Assert.Single(await SendAsync(door, scan));

        Assert.Equal(
            new OfflineScanResultDto(
                scan.Id, "Cancelled", new SeatRefDto(ticket.SeatId, "A", 1), await TitleAsync(ticket), scan.ScannedAt,
                me.DisplayName, null, null),
            result);
        await AssertUnchangedAsync(before);
        Assert.Equal("cancelled", Assert.Single(await ConflictsAsync(ticket)).Kind);
        var line = Assert.Single(await LinesAsync(ticket));
        Assert.Equal("door.cancelled", line.Action);
        Assert.False(JsonDocument.Parse(line.Data).RootElement.TryGetProperty("scannedScreening", out _));
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(line.Data).RootElement.GetProperty("usedAt").ValueKind);
    }

    [Fact]
    public async Task A_ticket_of_a_cancelled_screening_is_cancelled_even_if_another_scan_used_it()
    {
        var tickets = await BuyAsync("A1", "A2");
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        await ValidateAsync(door, tickets[1], Guid.NewGuid());
        var used = await TicketAsync(tickets[1]);

        // Set directly and restored: a Paid order left on a Cancelled screening would be refunded by any later sweep.
        await SetScreeningStatusAsync(tickets[0].ScreeningId, ScreeningStatus.Cancelled);
        try
        {
            var results = await SendAsync(door, ScanOf(tickets[0], me), ScanOf(tickets[1], me));

            Assert.Equal(["Cancelled", "Cancelled"], results.Select(r => r.Result));
            Assert.Equal([null, used.UsedAt], results.Select(r => r.UsedAt));
            Assert.Equal(TicketStatus.Valid, (await TicketAsync(tickets[0])).Status);
            await AssertUnchangedAsync(used);
            Assert.Equal(2, (await LinesAsync(tickets[0])).Count(l => l.Action == "door.cancelled"));
        }
        finally
        {
            await SetScreeningStatusAsync(tickets[0].ScreeningId, ScreeningStatus.Scheduled);
        }
    }

    [Fact]
    public async Task A_ticket_cancelled_after_being_let_in_stays_admitted_for_its_own_scan()
    {
        var tickets = await BuyAsync("A1", "A2");
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        var (online, offline) = (ScanOf(tickets[0], me), ScanOf(tickets[1], me));
        await ValidateAsync(door, tickets[0], online.Id);
        await SendAsync(door, offline);
        await CancelAsync(tickets[0]);
        await CancelAsync(tickets[1]);

        var results = await SendAsync(door, online, offline);

        Assert.Equal(["Admitted", "Admitted"], results.Select(r => r.Result));
        Assert.Empty(await ConflictsAsync([.. tickets]));
        Assert.Empty(await LinesAsync(tickets[0]));
    }

    [Fact]
    public async Task What_the_server_does_not_accept_is_rejected_changes_nothing_and_does_not_stop_the_others()
    {
        var tickets = await BuyAsync("A1", "A2");
        var elsewhere = (await BuyAsync("A1"))[0];
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        var good = ScanOf(tickets[0], me);
        var last = ScanOf(tickets[1], me) with { Code = $" {CodeOf(tickets[1].Id)}\n" };
        OfflineScanDto[] bad =
        [
            good with { Id = Guid.NewGuid(), Code = "not-a-ticket" },
            good with { Id = Guid.NewGuid(), Code = "" },
            good with { Id = Guid.NewGuid(), Code = new string('x', 5000) },
            good with { Id = Guid.NewGuid(), Code = good.Code + new string(' ', 257 - good.Code.Length) }, // too long even so
            good with { Id = Guid.NewGuid(), Code = CodeOf(Guid.NewGuid()) }, // erased by a demo reset
            ScanOf(elsewhere, me) with { ScreeningId = tickets[0].ScreeningId },
            good with { Id = Guid.Empty },
        ];

        var results = await SendAsync(door, [bad[0], good, .. bad[1..], last]);

        Assert.Equal(
            ["Rejected", "Admitted", "Rejected", "Rejected", "Rejected", "Rejected", "Rejected", "Rejected", "Admitted"],
            results.Select(r => r.Result));
        Assert.Equal([bad[0].Id, good.Id, .. bad[1..].Select(b => b.Id), last.Id], results.Select(r => r.Id));
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(elsewhere)).Status);
        Assert.Empty(await ConflictsAsync([.. tickets, elsewhere]));
        Assert.Empty(await LinesAsync(tickets[0]));
    }

    [Fact]
    public async Task Sending_the_same_scans_again_gives_the_same_results_and_adds_nothing()
    {
        var tickets = await BuyAsync("A1", "A2", "A3");
        using var door = await factory.CreateClientAsAsync(Validator);
        using var admin = await factory.CreateClientAsAsync(Admin);
        await ValidateAsync(door, tickets[1]);
        await CancelAsync(tickets[2]);
        var sara = (Id: Guid.NewGuid(), DisplayName: $"Sara {Guid.NewGuid():N}");
        OfflineScanDto[] scans =
        [
            .. tickets.Select(t => ScanOf(t, sara)),
            ScanOf(tickets[0], sara) with { Code = "nonsense" },
            // Times the server corrects must not be corrected differently the second time.
            ScanOf(tickets[0], sara) with { ScannedAt = DateTimeOffset.UtcNow.AddHours(1) },
        ];

        var first = await SendAsync(door, scans);
        var used = await TicketAsync(tickets[0]);
        var second = await SendAsync(admin, scans);

        Assert.Equal(["Admitted", "Repeated", "Cancelled", "Rejected", "Repeated"], first.Select(r => r.Result));
        Assert.Equal(first, second);
        await AssertUnchangedAsync(used);
        Assert.Equal(3, (await ConflictsAsync([.. tickets])).Count);
        Assert.Equal(3, (await LinesAsync(tickets[0])).Count);
        Assert.Single(await SentForAsync(sara.DisplayName));
    }

    [Fact]
    public async Task A_real_ticket_that_is_rejected_is_logged_without_its_code()
    {
        var tickets = await BuyAsync("A1", "A2");
        var me = await MeAsync(Validator);
        var used = ScanOf(tickets[0], me);
        await SendAsAsync(me.Id, used);
        var elsewhere = ScanOf(tickets[1], me) with { ScreeningId = Guid.NewGuid() };

        await SendAsAsync(me.Id, elsewhere, ScanOf(tickets[1], me) with { Id = used.Id });

        foreach (var id in new[] { elsewhere.Id, used.Id })
        {
            var entry = Assert.Single(factory.Logs.Entries, e => e.Level == LogLevel.Warning
                && e.Message.Contains(id.ToString(), StringComparison.Ordinal));
            Assert.Contains(tickets[1].Id.ToString(), entry.Message, StringComparison.Ordinal);
            Assert.Contains(me.Id.ToString(), entry.Message, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(factory.Logs.Entries, e => e.Message.Contains(elsewhere.Code, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancelled_ticket_let_in_at_another_screening_says_where(bool exists)
    {
        var ticket = (await BuyAsync("A1"))[0];
        await CancelAsync(ticket);
        var other = exists ? (await BuyAsync("A1"))[0] : null;
        var where = other?.ScreeningId ?? Guid.NewGuid();
        var me = await MeAsync(Validator);

        var result = Assert.Single(await SendAsAsync(me.Id, ScanOf(ticket, me) with { ScreeningId = where }));

        Assert.Equal("Cancelled", result.Result);
        var data = JsonDocument.Parse(Assert.Single(await LinesAsync(ticket)).Data).RootElement;
        var screening = data.GetProperty("scannedScreening");
        Assert.Equal(where, screening.GetProperty("id").GetGuid());
        Assert.Equal(other is null ? null : await TitleAsync(other), screening.GetProperty("movieTitle").GetString());
        if (other is null)
        {
            Assert.Equal(JsonValueKind.Null, screening.GetProperty("startsAt").ValueKind);
        }
        else
        {
            Assert.Equal(await StartsAtAsync(where), screening.GetProperty("startsAt").GetDateTimeOffset());
        }
    }

    // --- The same id -----------------------------------------------------------------------------------

    [Fact]
    public async Task An_id_repeated_inside_a_sending_gets_the_same_result_twice()
    {
        var tickets = await BuyAsync("A1", "A2");
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        await ValidateAsync(door, tickets[1]);
        var (good, repeated) = (ScanOf(tickets[0], me), ScanOf(tickets[1], me));

        var results = await SendAsync(door, good, repeated, good, repeated);

        Assert.Equal(["Admitted", "Repeated"], results.Take(2).Select(r => r.Result));
        Assert.Equal(results.Take(2), results.Skip(2));
        Assert.Single(await ConflictsAsync([.. tickets]));
        Assert.Single(await LinesAsync(tickets[0]));
    }

    [Fact]
    public async Task An_id_taken_by_another_ticket_or_for_another_screening_is_rejected()
    {
        var tickets = await BuyAsync("A1", "A2", "A3", "A4");
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        var used = ScanOf(tickets[0], me);
        await SendAsync(door, used);
        var conflict = ScanOf(tickets[0], me);
        Assert.Equal("Repeated", Assert.Single(await SendAsync(door, conflict)).Result);
        await CancelAsync(tickets[3]);
        var fresh = ScanOf(tickets[1], me);

        var results = await SendAsync(
            door,
            ScanOf(tickets[2], me) with { Id = used.Id },
            ScanOf(tickets[2], me) with { Id = conflict.Id },
            ScanOf(tickets[3], me) with { Id = used.Id },
            used with { ScreeningId = Guid.NewGuid() },
            conflict with { ScreeningId = Guid.NewGuid() },
            fresh,
            ScanOf(tickets[2], me) with { Id = fresh.Id });

        Assert.Equal(
            ["Rejected", "Rejected", "Rejected", "Rejected", "Rejected", "Admitted", "Rejected"],
            results.Select(r => r.Result));
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(tickets[2])).Status);
        Assert.Equal(conflict.Id, Assert.Single(await ConflictsAsync([.. tickets])).Id);
        Assert.Single(await LinesAsync(tickets[0]));
    }

    [Fact]
    public async Task One_id_sent_at_once_for_two_tickets_admits_only_one()
    {
        var tickets = await BuyAsync("A1", "A2");
        var me = await MeAsync(Validator);
        var scan = ScanOf(tickets[0], me);

        var results = await AtOnceAsync(
            10, i => SendAsAsync(me.Id, i % 2 == 0 ? scan : ScanOf(tickets[1], me) with { Id = scan.Id }));

        Assert.Equal(5, results.Count(r => r.Single().Result == "Admitted"));
        Assert.Equal(5, results.Count(r => r.Single().Result == "Rejected"));
        Assert.Single(
            new[] { await TicketAsync(tickets[0]), await TicketAsync(tickets[1]) }, t => t.Status == TicketStatus.Used);
    }

    [Fact]
    public async Task Two_phones_with_the_same_ticket_at_once_are_one_admission_and_one_conflict()
    {
        var tickets = await BuyAsync("A1", "A2", "A3", "A4", "A5", "A6");
        var (first, second) = (await MeAsync(Validator), await MeAsync(Admin));

        // In opposite order, so the sendings would block each other if they held more than a ticket at a time.
        var results = await Task.WhenAll(
            Task.Run(() => SendAsAsync(first.Id, [.. tickets.Select(t => ScanOf(t, first))]), Ct),
            Task.Run(() => SendAsAsync(second.Id, [.. tickets.AsEnumerable().Reverse().Select(t => ScanOf(t, second))]), Ct));

        foreach (var ticket in tickets)
        {
            var both = results.SelectMany(r => r).Where(r => r.Ticket!.Number == ticket.Number).ToList();
            Assert.Equal(["Admitted", "Repeated"], both.Select(r => r.Result).Order());
            Assert.Equal(both.Single(r => r.Result == "Admitted").Id, (await TicketAsync(ticket)).UsedScanId);
        }

        Assert.Equal(6, (await ConflictsAsync([.. tickets])).Count);
        Assert.Equal(6, (await LinesAsync(tickets[0])).Count);
    }

    [Fact]
    public async Task The_same_scans_in_many_sendings_at_once_are_recorded_once()
    {
        var tickets = await BuyAsync("A1", "A2");
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        await ValidateAsync(door, tickets[1]);
        var sara = (Id: Guid.NewGuid(), DisplayName: $"Sara {Guid.NewGuid():N}");
        OfflineScanDto[] scans = [ScanOf(tickets[0], sara), ScanOf(tickets[1], sara)];

        // Half of them in the other order: whichever sending and scan comes first, the others find what it did.
        var results = await AtOnceAsync(10, i => SendAsAsync(me.Id, i % 2 == 0 ? scans : [scans[1], scans[0]]));

        Assert.All(results, r => Assert.Equal(["Admitted", "Repeated"], r.Select(x => x.Result).Order()));
        Assert.Single(results.SelectMany(r => r).Where(r => r.Id == scans[0].Id).Distinct());
        Assert.Single(await ConflictsAsync([.. tickets]));
        Assert.Single(await LinesAsync(tickets[0]));
        Assert.Single(await SentForAsync(sara.DisplayName));
    }

    [Fact]
    public async Task The_same_scan_sent_and_checked_online_at_once_is_one_admission_for_both()
    {
        var tickets = await BuyAsync("A1", "A2", "A3", "A4", "A5", "A6");
        var me = await MeAsync(Validator);
        foreach (var ticket in tickets)
        {
            var scan = ScanOf(ticket, me);
            var notified = new CountingNotifier();

            var results = await AtOnceAsync(8, async i =>
            {
                await using var scope = factory.Services.CreateAsyncScope();
                return i % 2 == 0
                    ? (await ActivatorUtilities.CreateInstance<OfflineScans>(scope.ServiceProvider, notified)
                        .ReceiveAsync([scan], me.Id, Ct)).Single().Result
                    : (await ActivatorUtilities.CreateInstance<DoorValidation>(scope.ServiceProvider, notified)
                        .ValidateAsync(ticket.ScreeningId, scan.Code, me.Id, Ct, scan.Id))!.Result;
            });

            Assert.Equal(4, results.Count(r => r == "Admitted"));
            Assert.Equal(4, results.Count(r => r == "Valid"));
            Assert.Equal(1, notified.Of(ticket.ScreeningId));
        }

        Assert.Empty(await ConflictsAsync([.. tickets]));
        Assert.Empty(await LinesAsync(tickets[0]));
    }

    [Theory]
    [InlineData("same scan", "Admitted")]
    [InlineData("another scan", "Repeated")]
    [InlineData("cancel", "Cancelled")]
    public async Task A_change_to_the_ticket_that_is_not_committed_yet_is_waited_for(string change, string expected)
    {
        var ticket = (await BuyAsync("A1"))[0];
        var (me, other) = (await MeAsync(Validator), await MeAsync(Admin));
        var scan = ScanOf(ticket, me);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var tracked = await db.Tickets.SingleAsync(t => t.Id == ticket.Id, Ct);
        if (change == "cancel")
        {
            tracked.Status = TicketStatus.Cancelled;
        }
        else
        {
            tracked.Status = TicketStatus.Used;
            tracked.UsedAt = scan.ScannedAt.AddMinutes(1);
            tracked.UsedByUserId = other.Id;
            tracked.UsedScanId = change == "same scan" ? scan.Id : Guid.NewGuid();
        }

        await db.SaveChangesAsync(Ct);
        var sending = SendAsAsync(me.Id, scan);
        await factory.WaitUntilBlockedByAsync(db, sending);
        await transaction.CommitAsync(Ct);

        Assert.Equal(expected, Assert.Single(await sending).Result);
        await AssertUnchangedAsync(tracked);
        Assert.Equal(change == "same scan" ? 0 : 1, (await ConflictsAsync(ticket)).Count);
    }

    // --- Times -------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_wrong_scan_time_is_corrected_and_never_rejects()
    {
        var tickets = await BuyAsync("A1", "A2", "A3", "A4", "A5", "A6");
        var me = await MeAsync(Validator);
        var startsAt = await StartsAtAsync(tickets[0].ScreeningId);
        var (opens, now) = (startsAt.AddMinutes(-45), startsAt.AddMinutes(10));
        var repeated = ScanOf(tickets[0], me) with { ScannedAt = now.AddHours(1) };
        OfflineScanDto[] scans =
        [
            ScanOf(tickets[0], me) with { ScannedAt = now.AddHours(1) },
            ScanOf(tickets[1], me) with { ScannedAt = opens.AddHours(-1) },
            ScanOf(tickets[2], me) with { ScannedAt = default },
            ScanOf(tickets[3], me) with { ScannedAt = opens },
            // Another offset, and finer than the database keeps.
            ScanOf(tickets[4], me) with { ScannedAt = opens.AddMinutes(5).AddTicks(7).ToOffset(TimeSpan.FromHours(2)) },
            repeated,
        ];

        var results = await SendAsync(now, 45, me.Id, scans);

        Assert.Equal(
            ["Admitted", "Admitted", "Admitted", "Admitted", "Admitted", "Repeated"], results.Select(r => r.Result));
        DateTimeOffset[] expected = [now, opens, opens, opens, opens.AddMinutes(5), now];
        Assert.Equal(expected, results.Select(r => r.ScannedAt));
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(expected[i], (await TicketAsync(tickets[i])).UsedAt);
        }

        Assert.Equal(now, Assert.Single(await ConflictsAsync(tickets[0])).ScannedAt);
        Assert.Equal(results, await SendAsync(now.AddMinutes(5), 45, me.Id, scans));
    }

    [Fact]
    public async Task A_screening_moved_to_a_later_day_keeps_the_time_of_the_scan()
    {
        var tickets = await BuyAsync("A1", "A2");
        var me = await MeAsync(Validator);
        var startsAt = await StartsAtAsync(tickets[0].ScreeningId);
        var (scannedAt, now) = (startsAt.AddMinutes(-20), startsAt.AddMinutes(10));

        // Moved for this sending only, so it does not stay in the slot of another test.
        await MoveAsync(tickets[0].ScreeningId, TimeSpan.FromDays(3));
        try
        {
            var results = await SendAsync(
                now,
                45,
                me.Id,
                ScanOf(tickets[0], me) with { ScannedAt = scannedAt },
                ScanOf(tickets[1], me) with { ScannedAt = now.AddHours(2) });

            Assert.Equal(["Admitted", "Admitted"], results.Select(r => r.Result));
            Assert.Equal([scannedAt, now], results.Select(r => r.ScannedAt));
            Assert.Equal(scannedAt, (await TicketAsync(tickets[0])).UsedAt);
        }
        finally
        {
            await MoveAsync(tickets[0].ScreeningId, -TimeSpan.FromDays(3));
        }
    }

    [Fact]
    public async Task A_very_old_time_is_kept_as_sent_while_the_opening_is_still_to_come()
    {
        var tickets = await BuyAsync("A1", "A2");
        var me = await MeAsync(Validator);
        var now = (await StartsAtAsync(tickets[0].ScreeningId)).AddDays(-1);
        OfflineScanDto[] scans =
        [
            ScanOf(tickets[0], me) with { ScannedAt = now.AddYears(-20) },
            ScanOf(tickets[1], me) with { ScannedAt = default },
        ];

        var results = await SendAsync(now, 45, me.Id, scans);

        Assert.Equal(["Admitted", "Admitted"], results.Select(r => r.Result));
        Assert.Equal(scans.Select(s => s.ScannedAt), results.Select(r => r.ScannedAt));
        Assert.Equal(scans[0].ScannedAt, (await TicketAsync(tickets[0])).UsedAt);
        Assert.Equal(results, await SendAsync(now, 45, me.Id, scans));
    }

    // --- Sent by somebody else --------------------------------------------------------------------------

    [Fact]
    public async Task Sent_by_another_account_it_records_the_sender_and_the_name_the_phone_reported()
    {
        var tickets = await BuyAsync("A1", "A2", "A3", "A4");
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        await ValidateAsync(door, tickets[2]);
        var sara = (Id: Guid.NewGuid(), DisplayName: $"Sara {Guid.NewGuid():N}");
        var luis = (Id: Guid.NewGuid(), DisplayName: $"Luis {Guid.NewGuid():N}");

        var results = await SendAsync(
            door,
            ScanOf(tickets[0], sara) with { ScannedByName = $"  {sara.DisplayName} " },
            ScanOf(tickets[1], me),
            ScanOf(tickets[2], sara),
            ScanOf(tickets[3], luis),
            ScanOf(tickets[3], luis) with { Code = "nonsense" });

        Assert.Equal(["Admitted", "Admitted", "Repeated", "Admitted", "Rejected"], results.Select(r => r.Result));
        Assert.Equal(
            [sara.DisplayName, me.DisplayName, sara.DisplayName, luis.DisplayName, luis.DisplayName],
            results.Select(r => r.ScannedBy));
        var (reported, own) = (await TicketAsync(tickets[0]), await TicketAsync(tickets[1]));
        Assert.Equal((me.Id, sara.DisplayName), (reported.UsedByUserId, reported.UsedReportedBy));
        Assert.Equal((me.Id, null), (own.UsedByUserId, own.UsedReportedBy));
        var conflict = Assert.Single(await ConflictsAsync(tickets[2]));
        Assert.Equal((me.Id, sara.DisplayName), (conflict.SentByUserId, conflict.ScannedBy));

        // One line per person: only what was recorded counts.
        var line = Assert.Single(await SentForAsync(sara.DisplayName));
        Assert.Equal((me.Id, me.DisplayName), (line.ActorId, line.ActorName));
        Assert.Equal(2, JsonDocument.Parse(line.Data).RootElement.GetProperty("count").GetInt32());
        Assert.Equal(
            1,
            JsonDocument.Parse(Assert.Single(await SentForAsync(luis.DisplayName)).Data)
                .RootElement.GetProperty("count").GetInt32());
        Assert.Empty(await SentForAsync(me.DisplayName));
    }

    [Fact]
    public async Task My_own_scans_ignore_the_name_the_phone_gives()
    {
        var tickets = await BuyAsync("A1");
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        var other = $"Not me {Guid.NewGuid():N}";
        var scan = ScanOf(tickets[0], me) with { ScannedByName = other };

        var results = await SendAsync(door, scan, scan with { Id = Guid.NewGuid() });

        Assert.All(results, r => Assert.Equal(me.DisplayName, r.ScannedBy));
        Assert.Null((await TicketAsync(tickets[0])).UsedReportedBy);
        Assert.Equal(me.DisplayName, Assert.Single(await ConflictsAsync(tickets[0])).ScannedBy);
        Assert.Empty(await SentForAsync(other));
    }

    [Fact]
    public async Task A_reported_name_the_database_would_refuse_is_made_to_fit()
    {
        var tickets = await BuyAsync("A1", "A2", "A3");
        using var door = await factory.CreateClientAsAsync(Validator);
        var other = Guid.NewGuid();
        var longName = new string('n', 99) + "\U0001F39F" + "tail"; // the character of two halves falls on the limit

        var results = await SendAsync(
            door,
            ScanOf(tickets[0], (other, longName)),
            ScanOf(tickets[1], (other, "Sa\0ra\n")),
            ScanOf(tickets[2], (other, "  ")));

        Assert.All(results, r => Assert.Equal("Admitted", r.Result));
        Assert.Equal([new string('n', 99), "Sara", "?"], results.Select(r => r.ScannedBy));
        Assert.Equal("?", (await TicketAsync(tickets[2])).UsedReportedBy);
    }

    // --- Failures ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_scan_that_fails_leaves_nothing_behind_and_the_others_keep_their_results()
    {
        var tickets = await BuyAsync("A1", "A2", "A3");
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        await ValidateAsync(door, tickets[1]);
        OfflineScanDto[] scans = [.. tickets.Select(t => ScanOf(t, me))];

        // The conflict of the second fails while it is saved with its activity line.
        var failing = new FailOn("INSERT INTO \"OfflineConflicts\"");
        var first = await SendThroughAsync(failing, me.Id, scans);

        Assert.Equal([(scans[0].Id, "Admitted"), (scans[2].Id, "Admitted")], first.Select(r => (r.Id, r.Result)));
        Assert.Empty(await ConflictsAsync([.. tickets]));
        Assert.Empty(await LinesAsync(tickets[0]));

        var again = await SendAsync(door, scans);

        Assert.Equal(["Admitted", "Repeated", "Admitted"], again.Select(r => r.Result));
        Assert.Equal(first, [again[0], again[2]]);
        Assert.Single(await ConflictsAsync([.. tickets]));
        Assert.Single(await LinesAsync(tickets[0]));
    }

    [Fact]
    public async Task When_nothing_could_be_handled_the_sending_fails_and_can_be_sent_again()
    {
        var ticket = (await BuyAsync("A1"))[0];
        var me = await MeAsync(Validator);
        var scan = ScanOf(ticket, me);

        await Assert.ThrowsAnyAsync<Exception>(() => SendThroughAsync(new FailOn("UPDATE \"Tickets\""), me.Id, scan));

        Assert.Equal(TicketStatus.Valid, (await TicketAsync(ticket)).Status);
        Assert.Equal("Admitted", Assert.Single(await SendAsAsync(me.Id, scan)).Result);
    }

    [Fact]
    public async Task One_scan_without_an_answer_from_the_database_does_not_stop_the_others_but_two_in_a_row_do()
    {
        var tickets = await BuyAsync("A1", "A2", "A3", "A4");
        var me = await MeAsync(Validator);
        OfflineScanDto[] scans = [.. tickets.Select(t => ScanOf(t, me))];
        static Exception Timeout() => new Npgsql.NpgsqlException("Failed on purpose.", new TimeoutException());

        var one = await SendThroughAsync(new FailOn("UPDATE \"Tickets\"", times: 1, Timeout), me.Id, scans[..2]);
        var gone = new FailOn("UPDATE \"Tickets\"", int.MaxValue, Timeout);
        var failure = await Record.ExceptionAsync(() => SendThroughAsync(gone, me.Id, [scans[0], .. scans[2..]]));

        Assert.Equal(scans[1].Id, Assert.Single(one).Id);
        Assert.NotNull(failure);
        Assert.Equal(2, gone.Failed);
        Assert.All(await SendAsAsync(me.Id, scans), r => Assert.Equal("Admitted", r.Result));
    }

    [Fact]
    public async Task Tickets_that_something_else_keeps_locked_are_left_for_later_in_5_seconds_each_and_do_not_stop_the_rest()
    {
        var tickets = await BuyAsync("A1", "A2", "A3");
        var me = await MeAsync(Validator);
        OfflineScanDto[] scans = [.. tickets.Select(t => ScanOf(t, me))];
        Guid[] locked = [tickets[0].Id, tickets[1].Id];

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var other = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var transaction = await other.Database.BeginTransactionAsync(Ct);
            await other.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Tickets" WHERE "Id" = ANY({locked}) FOR UPDATE""", Ct);
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var result = Assert.Single(await SendAsAsync(me.Id, scans));

            Assert.Equal((scans[2].Id, "Admitted"), (result.Id, result.Result));
            // The phone gives up after 30 seconds.
            Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(20));
        }

        Assert.All(await SendAsAsync(me.Id, scans), r => Assert.Equal("Admitted", r.Result));
    }

    [Fact]
    public async Task Many_locked_tickets_do_not_keep_the_rest_of_a_sending_from_being_recorded()
    {
        var tickets = await BuyAsync("A1", "A2", "A3", "A4", "A5", "A6", "A7", "A8");
        var me = await MeAsync(Validator);
        OfflineScanDto[] scans = [.. tickets.Select(t => ScanOf(t, me))];
        Guid[] locked = [.. tickets.Take(7).Select(t => t.Id)];
        await using var scope = factory.Services.CreateAsyncScope();
        var other = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await other.Database.BeginTransactionAsync(Ct);
        await other.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Tickets" WHERE "Id" = ANY({locked}) FOR UPDATE""", Ct);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = Assert.Single(await SendAsAsync(me.Id, scans));

        Assert.Equal((scans[7].Id, "Admitted"), (result.Id, result.Result));
        // The phone gives up after 30 seconds, and then it would not have even this one.
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(25));
        await transaction.RollbackAsync(Ct);
        Assert.All(await SendAsAsync(me.Id, scans), r => Assert.Equal("Admitted", r.Result));
    }

    [Fact]
    public async Task Two_scans_of_a_ticket_that_is_locked_for_a_moment_keep_their_order()
    {
        var tickets = await BuyAsync("A1", "A2");
        var me = await MeAsync(Validator);
        OfflineScanDto[] scans = [ScanOf(tickets[0], me), ScanOf(tickets[0], me), ScanOf(tickets[1], me)];
        await using var scope = factory.Services.CreateAsyncScope();
        var other = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await other.Database.BeginTransactionAsync(Ct);
        await other.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM "Tickets" WHERE "Id" = {tickets[0].Id} FOR UPDATE""", Ct);

        var sending = SendAsAsync(me.Id, scans);
        await Task.Delay(1_000, Ct);
        await transaction.RollbackAsync(Ct);

        Assert.Equal(
            [(scans[0].Id, "Admitted"), (scans[1].Id, "Repeated"), (scans[2].Id, "Admitted")],
            (await sending).Select(r => (r.Id, r.Result)));
    }

    [Fact]
    public async Task Scans_sent_for_somebody_are_named_in_the_log_when_their_line_cannot_be_saved()
    {
        var tickets = await BuyAsync("A1", "A2");
        var me = await MeAsync(Validator);
        var sara = (Id: Guid.NewGuid(), DisplayName: $"Sara {Guid.NewGuid():N}");
        OfflineScanDto[] scans = [.. tickets.Select(t => ScanOf(t, sara))];

        var results = await SendThroughAsync(new FailOn("INSERT INTO \"ActivityEntries\""), me.Id, scans);

        Assert.Equal(["Admitted", "Admitted"], results.Select(r => r.Result));
        Assert.Empty(await SentForAsync(sara.DisplayName));
        Assert.Single(factory.Logs.Entries, e => e.Level == LogLevel.Error
            && scans.All(s => e.Message.Contains(s.Id.ToString(), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Four_sendings_at_a_time_and_the_next_one_waits_until_it_is_its_turn_or_hangs_up()
    {
        var tickets = await BuyAsync("A1", "A2", "A3", "A4", "A5");
        var me = await MeAsync(Validator);
        var gate = new GateNotifier();
        using var request = new CancellationTokenSource();
        async Task<string> Send(Ticket ticket, CancellationToken ct)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return (await ActivatorUtilities.CreateInstance<OfflineScans>(scope.ServiceProvider, gate)
                .ReceiveAsync([ScanOf(ticket, me)], me.Id, ct)).Single().Result;
        }

        var four = tickets.Take(4).Select(t => Send(t, Ct)).ToArray();
        try
        {
            await gate.WaitForAsync(4);
            var fifth = Send(tickets[4], request.Token);
            await Task.Delay(500, Ct);
            Assert.False(fifth.IsCompleted);
            Assert.Equal(4, gate.Entered);
            Assert.Equal(TicketStatus.Valid, (await TicketAsync(tickets[4])).Status);

            await request.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fifth);
        }
        finally
        {
            gate.Open();
        }

        Assert.All(await Task.WhenAll(four), r => Assert.Equal("Admitted", r));

        // Every turn was given back: more sendings than turns still go through, one after the other.
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => SendThroughAsync(
                new FailOn("UPDATE \"Tickets\""), me.Id, ScanOf(tickets[4], me)));
        }

        Assert.Equal("Admitted", await Send(tickets[4], Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct));
    }

    [Fact]
    public async Task A_deadlock_is_tried_again()
    {
        var ticket = (await BuyAsync("A1"))[0];
        var me = await MeAsync(Validator);

        var results = await SendThroughAsync(
            new FailOn("UPDATE \"Tickets\"", times: 1,
                () => new Npgsql.PostgresException("Failed on purpose.", "ERROR", "ERROR", "40P01")), me.Id, ScanOf(ticket, me));

        Assert.Equal("Admitted", Assert.Single(results).Result);
        Assert.Equal(TicketStatus.Used, (await TicketAsync(ticket)).Status);
    }

    [Fact]
    public async Task When_the_phone_hangs_up_what_was_recorded_is_told_and_the_rest_can_be_sent_again()
    {
        var tickets = await BuyAsync("A1", "A2");
        var me = await MeAsync(Validator);
        var sara = (Id: Guid.NewGuid(), DisplayName: $"Sara {Guid.NewGuid():N}");
        OfflineScanDto[] scans = [.. tickets.Select(t => ScanOf(t, sara))];
        using var request = new CancellationTokenSource();
        var notified = new CountingNotifier();

        await using (var scope = factory.Services.CreateAsyncScope())
        await using (var db = NewDb(new HangUpAfterUpdate(request)))
        {
            var offline = ActivatorUtilities.CreateInstance<OfflineScans>(scope.ServiceProvider, db, notified);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => offline.ReceiveAsync(scans, me.Id, request.Token));
        }

        Assert.Equal(TicketStatus.Used, (await TicketAsync(tickets[0])).Status);
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(tickets[1])).Status);
        Assert.Equal(1, notified.Of(tickets[0].ScreeningId));
        Assert.Single(await SentForAsync(sara.DisplayName));

        Assert.Equal(["Admitted", "Admitted"], (await SendAsAsync(me.Id, scans)).Select(r => r.Result));
        Assert.Equal(2, (await SentForAsync(sara.DisplayName)).Count);
    }

    // --- Occupancy, limits and access ------------------------------------------------------------------------

    [Fact]
    public async Task Occupancy_is_notified_once_per_screening_that_changed()
    {
        var one = await BuyAsync("A1", "A2", "A3");
        var two = await BuyAsync("A1", "A2");
        var unchanged = (await BuyAsync("A1"))[0];
        var me = await MeAsync(Validator);
        await SendAsAsync(me.Id, ScanOf(unchanged, me));
        OfflineScanDto[] scans =
            [ScanOf(one[0], me), ScanOf(two[0], me), ScanOf(one[1], me), ScanOf(two[1], me), ScanOf(one[2], me), ScanOf(unchanged, me)];
        var notified = new CountingNotifier();

        for (var i = 0; i < 2; i++)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await ActivatorUtilities.CreateInstance<OfflineScans>(scope.ServiceProvider, notified)
                .ReceiveAsync(scans, me.Id, Ct);

            Assert.Equal(1, notified.Of(one[0].ScreeningId));
            Assert.Equal(1, notified.Of(two[0].ScreeningId));
            Assert.Equal(0, notified.Of(unchanged.ScreeningId));
        }
    }

    [Fact]
    public async Task One_to_200_scans_are_taken_and_none_or_201_are_400()
    {
        var bought = (await BuyAsync("A1"))[0];
        var tickets = await factory.WithDbAsync(async db =>
        {
            // The same order with 200 more tickets: buying them eight by eight would take a minute.
            var order = await db.Orders.AsNoTracking().Include(o => o.Seats).SingleAsync(o => o.Id == bought.OrderId, Ct);
            var more = Enumerable.Range(0, 201).Select(_ =>
            {
                var ticket = Ticket.IssueFor(order, DateTimeOffset.UtcNow)[0];
                ticket.SeatId = Guid.NewGuid();
                return ticket;
            }).ToList();
            db.Tickets.AddRange(more);
            await db.SaveChangesAsync(Ct);
            return more;
        });
        using var door = await factory.CreateClientAsAsync(Validator);
        var me = await MeAsync(Validator);
        OfflineScanDto[] scans = [.. tickets.Select(t => ScanOf(t, me))];

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(door, [])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(door, scans)).StatusCode);
        Assert.Equal(TicketStatus.Valid, (await TicketAsync(tickets[0])).Status);

        var results = await SendAsync(door, scans[..200]);

        Assert.Equal(scans[..200].Select(s => s.Id), results.Select(r => r.Id));
        Assert.All(results, r => Assert.Equal("Admitted", r.Result));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("{}")]
    [InlineData("""[{"id":"9b0f8f0e-5c0c-4b8e-9d5b-0a4b7e2f1c11"}]""")]
    public async Task A_malformed_body_is_400(string body)
    {
        using var door = await factory.CreateClientAsAsync(Validator);

        var response = await door.PostAsync(Url, new StringContent(body, null, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Only_door_staff_and_admins_can_send()
    {
        var scan = new OfflineScanDto(Guid.NewGuid(), Guid.NewGuid(), "x", DateTimeOffset.UtcNow, Guid.NewGuid(), "x");
        using var anonymous = factory.CreateClient();
        using var customer = await factory.CreateClientAsAsync("customer@seatline.dev");
        using var admin = await factory.CreateClientAsAsync(Admin);
        using var door = await factory.CreateClientAsAsync(Validator);

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(anonymous, scan)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(customer, scan)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, scan)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(door, scan)).StatusCode);
    }

    [Fact]
    public async Task Sendings_have_a_limit_of_their_own()
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("RateLimiting:OfflineScanRequestsPerMinute", "2"));
        using var door = host.CreateClient();
        door.DefaultRequestHeaders.Authorization = new("Bearer", (await factory.LoginAsync(Validator)).AccessToken);
        var scan = new OfflineScanDto(Guid.NewGuid(), Guid.NewGuid(), "x", DateTimeOffset.UtcNow, Guid.NewGuid(), "x");

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(door, scan)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(door, scan)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(door, scan)).StatusCode);

        var check = await door.PostAsJsonAsync(
            "/api/door/validate", new ValidateTicketRequest(Guid.NewGuid(), "x"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, check.StatusCode);
    }

    [Fact]
    public async Task Activity_lists_them_under_the_door_category()
    {
        var tickets = await BuyAsync("A1", "A2");
        using var door = await factory.CreateClientAsAsync(Validator);
        using var admin = await factory.CreateClientAsAsync(Admin);
        var me = await MeAsync(Validator);
        await ValidateAsync(door, tickets[0]);
        await CancelAsync(tickets[1]);
        var sara = (Id: Guid.NewGuid(), DisplayName: $"Sara {Guid.NewGuid():N}");
        await SendAsync(door, ScanOf(tickets[0], sara), ScanOf(tickets[1], sara));

        var (from, to) = (DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        var page = (await admin.GetFromJsonAsync<ActivityPageDto>(
            $"/api/admin/activity?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&category=door&actor={me.Id}", Ct))!;

        Assert.All(page.Entries, e => Assert.StartsWith("door.", e.Action));
        Assert.Equal(
            ["door.cancelled", "door.repeated", "door.sent_for"],
            page.Entries.Where(e => e.SubjectId == tickets[0].ScreeningId || e.SubjectLabel == sara.DisplayName)
                .Select(e => e.Action).Order(StringComparer.Ordinal));
    }

    // --- Helpers ------------------------------------------------------------------------------------------------

    /// <summary>A new customer buys the seats of a new screening; returns the tickets in seat order.</summary>
    private async Task<List<Ticket>> BuyAsync(params string[] labels)
    {
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(new RecordingPaymentGateway());
        });
        using var admin = await factory.CreateClientAsAsync(Admin);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = users[0].Client.DefaultRequestHeaders.Authorization;
        users[0].Client.Dispose();

        var holdResponse = await client.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds",
            new CreateHoldRequest([.. labels.Select(l => HallLayout.SeatId(l[..1], int.Parse(l[1..])))]),
            Ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkoutResponse = await client.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        Assert.Equal(HttpStatusCode.OK, checkoutResponse.StatusCode);
        var orderId = (await checkoutResponse.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(
                OrderStatus.Paid,
                await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                    .HandlePaidAsync(orderId, $"pi_{orderId:N}", Ct));
        }

        return await factory.WithDbAsync(db => db.Tickets.AsNoTracking()
            .Where(t => t.OrderId == orderId).OrderBy(t => t.Row).ThenBy(t => t.Number).ToListAsync(Ct));
    }

    private string CodeOf(Guid ticketId) => factory.Services.GetRequiredService<TicketCodes>().Create(ticketId);

    /// <summary>A new scan of the ticket, ten minutes ago.</summary>
    private OfflineScanDto ScanOf(Ticket ticket, (Guid Id, string DisplayName) by)
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-10);
        return new OfflineScanDto(
            Guid.NewGuid(), ticket.ScreeningId, CodeOf(ticket.Id), at.AddTicks(-(at.Ticks % TimeSpan.TicksPerSecond)),
            by.Id, by.DisplayName);
    }

    private async Task<(Guid Id, string DisplayName)> MeAsync(string email) =>
        await factory.WithDbAsync(async db =>
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct);
            return (user.Id, user.DisplayName);
        });

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, params OfflineScanDto[] scans) =>
        client.PostAsJsonAsync(Url, scans, Ct);

    private static async Task<OfflineScanResultDto[]> SendAsync(HttpClient client, params OfflineScanDto[] scans)
    {
        var response = await PostAsync(client, scans);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OfflineScanResultDto[]>(Ct))!;
    }

    private async Task<IReadOnlyList<OfflineScanResultDto>> SendAsAsync(Guid senderId, params OfflineScanDto[] scans)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OfflineScans>().ReceiveAsync(scans, senderId, Ct);
    }

    private async Task<IReadOnlyList<OfflineScanResultDto>> SendAsync(
        DateTimeOffset now, int doorOpensMinutesBefore, Guid senderId, params OfflineScanDto[] scans)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await ActivatorUtilities.CreateInstance<OfflineScans>(
            scope.ServiceProvider,
            new FakeTimeProvider(now),
            Options.Create(new ScreeningOptions { DoorOpensMinutesBefore = doorOpensMinutesBefore }))
            .ReceiveAsync(scans, senderId, Ct);
    }

    private async Task<IReadOnlyList<OfflineScanResultDto>> SendThroughAsync(
        IInterceptor interceptor, Guid senderId, params OfflineScanDto[] scans)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await using var db = NewDb(interceptor);
        return await ActivatorUtilities.CreateInstance<OfflineScans>(scope.ServiceProvider, db)
            .ReceiveAsync(scans, senderId, Ct);
    }

    private AppDbContext NewDb(IInterceptor interceptor) => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(factory.ConnectionString).AddInterceptors(interceptor).Options);

    private static async Task<T[]> AtOnceAsync<T>(int count, Func<int, Task<T>> action) =>
        await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Run(() => action(i), Ct)));

    private async Task<TicketVerdictDto> ValidateAsync(HttpClient client, Ticket ticket, Guid? scanId = null)
    {
        var response = await client.PostAsJsonAsync(
            "/api/door/validate", new ValidateTicketRequest(ticket.ScreeningId, CodeOf(ticket.Id), scanId), Ct);
        var verdict = (await response.Content.ReadFromJsonAsync<TicketVerdictDto>(Ct))!;
        Assert.Equal("Valid", verdict.Result);
        return verdict;
    }

    private Task<Ticket> TicketAsync(Ticket ticket) =>
        factory.WithDbAsync(db => db.Tickets.AsNoTracking().SingleAsync(t => t.Id == ticket.Id, Ct));

    private async Task AssertUnchangedAsync(Ticket before) => Assert.Equivalent(before, await TicketAsync(before), strict: true);

    private Task CancelAsync(Ticket ticket) =>
        factory.WithDbAsync(db => db.Tickets.Where(t => t.Id == ticket.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Cancelled), Ct));

    private Task SetScreeningStatusAsync(Guid id, ScreeningStatus status) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status)));

    private Task<DateTimeOffset> StartsAtAsync(Guid screeningId) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screeningId).Select(s => s.StartsAt).SingleAsync(Ct));

    /// <summary>To slots that no test has taken yet; the caller moves it back.</summary>
    private Task MoveAsync(Guid screeningId, TimeSpan by) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == screeningId).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.StartsAt, x => x.StartsAt + by).SetProperty(x => x.EndsAt, x => x.EndsAt + by)));

    private Task<string> TitleAsync(Ticket ticket) =>
        factory.WithDbAsync(db => db.Screenings.Where(s => s.Id == ticket.ScreeningId).Select(s => s.Movie.Title).SingleAsync(Ct));

    /// <summary>The conflict lines of the ticket's screening.</summary>
    private Task<List<ActivityEntry>> LinesAsync(Ticket ticket) =>
        factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .Where(e => e.SubjectId == ticket.ScreeningId && e.Action.StartsWith("door.")).ToListAsync(Ct));

    private Task<List<ActivityEntry>> SentForAsync(string name) =>
        factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .Where(e => e.Action == "door.sent_for" && e.SubjectLabel == name).ToListAsync(Ct));

    private Task<List<OfflineConflict>> ConflictsAsync(params Ticket[] tickets)
    {
        var ids = tickets.Select(t => t.Id).ToList();
        return factory.WithDbAsync(db => db.OfflineConflicts.AsNoTracking().Where(c => ids.Contains(c.TicketId)).ToListAsync(Ct));
    }

    private sealed class CountingNotifier : IOccupancyNotifier
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _counts = new();

        public int Of(Guid screeningId) => _counts.GetValueOrDefault(screeningId);

        public Task NotifyAsync(Guid screeningId, CancellationToken ct)
        {
            _counts.AddOrUpdate(screeningId, 1, (_, count) => count + 1);
            return Task.CompletedTask;
        }
    }

    /// <summary>Holds every sending that gets as far as notifying, its connections included, until it is opened.</summary>
    private sealed class GateNotifier : IOccupancyNotifier
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _entered;

        public int Entered => _entered;

        public void Open() => _open.TrySetResult();

        public Task NotifyAsync(Guid screeningId, CancellationToken ct)
        {
            Interlocked.Increment(ref _entered);
            return _open.Task;
        }

        public async Task WaitForAsync(int count)
        {
            for (var i = 0; _entered < count; i++)
            {
                Assert.True(i < 500, $"{_entered} of {count} sendings got here.");
                await Task.Delay(20, Ct);
            }
        }
    }

    /// <summary>Fails the statements that contain <paramref name="sql"/>, the first <paramref name="times"/> of them.</summary>
    private sealed class FailOn(string sql, int times = int.MaxValue, Func<Exception>? failure = null) : DbCommandInterceptor
    {
        public int Failed { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(sql, StringComparison.Ordinal) && Failed < times)
            {
                Failed++;
                throw failure?.Invoke() ?? new InvalidOperationException("Failed on purpose.");
            }

            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Aborts the request while the first ticket is being recorded.</summary>
    private sealed class HangUpAfterUpdate(CancellationTokenSource request) : DbCommandInterceptor
    {
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE \"Tickets\"", StringComparison.Ordinal))
            {
                await request.CancelAsync();
            }

            return result;
        }
    }
}
