using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class ActivityListTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan MadridWinter = TimeSpan.FromHours(1);
    private static readonly TimeSpan MadridSummer = TimeSpan.FromHours(2);

    private static ActivityEntry Entry(
        DateTimeOffset at, Guid? actorId, string actorName, string action = "movie.created", string data = "{}") => new()
    {
        Id = Guid.NewGuid(),
        At = at.ToUniversalTime(),
        ActorId = actorId,
        ActorName = actorName,
        Action = action,
        SubjectId = Guid.NewGuid(),
        SubjectLabel = "Subject",
        Data = data,
    };

    private Task InsertAsync(IEnumerable<ActivityEntry> entries) =>
        factory.WithDbAsync(async db =>
        {
            db.ActivityEntries.AddRange(entries);
            await db.SaveChangesAsync(Ct);
        });

    private static string Url(string from, string to, string? extra = null) =>
        $"/api/admin/activity?from={from}&to={to}{(extra is null ? "" : "&" + extra)}";

    private static async Task<ActivityPageDto> GetPageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ActivityPageDto>(Ct))!;
    }

    [Fact]
    public async Task Lists_newest_first_and_pages_by_50()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var actor = Guid.NewGuid();
        var start = new DateTimeOffset(2001, 3, 1, 10, 0, 0, MadridWinter);
        var entries = Enumerable.Range(0, 51).Select(i => Entry(start.AddMinutes(i / 2), actor, "Pager")).ToList();
        await InsertAsync(entries);

        var first = await GetPageAsync(admin, Url("2001-03-01", "2001-03-01"));
        Assert.Equal(50, first.Entries.Count);
        Assert.NotNull(first.Next);
        var second = await GetPageAsync(admin, Url("2001-03-01", "2001-03-01", $"before={Uri.EscapeDataString(first.Next!)}"));
        Assert.Single(second.Entries);
        Assert.Null(second.Next);

        var all = first.Entries.Concat(second.Entries).ToList();
        Assert.Equal(entries.Select(e => e.Id).Order(), all.Select(e => e.Id).Order());
        Assert.Equal(51, all.Select(e => e.Id).Distinct().Count());
        for (var i = 1; i < all.Count; i++)
        {
            var (previous, current) = (all[i - 1], all[i]);
            Assert.True(
                previous.At > current.At || (previous.At == current.At && previous.Id.CompareTo(current.Id) > 0),
                "Entries must be newest first, ties broken by Id descending.");
        }
    }

    [Fact]
    public async Task Filters_by_actor_including_system()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var actor = Guid.NewGuid();
        var at = new DateTimeOffset(2001, 4, 1, 12, 0, 0, MadridSummer);
        var mine = Entry(at, actor, "Alice");
        var system = Entry(at.AddMinutes(1), null, "", "order.auto_cancelled");
        var other = Entry(at.AddMinutes(2), Guid.NewGuid(), "Bob");
        await InsertAsync([mine, system, other]);

        var byActor = await GetPageAsync(admin, Url("2001-04-01", "2001-04-01", $"actor={actor}"));
        var bySystem = await GetPageAsync(admin, Url("2001-04-01", "2001-04-01", "actor=system"));

        Assert.Equal([mine.Id], byActor.Entries.Select(e => e.Id));
        Assert.Equal([system.Id], bySystem.Entries.Select(e => e.Id));
        Assert.Null(bySystem.Entries[0].ActorId);
    }

    [Fact]
    public async Task Filters_by_category()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var actor = Guid.NewGuid();
        var at = new DateTimeOffset(2001, 5, 1, 12, 0, 0, MadridSummer);
        var codes = new[] { "movie.created", "order.cancelled", "counter.sold", "order.auto_cancelled", "email.retried" };
        await InsertAsync(codes.Select((code, i) => Entry(at.AddMinutes(i), actor, "Cat", code)));

        var orders = await GetPageAsync(admin, Url("2001-05-01", "2001-05-01", "category=orders"));
        var emails = await GetPageAsync(admin, Url("2001-05-01", "2001-05-01", "category=emails"));

        Assert.Equal(
            ["counter.sold", "order.auto_cancelled", "order.cancelled"],
            orders.Entries.Select(e => e.Action).Order(StringComparer.Ordinal));
        Assert.Equal(["email.retried"], emails.Entries.Select(e => e.Action));
    }

    [Fact]
    public async Task Includes_the_last_cinema_day_late_evening()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var actor = Guid.NewGuid();
        // 2001-10-28 is the DST change in Madrid (CET again from 03:00 CEST); 23:30 that evening is UTC+1.
        var late = Entry(new DateTimeOffset(2001, 10, 28, 23, 30, 0, MadridWinter), actor, "Late");
        await InsertAsync([late]);

        var included = await GetPageAsync(admin, Url("2001-10-28", "2001-10-28"));
        var excluded = await GetPageAsync(admin, Url("2001-10-27", "2001-10-27"));
        var later = await GetPageAsync(admin, Url("2001-10-29", "2001-10-29"));

        Assert.Contains(included.Entries, e => e.Id == late.Id);
        Assert.DoesNotContain(excluded.Entries, e => e.Id == late.Id);
        Assert.DoesNotContain(later.Entries, e => e.Id == late.Id);
    }

    [Fact]
    public async Task Actors_list_ignores_actor_and_category_filters()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var at = new DateTimeOffset(2001, 6, 1, 12, 0, 0, MadridSummer);
        await InsertAsync(
        [
            Entry(at, a, "Zed"),
            Entry(at.AddMinutes(1), a, "Zed", "tariff.created"),
            Entry(at.AddMinutes(2), b, "Amy", "order.cancelled"),
            Entry(at.AddMinutes(3), null, "", "order.auto_cancelled"),
        ]);

        var page = await GetPageAsync(admin, Url("2001-06-01", "2001-06-01", $"actor={a}&category=emails"));

        Assert.Empty(page.Entries);
        Assert.Equal(3, page.Actors.Count);
        Assert.Contains(page.Actors, x => x.Id == a && x.Name == "Zed");
        Assert.Contains(page.Actors, x => x.Id == b && x.Name == "Amy");
        Assert.Contains(page.Actors, x => x.Id is null);
    }

    [Fact]
    public async Task Keeps_the_name_at_the_time()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var email = $"renamed-{Guid.NewGuid():N}@seatline.dev";
        var userId = await factory.WithDbAsync(async db =>
        {
            var user = new Seatline.Api.Data.AppUser { Id = Guid.NewGuid(), UserName = email, Email = email, DisplayName = "Old Name" };
            db.Users.Add(user);
            await db.SaveChangesAsync(Ct);
            return user.Id;
        });
        var entry = Entry(new DateTimeOffset(2001, 7, 1, 12, 0, 0, MadridSummer), userId, "Old Name");
        await InsertAsync([entry]);
        await factory.WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == userId, Ct);
            user.DisplayName = "New Name";
            await db.SaveChangesAsync(Ct);
        });

        var page = await GetPageAsync(admin, Url("2001-07-01", "2001-07-01", $"actor={userId}"));

        Assert.Equal("Old Name", Assert.Single(page.Entries).ActorName);
    }

    [Fact]
    public async Task Returns_data_as_a_json_object()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var entry = Entry(
            new DateTimeOffset(2001, 8, 1, 12, 0, 0, MadridSummer), Guid.NewGuid(), "Obj",
            "order.cancelled", """{"seats":2,"amount":19.5,"whole":true}""");
        await InsertAsync([entry]);

        var page = await GetPageAsync(admin, Url("2001-08-01", "2001-08-01"));

        var data = Assert.Single(page.Entries).Data;
        Assert.Equal(JsonValueKind.Object, data.ValueKind);
        Assert.Equal(2, data.GetProperty("seats").GetInt32());
        Assert.True(data.GetProperty("whole").GetBoolean());
    }

    [Theory]
    [InlineData("from=2001-02-01&to=2001-01-01")]
    [InlineData("from=2001-01-01&to=2002-12-31")]
    [InlineData("from=2001-01-01&to=2001-01-02&category=nonsense")]
    [InlineData("from=2001-01-01&to=2001-01-02&actor=not-a-guid")]
    [InlineData("from=2001-01-01&to=2001-01-02&before=%25%25%25")]
    [InlineData("from=2001-01-01&to=2001-01-02&before=AAAA")]
    [InlineData("from=2001-01-01")]
    public async Task Rejects_bad_ranges_categories_and_cursors_with_400(string query)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var response = await admin.GetAsync($"/api/admin/activity?{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal(400, problem?.Status);
        Assert.False(string.IsNullOrEmpty(problem?.Title));
    }
}
